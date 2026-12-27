namespace IBK.Bots.Core.Abstractions.Telegram;

/// <summary>
/// The one way out (plan/07 §4). Two paths, and the difference matters: <see cref="SendNowAsync"/> is the answer a
/// person is waiting for — it is awaited, it is paced only by Telegram's own limits, and its result is the caller's
/// business; everything else goes through <see cref="INotifications"/>, which retries, spaces and deduplicates
/// without anyone waiting.
/// </summary>
public interface IBotSender
{
    Task<SendResult> SendNowAsync(string bot, long chatId, OutgoingMessage message, CancellationToken cancellationToken = default);

    Task<SendResult> EditAsync(string bot, long chatId, int messageId, OutgoingMessage message, CancellationToken cancellationToken = default);

    /// <summary>Sends a file the platform made — a rendered report (part 19).</summary>
    Task<DocumentResult> SendDocumentAsync(string bot, long chatId, OutgoingDocument document, CancellationToken cancellationToken = default);

    /// <summary>Answers a button press; failures are swallowed, because a toast is never worth failing a handler for.</summary>
    Task AnswerCallbackAsync(string bot, string callbackId, string? toast = null, CancellationToken cancellationToken = default);

    /// <summary>The "typing…" hint; swallowed in the same way.</summary>
    Task TypingAsync(string bot, long chatId, CancellationToken cancellationToken = default);
}

/// <summary>
/// The outbox (DB_SCHEMA §1.4 <c>core.notifications</c>): everything the platform says on its own initiative — a
/// result, a status change, a reminder, an approval, a digest, a monitoring line. Enqueuing is a row and returns at
/// once; the worker does the sending, at one message per chat per second, with backoff and without ever sending the
/// same thing twice.
/// </summary>
public interface INotifications
{
    /// <summary>
    /// Queues one message. Returns its id, or <see langword="null"/> when a row with the same
    /// <see cref="Notification.DedupeKey"/> is already queued — which is not a failure but the point of the key.
    /// </summary>
    Task<long?> EnqueueAsync(Notification notification, CancellationToken cancellationToken = default);
}

/// <summary>One queued message.</summary>
public sealed record Notification
{
    /// <summary>The bot instance that will send it.</summary>
    public required string Bot { get; init; }

    /// <summary>One of <see cref="NotificationKinds"/> — what an admin sees when looking at the queue.</summary>
    public required string Kind { get; init; }

    /// <summary>What to send.</summary>
    public required OutgoingMessage Message { get; init; }

    public string ModuleCode { get; init; } = ModuleCodes.Core;

    /// <summary>Who it is for; the worker looks up their chat when <see cref="ChatId"/> is not given.</summary>
    public long? RecipientUserId { get; init; }

    /// <summary>Where it goes, when that is not a person's private chat (the monitoring group, a role chat).</summary>
    public long? ChatId { get; init; }

    /// <summary>
    /// <c>&lt;module&gt;:&lt;subject_type&gt;:&lt;subject_id&gt;:&lt;event&gt;[:&lt;date&gt;]</c> — the canonical shape
    /// (DB_SCHEMA §1.4). Unique across the table, so a retried job cannot say the same thing twice.
    /// </summary>
    public string? DedupeKey { get; init; }

    /// <summary>Do not send before this; the default is "as soon as the worker gets to it".</summary>
    public DateTimeOffset? NotBefore { get; init; }

    /// <summary>The update this message came out of; taken from the ambient scope when not given.</summary>
    public Guid? CorrelationId { get; init; }
}

/// <summary>The kinds of <c>core.notifications</c> (DB_SCHEMA §1.4).</summary>
public static class NotificationKinds
{
    /// <summary>The outcome of something the person asked for.</summary>
    public const string Result = "result";

    /// <summary>Something changed that they are following (part 23).</summary>
    public const string StatusEvent = "status_event";

    public const string Reminder = "reminder";

    public const string Approval = "approval";

    /// <summary>The platform telling people about itself — maintenance, a degraded dependency.</summary>
    public const string ServiceNotice = "service_notice";

    public const string Digest = "digest";

    /// <summary>A line for the developers' group.</summary>
    public const string Monitoring = "monitoring";

    /// <summary>An incident an admin has to see now.</summary>
    public const string IncidentAlert = "incident_alert";

    public static IReadOnlyList<string> All { get; } =
        [Result, StatusEvent, Reminder, Approval, ServiceNotice, Digest, Monitoring, IncidentAlert];

    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind, StringComparer.Ordinal);
}

/// <summary>The life of a queued message (DB_SCHEMA §1.4 <c>notifications.status</c>).</summary>
public static class NotificationStatuses
{
    public const string Pending = "pending";

    public const string Sent = "sent";

    /// <summary>Not sent on purpose — the recipient has no chat, the message is no longer true.</summary>
    public const string Skipped = "skipped";

    /// <summary>Not sent because the person blocked the bot; part 23 stops queueing for them.</summary>
    public const string SkippedBlocked = "skipped_blocked";

    /// <summary>Sending failed for good after every attempt; <c>last_error</c> says why.</summary>
    public const string Error = "error";

    public static IReadOnlyList<string> All { get; } = [Pending, Sent, Skipped, SkippedBlocked, Error];

    public static bool IsKnown(string? status) => status is not null && All.Contains(status, StringComparer.Ordinal);
}
