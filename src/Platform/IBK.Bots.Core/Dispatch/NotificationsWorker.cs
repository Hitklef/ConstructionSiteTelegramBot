using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Data.Dispatch;
using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Core.Resilience;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Dispatch;

/// <summary>
/// The outbox worker (plan/07 §4). One pass a second; each pass takes at most one message per chat, so the per-chat
/// limit of one message a second is a property of the loop rather than a timer somebody has to keep. Everything else
/// it does is about being honest when sending does not work: a person who blocked the bot is recorded as such and
/// never written to again (part 23 reads that), a message Telegram refuses is finished with its reason rather than
/// retried for ever, and a message that failed because Telegram was unreachable comes back in a minute, then five,
/// then thirty, and is given up on after five attempts with an incident somebody can act on.
/// </summary>
public sealed partial class NotificationsWorker(
    NotificationStore store,
    IBotSender sender,
    IUserDirectory users,
    IUserAdministration people,
    IIncidentService incidents,
    BotRegistry bots,
    DispatchTuning tuning,
    MigrationState migrations,
    Breakers breakers,
    IClock clock,
    ILogger<NotificationsWorker> logger) : BackgroundService
{
    /// <summary>How many chats one pass may serve; the transport's own pacing is the real ceiling.</summary>
    public const int BatchSize = 50;

    /// <summary>After this many attempts a message is given up on (plan/07 §4).</summary>
    public const int MaximumAttempts = 5;

    /// <summary>The waits between attempts: one minute, five, then thirty.</summary>
    public static TimeSpan Backoff(int attempts) => attempts switch
    {
        <= 1 => TimeSpan.FromMinutes(1),
        2 => TimeSpan.FromMinutes(5),
        _ => TimeSpan.FromMinutes(30),
    };

    /// <summary>How many messages this worker has sent since the process started (<c>/metrics</c>, the digest).</summary>
    public int Sent { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await migrations.WaitForCompletionAsync(stoppingToken);
            if (!bots.IsLoaded)
            {
                await bots.LoadAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        using PeriodicTimer timer = new(tuning.NotificationPass);
        while (await SafeWaitAsync(timer, stoppingToken))
        {
            try
            {
                await RunPassAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A worker that dies of one bad pass stops every notification in the system.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogPassFailed(logger, exception);
            }
        }
    }

    /// <summary>One pass: take what is due, one per chat, and send it.</summary>
    public async Task<int> RunPassAsync(CancellationToken cancellationToken)
    {
        // SECURITY §4 (part 24): when Telegram has not answered five sends in a row, the outbox waits a minute instead
        // of claiming and failing another fifty; the rows stay due and go on the first pass after.
        Breaker circuit = breakers.For(Dependencies.Telegram);
        if (!circuit.Allow())
        {
            return 0;
        }

        DateTimeOffset now = clock.UtcNow;
        IReadOnlyList<PendingNotification> due = await store.ClaimAsync(BatchSize, now, cancellationToken);
        if (due.Count == 0)
        {
            // Nothing to try the half-open breaker on: the trial goes back, or the next pass with a row due would
            // wait for a trial that nobody is going to report.
            circuit.Release();
            return 0;
        }

        // The rows are for different chats by construction, so they are independent; the transport's rate limiter
        // is what keeps the platform inside Telegram's global ceiling.
        await Task.WhenAll(due.Select(notification => SendAsync(notification, cancellationToken)));
        return due.Count;
    }

    private async Task SendAsync(PendingNotification notification, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.UtcNow;
        UserInfo? person = notification.RecipientUserId is { } userId ? users.FindById(userId) : null;
        if (Chat(notification, person) is not { } chatId)
        {
            await store.MarkFinishedAsync(notification.Id, NotificationStatuses.Skipped, "the recipient has no chat", now, cancellationToken);
            return;
        }

        if (NotificationPayload.Read(notification.Payload) is not { } message)
        {
            await store.MarkFinishedAsync(notification.Id, NotificationStatuses.Skipped, "the payload cannot be read by this version", now, cancellationToken);
            return;
        }

        string bot = BotName(notification.BotId);
        using IDisposable? correlation = notification.CorrelationId is { } id ? CorrelationScope.Begin(id) : null;
        SendResult result = await sender.SendNowAsync(bot, chatId, message, cancellationToken);
        switch (result.Outcome)
        {
            case SendOutcome.Sent:
                await store.MarkSentAsync(notification.Id, result.MessageId ?? 0, clock.UtcNow, cancellationToken);
                Sent++;
                breakers.For(Dependencies.Telegram).Succeeded();
                break;

            case SendOutcome.Blocked:
                // Telegram answered — the dependency is up, whatever it said about this chat.
                breakers.For(Dependencies.Telegram).Succeeded();
                await BlockedAsync(notification, person, result, cancellationToken);
                break;

            case SendOutcome.Refused:
                breakers.For(Dependencies.Telegram).Succeeded();
                LogRefused(logger, notification.Id, result.Error ?? "refused");
                await store.MarkFinishedAsync(notification.Id, NotificationStatuses.Error, result.Error, clock.UtcNow, cancellationToken);
                break;

            default:
                if (breakers.For(Dependencies.Telegram).Failed())
                {
                    LogBreakerOpened(logger, Breaker.DefaultThreshold, Breaker.DefaultOpenFor.TotalSeconds);
                }

                await RetryAsync(notification, result, cancellationToken);
                break;
        }
    }

    /// <summary>The person blocked the bot: the message is not an error, and nothing else is queued for them (part 23).</summary>
    private async Task BlockedAsync(PendingNotification notification, UserInfo? person, SendResult result, CancellationToken cancellationToken)
    {
        await store.MarkFinishedAsync(notification.Id, NotificationStatuses.SkippedBlocked, result.Error, clock.UtcNow, cancellationToken);
        if (person is { BotBlockedAt: null })
        {
            await people.SetBotBlockedAsync(person.Id, blocked: true, cancellationToken);
            LogBlocked(logger, person.Id);
        }
    }

    /// <summary>Telegram could not be reached: back off, and after five attempts stop and say so.</summary>
    private async Task RetryAsync(PendingNotification notification, SendResult result, CancellationToken cancellationToken)
    {
        if (notification.Attempts >= MaximumAttempts)
        {
            await store.MarkFinishedAsync(notification.Id, NotificationStatuses.Error, result.Error, clock.UtcNow, cancellationToken);

            // A monitoring line that could not be delivered is not reported as an incident: the incident would be
            // queued as another monitoring line, which would fail the same way, for ever. The log line stands instead.
            if (notification.Kind == NotificationKinds.Monitoring)
            {
                LogRefused(logger, notification.Id, result.Error ?? "unreachable");
                return;
            }

            await incidents.RecordAsync(
                new AppError(CoreEvents.NotificationFailed, ErrorLevel.Notice, result.Error ?? "unreachable"),
                new IncidentContext(CorrelationId: notification.CorrelationId, UserId: notification.RecipientUserId),
                cancellationToken);
            return;
        }

        await store.RescheduleAsync(notification.Id, clock.UtcNow + Backoff(notification.Attempts), result.Error, cancellationToken);
    }

    /// <summary>Where it goes: the chat it was queued for, or the recipient's own chat.</summary>
    private static long? Chat(PendingNotification notification, UserInfo? person) =>
        notification.ChatId ?? person?.TelegramUserId;

    private string BotName(long botId) =>
        bots.Find(botId) ?? throw new InvalidOperationException($"Notification for bot id {botId}, which is not in core.bots.");

    private static async Task<bool> SafeWaitAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Telegram did not take {Threshold} messages in a row; the outbox waits {Seconds} s before the next pass")]
    private static partial void LogBreakerOpened(ILogger logger, int threshold, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A pass of the notifications worker failed; the next one will pick the messages up again")]
    private static partial void LogPassFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} has blocked the bot; nothing more is queued for them")]
    private static partial void LogBlocked(ILogger logger, long userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Telegram refused notification {NotificationId} for good: {Reason}")]
    private static partial void LogRefused(ILogger logger, long notificationId, string reason);
}
