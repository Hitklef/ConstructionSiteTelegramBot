using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Data.Reminders;
using IBK.Bots.Core.Jobs;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Modules;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Reminders;

/// <summary>
/// Works out who has not done what today, and tells them once (plan/10 §4). It runs every minute and is deliberately
/// dull: a rule whose local time has passed, the people it is about, one question to the module that owns the kind,
/// and a message — or nothing, when there is nothing to say.
/// <para>
/// Two decisions carry the whole thing. <b>The claim comes before the work</b>: the delivery row is inserted first,
/// so whoever wins the unique index is the only one who asks the module and the only one who sends — which is what
/// makes running this in two containers, or twice after a crash, harmless. And <b>a reminder is asked for, not
/// assumed</b>: <c>only_if_missing</c> means the module is asked whether the thing is actually still missing, which
/// is the difference between a reminder and a nag, and the reason people leave the bot un-muted.
/// </para>
/// </summary>
public sealed partial class ReminderEvaluator(
    ReminderStore store,
    ReminderKindRegistry kinds,
    MainMenuComposer menu,
    IBotInstanceCatalog instances,
    IUserDirectory users,
    IObjectDirectory objects,
    INotifications outbox,
    ITexts texts,
    IClock clock,
    ILogger<ReminderEvaluator> logger) : IJobHandler
{
    public string Kind => JobKinds.RemindersEvaluate;

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.UtcNow;
        DateTimeOffset local = Formats.Local(now);
        DateOnly today = DateOnly.FromDateTime(local.DateTime);
        TimeOnly passed = TimeOnly.FromDateTime(local.DateTime);

        int sent = 0;
        foreach (ReminderRule rule in await store.DueAsync(passed, cancellationToken))
        {
            if (!rule.Covers(local.DayOfWeek) || kinds.Find(rule.Kind) is not { } kind)
            {
                continue;
            }

            foreach (UserInfo person in Recipients(rule))
            {
                sent += await RemindAsync(rule, kind, person, today, now, cancellationToken) ? 1 : 0;
            }
        }

        if (sent > 0)
        {
            LogSent(logger, sent);
        }
    }

    /// <summary>
    /// Who a rule is about. A rule on a person is about that person; a rule on an object is about the active foremen
    /// assigned to it today — which is why an admin writes one rule for a site rather than one per foreman, and why
    /// somebody taken off the site stops being reminded without anybody editing anything.
    /// </summary>
    private IReadOnlyList<UserInfo> Recipients(ReminderRule rule) =>
        rule.ScopeType == ReminderScopes.ObjectScope
            ? users.AssignedTo(rule.ScopeId)
            : users.FindById(rule.ScopeId) is { } person ? [person] : [];

    /// <summary>One person, one rule, one day. <see langword="true"/> when a message was actually queued.</summary>
    private async Task<bool> RemindAsync(
        ReminderRule rule,
        IReminderKind kind,
        UserInfo person,
        DateOnly today,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        long? objectId = rule.ScopeType == ReminderScopes.ObjectScope ? rule.ScopeId : null;

        // The claim decides who does the rest of this. A second worker gets nothing back and stops here.
        if (await store.ClaimDeliveryAsync(rule.Id, today, person.Id, objectId, ReminderOutcomes.Sent, now, cancellationToken) is not { } deliveryId)
        {
            return false;
        }

        // Everything after the claim is inside the try: the claim was taken for a message, and whatever stops the
        // message — the module's own question throwing, the outbox, a cancelled pass — gives the claim back, or the
        // retry a minute later finds the row claimed and the person is never reminded that day (fixed 2026-10-02;
        // until then only the enqueue was covered).
        try
        {
            if (!person.CanWork || (objectId is { } site && !person.CanUseObject(site)))
            {
                await store.AttachNotificationAsync(deliveryId, null, ReminderOutcomes.SkippedInactive, cancellationToken);
                return false;
            }

            if (rule.OnlyIfMissing && !await kind.IsMissingAsync(person.Id, objectId, today, cancellationToken))
            {
                await store.AttachNotificationAsync(deliveryId, null, ReminderOutcomes.SkippedDone, cancellationToken);
                return false;
            }

            if (Bot(kind.ModuleCode, person) is not { } bot)
            {
                // Nobody can act on a reminder for a module no bot of theirs exposes; saying it would only confuse.
                await store.AttachNotificationAsync(deliveryId, null, ReminderOutcomes.SkippedInactive, cancellationToken);
                return false;
            }

            long? notificationId = await outbox.EnqueueAsync(
                new Notification
                {
                    Bot = bot,
                    Kind = NotificationKinds.Reminder,
                    ModuleCode = kind.ModuleCode,
                    RecipientUserId = person.Id,
                    Message = Message(kind, person, today, objectId, deliveryId),
                    DedupeKey = DedupeKey(kind.ModuleCode, rule.Id, today, person.Id),
                },
                cancellationToken);

            await store.AttachNotificationAsync(deliveryId, notificationId, ReminderOutcomes.Sent, cancellationToken);
            return true;
        }
        catch (Exception exception)
        {
            // The claim was spent on a message that never went out; giving it back is what lets the retry work.
            await store.ReleaseDeliveryAsync(deliveryId, CancellationToken.None);
            if (exception is not OperationCanceledException)
            {
                LogFailed(logger, rule.Id, person.Id, exception);
            }

            throw;
        }
    }

    /// <summary>The reminder itself: the module's own line, and the one button that does something about it.</summary>
    /// <summary>
    /// What the person reads. The kind's text is given the day and the object's name — a foreman with three sites
    /// needs to know which one is missing before he decides whether to press anything (part 14, the first kind).
    /// A text that mentions only one of them simply ignores the other argument.
    /// </summary>
    private OutgoingMessage Message(IReminderKind kind, UserInfo person, DateOnly today, long? objectId, long deliveryId)
    {
        string language = person.Language;
        string site = objectId is { } id ? objects.FindById(id)?.Name ?? string.Empty : string.Empty;
        string text = texts.Resolve(kind.TextKey, language, Formats.Day(today), site);
        return new OutgoingMessage($"{texts.Resolve("reminder.title", language)}\n{text}")
        {
            InlineKeyboard = InlineKeyboard.OneButton(texts.Resolve("reminder.start", language), ReminderCallbacks.Start(deliveryId)),
        };
    }

    /// <summary>
    /// The bot the reminder comes from: one this person has, that shows the module the reminder is about. A person
    /// on the office bot is not reminded about a site they cannot open from it.
    /// </summary>
    private string? Bot(string moduleCode, UserInfo person) =>
        instances.Names.FirstOrDefault(name =>
            instances.Resolve(name).Enabled && menu.Serves(name, moduleCode, person));

    /// <summary>
    /// <c>&lt;module&gt;:reminder_rule:&lt;rule&gt;:&lt;date&gt;:&lt;user&gt;</c> (DB_SCHEMA §1.4). The delivery row
    /// already makes one reminder a day; this makes it one message, even if the outbox is asked twice.
    /// </summary>
    public static string DedupeKey(string moduleCode, long ruleId, DateOnly day, long userId) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{moduleCode}:reminder_rule:{ruleId}:{day:yyyy-MM-dd}:{userId}");

    [LoggerMessage(Level = LogLevel.Information, Message = "Reminders: {Sent} message(s) queued")]
    private static partial void LogSent(ILogger logger, int sent);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The reminder of rule {RuleId} for user {UserId} could not be queued; the claim was released")]
    private static partial void LogFailed(ILogger logger, long ruleId, long userId, Exception exception);
}
