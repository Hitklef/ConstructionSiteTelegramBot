using System.Text.Json;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Data.Dispatch;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Jobs;
using IBK.Bots.Core.Modules;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Notifications;

/// <summary>
/// The eight rules of NOTIFICATIONS §3, in one class, so that no module can forget one and no two modules can word
/// the same thing differently. A module raises what happened; everything below is decided here:
/// <list type="bullet">
/// <item><b>directly or queued</b> — an acknowledgement is the answer to somebody's own tap and goes now; everything
/// else is a row, because the job that produced it must not wait for Telegram;</item>
/// <item><b>edit or a new message</b> — a result that answers a card still on screen replaces it, so the history
/// shows one message per action rather than a card and then its answer (UI_KIT §1.5);</item>
/// <item><b>one message or several</b> — events about one subject inside <c>notify.coalesce_seconds</c> become one,
/// which is how a rejection and its reason arrive together instead of a minute apart;</item>
/// <item><b>never twice</b> — every message carries a dedup key Core builds from the subject, so a job retried after
/// a crash cannot tell somebody the same thing again.</item>
/// </list>
/// It implements <see cref="IFlowResults"/> as well, so the flows written in part 08 gained all of this without a
/// line changing in any of them.
/// </summary>
public sealed partial class UserNotifier(
    INotifications outbox,
    NotificationStore store,
    IBotSender sender,
    ScreenRenderer renderer,
    StatusMessageRenderer statuses,
    IServiceState services,
    IUserDirectory users,
    IObjectDirectory objects,
    IBotInstanceCatalog instances,
    MainMenuComposer menu,
    ITexts texts,
    DraftStore drafts,
    BotRegistry bots,
    IJobs jobs,
    ISettings settings,
    IClock clock,
    ILogger<UserNotifier> logger) : IFlowResults, INotifyUser
{
    /// <summary>How long after an acknowledgement the "still working" notice is due, when nothing has answered.</summary>
    public const string ProgressSetting = "notify.progress_after_seconds";

    /// <summary>How long events about one subject wait to be joined by the next one.</summary>
    public const string CoalesceSetting = "notify.coalesce_seconds";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<int?> AcknowledgeAsync(
        NotifySubject subject,
        string bot,
        long chatId,
        string textKey,
        IReadOnlyList<string>? arguments = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);

        string language = LanguageOf(subject.UserId);
        Screen screen = statuses.Acknowledgement(subject, textKey, arguments, services.Degraded, language);

        // Rule 1: immediately, and directly — this is the answer to a tap somebody is still looking at.
        SendResult sent = await sender.SendNowAsync(bot, chatId, renderer.Render(screen, language), cancellationToken);

        // Rule 2, as a row rather than a timer: a process that dies still owes this person the notice.
        await jobs.EnqueueAsync(
            new NewJob(
                JobKinds.NotifyProgress,
                JsonSerializer.Serialize(new ProgressPayload(subject, bot, chatId), Json),
                clock.UtcNow.AddSeconds(Seconds(ProgressSetting, 45)),
                subject.ModuleCode,
                subject.Key("progress")),
            cancellationToken);

        return sent.MessageId;
    }

    public Task ResultAsync(NotifySubject subject, FlowResult result, int? editMessageId = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(result);

        UserInfo? person = users.FindById(subject.UserId);
        return ReportAsync(
            new FlowResultTarget(
                BotFor(subject.ModuleCode, person),
                person?.TelegramUserId ?? subject.UserId,
                subject.UserId,
                LanguageOf(subject.UserId),
                subject.ModuleCode,
                editMessageId),
            result,
            subject,
            cancellationToken);
    }

    public Task ReportAsync(FlowResultTarget target, FlowResult result, CancellationToken cancellationToken = default) =>
        ReportAsync(target, result, subject: null, cancellationToken);

    public async Task StatusAsync(NotifySubject subject, StatusEvent status, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(status);

        UserInfo? person = users.FindById(subject.UserId);
        if (person is null || !CanHear(person))
        {
            return;
        }

        string language = person.Language;
        string bot = BotFor(subject.ModuleCode, person);
        DateTimeOffset now = clock.UtcNow;

        // Rule 5: is there already something queued about this subject that has not gone out yet?
        if (await store.PendingForSubjectAsync(subject.Key(string.Empty), now, cancellationToken) is { } waiting
            && NotificationPayload.ReadEnvelope(waiting.Payload) is { } pending)
        {
            IReadOnlyList<StatusEvent> merged = [.. Events(pending), status];
            if (await store.RewriteAsync(waiting.Id, Envelope(subject, merged, language), cancellationToken))
            {
                LogCoalesced(logger, subject.ModuleCode, subject.SubjectId, merged.Count);
                return;
            }
        }

        long? queued = await outbox.EnqueueAsync(
            new Notification
            {
                Bot = bot,
                Kind = NotificationKinds.StatusEvent,
                ModuleCode = subject.ModuleCode,
                RecipientUserId = subject.UserId,
                Message = Message(subject, [status], language),
                DedupeKey = subject.Key(status.Code),

                // The window: it waits this long for company, and goes alone if none arrives.
                NotBefore = now.AddSeconds(Seconds(CoalesceSetting, 60)),
            },
            cancellationToken);

        // The row now remembers what it was built from, so the next event can rebuild rather than guess. It is a
        // second statement rather than a field on the module-facing contract: what a message was made of is the
        // outbox's business, and a module has no reason to be able to set it.
        if (queued is { } id)
        {
            await store.RewriteAsync(id, Envelope(subject, [status], language), cancellationToken);
        }
    }

    public async Task ServiceNoticeAsync(
        long userId,
        string bot,
        string textKey,
        IReadOnlyList<string>? arguments = null,
        CancellationToken cancellationToken = default)
    {
        if (users.FindById(userId) is not { } person || !CanHear(person))
        {
            return;
        }

        await outbox.EnqueueAsync(
            new Notification
            {
                Bot = bot,
                Kind = NotificationKinds.ServiceNotice,
                RecipientUserId = userId,
                Message = new OutgoingMessage(statuses.Headline(
                    ProcessingStates.Processing,
                    ModuleCodes.Core,
                    texts.Resolve(textKey, person.Language, [.. arguments ?? []]),
                    objectId: null,
                    reference: null)),
                DedupeKey = $"{ModuleCodes.Core}:service:{userId}:{textKey}:{Localization.Formats.Day(DateOnly.FromDateTime(Localization.Formats.Local(clock.UtcNow).DateTime))}",
            },
            cancellationToken);
    }

    /// <summary>
    /// The one path a result takes, whether a flow of part 08 reported it or a module of part 13 did. The edit is
    /// tried first and its failure is not an error: a person may have deleted the card, and a result that cannot
    /// replace it is still owed to them as a message of its own.
    /// </summary>
    private async Task ReportAsync(FlowResultTarget target, FlowResult result, NotifySubject? subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(result);

        Screen screen = subject is null
            ? Ui.Screens.Result(result, target.ModuleCode, ObjectOf(target))
            : statuses.Result(subject, result, target.Language);
        OutgoingMessage message = renderer.Render(screen, target.Language);

        if (target.EditMessageId is { } card
            && (await sender.EditAsync(target.Bot, target.ChatId, card, message, cancellationToken)).IsSent)
        {
            return;
        }

        await outbox.EnqueueAsync(
            new Notification
            {
                Bot = target.Bot,
                Kind = NotificationKinds.Result,
                ModuleCode = target.ModuleCode,
                RecipientUserId = target.UserId,
                ChatId = target.UserId is null ? target.ChatId : null,
                Message = message,
                DedupeKey = subject?.Key(result.State) ?? DedupeKey(target, result),
            },
            cancellationToken);
    }

    /// <summary>
    /// The events a queued message already lists, read back out of its envelope. They travel with the message
    /// because a second event has to rebuild the whole thing, and re-reading a rendered, escaped text to find out
    /// what it said would be parsing our own output.
    /// </summary>
    private static List<StatusEvent> Events(NotificationEnvelope envelope)
    {
        try
        {
            return envelope.Events is { Length: > 0 } stored
                ? JsonSerializer.Deserialize<List<StatusEvent>>(stored, Json) ?? []
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The message these events add up to; a status message never carries a keyboard of its own.</summary>
    private OutgoingMessage Message(NotifySubject subject, IReadOnlyList<StatusEvent> events, string language) =>
        renderer.Render(statuses.Status(subject, events, language), language) with { ReplyKeyboard = null };

    private string Envelope(NotifySubject subject, IReadOnlyList<StatusEvent> events, string language) =>
        NotificationPayload.Write(new NotificationEnvelope(
            Message(subject, events, language),
            JsonSerializer.Serialize(events, Json)));

    /// <summary>Somebody who blocked the bot hears nothing until they come back (NOTIFICATIONS §6).</summary>
    private static bool CanHear(UserInfo person) => person.CanWork && person.BotBlockedAt is null;

    private string LanguageOf(long userId) => users.FindById(userId)?.Language ?? Languages.Default;

    /// <summary>The bot this person reads: an enabled instance that shows the module the message is about.</summary>
    private string BotFor(string moduleCode, UserInfo? person) =>
        (person is null
            ? null
            : instances.Names.FirstOrDefault(name =>
                instances.Resolve(name).Enabled
                && menu.Serves(name, moduleCode, person)))
        ?? instances.Names.FirstOrDefault(name => instances.Resolve(name).Enabled)
        ?? string.Empty;

    private ObjectInfo? ObjectOf(FlowResultTarget target) =>
        bots.Find(target.Bot) is { } botId && drafts.Peek(botId, target.ChatId)?.Draft.ObjectId is { } id
            ? objects.FindById(id)
            : null;

    private int Seconds(string key, int fallback)
    {
        int value = settings.Resolve<int>(key);
        return value > 0 ? value : fallback;
    }

    private static string? DedupeKey(FlowResultTarget target, FlowResult result) =>
        result is { SubjectType: { Length: > 0 } type, SubjectId: { } id }
            ? $"{target.ModuleCode}:{type}:{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}:{result.State}"
            : null;

    [LoggerMessage(Level = LogLevel.Debug, Message = "Status events for {ModuleCode} #{SubjectId} coalesced into one message of {Count}")]
    private static partial void LogCoalesced(ILogger logger, string moduleCode, long subjectId, int count);
}

/// <summary>What the progress-notice job is given: whose acknowledgement, and where it was sent.</summary>
/// <param name="Subject">The submission that was acknowledged.</param>
/// <param name="Bot">The bot instance it went out on.</param>
/// <param name="ChatId">The chat it went to.</param>
public sealed record ProgressPayload(NotifySubject Subject, string Bot, long ChatId);
