using System.Text.Json;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Jobs;
using IBK.Bots.Core.Localization;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Notifications;

/// <summary>
/// "Ще хвилинку" — once, and only when it is true (NOTIFICATIONS §3.2). Waiting without knowing whether anything is
/// happening is the worst minute of using a bot, and one honest line removes it. Two things make it bearable rather
/// than annoying: it is never repeated, and it is not sent at all when the work has already finished.
/// <para>
/// It is a job rather than a timer because the process that acknowledged the submission may not be the process that
/// is alive forty-five seconds later. Its dedup key is the subject, so a retried acknowledgement cannot queue a
/// second one.
/// </para>
/// </summary>
public sealed partial class ProgressNoticeJob(
    IEnumerable<IProcessingStatusProvider> providers,
    IBotSender sender,
    ScreenRenderer renderer,
    StatusMessageRenderer statuses,
    IUserDirectory users,
    ITexts texts,
    IClock clock,
    ILogger<ProgressNoticeJob> logger) : IJobHandler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Kind => JobKinds.NotifyProgress;

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (Read(context.Payload) is not { } work || users.FindById(work.Subject.UserId) is not { } person)
        {
            return;
        }

        // Has it already answered? The module's own provider is the one thing that knows, and every module has one.
        if (await MovedOnAsync(work.Subject, person, cancellationToken))
        {
            return;
        }

        string language = person.Language;
        Screen screen = new(
            string.Empty,
            statuses.Headline(
                ProcessingStates.Processing,
                work.Subject.ModuleCode,
                texts.Resolve("notify.progress", language),
                work.Subject.ObjectId,
                work.Subject.Reference));

        await sender.SendNowAsync(work.Bot, work.ChatId, renderer.Render(screen, language), cancellationToken);
        LogNoticed(logger, work.Subject.ModuleCode, work.Subject.SubjectId);
    }

    /// <summary>
    /// Whether the subject has left <c>received</c>/<c>processing</c> since the acknowledgement. A module with no
    /// provider cannot be asked, and then the notice is sent: the person is waiting either way, and the contract
    /// test suite of this part is what makes sure a real module always has one.
    /// </summary>
    private async Task<bool> MovedOnAsync(Abstractions.Notifications.NotifySubject subject, UserInfo person, CancellationToken cancellationToken)
    {
        if (providers.FirstOrDefault(provider => provider.ModuleCode == subject.ModuleCode) is not { } provider)
        {
            return false;
        }

        DateOnly today = Formats.Today(clock);
        IReadOnlyList<ProcessingItem> items = await provider.TodayAsync(person.Id, today, person.Language, cancellationToken);
        return items.FirstOrDefault(item => item.SubjectType == subject.SubjectType && item.SubjectId == subject.SubjectId) is { } found
            && found.State is not (ProcessingStates.Received or ProcessingStates.Processing);
    }

    private static ProgressPayload? Read(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ProgressPayload>(payload, Json);
        }
        catch (JsonException)
        {
            // A row from a version that shaped this differently; saying nothing is the right answer.
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Progress notice sent for {ModuleCode} #{SubjectId}")]
    private static partial void LogNoticed(ILogger logger, string moduleCode, long subjectId);
}

/// <summary>
/// One message a day listing what somebody sent (NOTIFICATIONS §3.8). It is the only extra the platform offers and
/// it is off by default, which is the whole point of rule 8: the messages people do get are worth reading because
/// there are so few of them. Somebody who wants the summary switches it on for themselves.
/// </summary>
public sealed partial class DailySummaryJob(
    IEnumerable<IProcessingStatusProvider> providers,
    INotifications outbox,
    ScreenRenderer renderer,
    StatusMessageRenderer statuses,
    IUserDirectory users,
    Abstractions.Configuration.IBotInstanceCatalog instances,
    ISettings settings,
    IClock clock,
    ILogger<DailySummaryJob> logger) : IJobHandler
{
    public const string EnabledSetting = "notify.daily_summary";

    public const string TimeSetting = "notify.daily_summary_time";

    public string Kind => JobKinds.NotifyDailySummary;

    /// <summary>The time an admin set, rather than the cron: changing the setting moves tonight's message.</summary>
    public DateTimeOffset? NextRun(DateTimeOffset after)
    {
        TimeOnly at = settings.Resolve<TimeOnly>(TimeSetting);
        DateOnly today = DateOnly.FromDateTime(Formats.Local(after).DateTime);
        DateTimeOffset tonight = Formats.FromKyiv(today, at);
        return tonight > after ? tonight : Formats.FromKyiv(today.AddDays(1), at);
    }

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        DateOnly day = Formats.Today(clock);
        string? bot = instances.Names.FirstOrDefault(name => instances.Resolve(name).Enabled);
        if (bot is null)
        {
            return;
        }

        int sent = 0;
        foreach (UserInfo person in users.All().Where(static person => person.CanWork && person.BotBlockedAt is null))
        {
            if (!settings.Resolve<bool>(EnabledSetting, person.Id))
            {
                continue;
            }

            List<ProcessingItem> items = [];
            foreach (IProcessingStatusProvider provider in providers)
            {
                items.AddRange(await provider.TodayAsync(person.Id, day, person.Language, cancellationToken));
            }

            // Nothing sent today is not news; an empty summary would be exactly the message rule 8 forbids.
            if (items.Count == 0)
            {
                continue;
            }

            await outbox.EnqueueAsync(
                new Notification
                {
                    Bot = bot,
                    Kind = NotificationKinds.Digest,
                    RecipientUserId = person.Id,
                    Message = renderer.Render(
                        statuses.DailySummary([.. items.OrderByDescending(static item => item.At)], day, person.Language),
                        person.Language),
                    DedupeKey = $"{ModuleCodes.Core}:summary:{person.Id}:{day:yyyy-MM-dd}",
                },
                cancellationToken);
            sent++;
        }

        if (sent > 0)
        {
            LogSummarised(logger, sent);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Daily summary queued for {Count} person(s)")]
    private static partial void LogSummarised(ILogger logger, int count);
}
