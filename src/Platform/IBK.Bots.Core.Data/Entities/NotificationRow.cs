namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.notifications</c> (DB_SCHEMA §1.4): one message the platform decided to send on its own. Everything
/// non-interactive goes through this table — results, status changes, reminders, approvals, digests, monitoring —
/// because a message that exists only in memory is a message that a restart loses, and because a queue in a table is
/// a queue an admin can look at.
/// Purge-only: sent and skipped rows are dropped after <c>notifications.retention_days</c> (30).
/// </summary>
public sealed class NotificationRow
{
    public long Id { get; set; }

    public long BotId { get; set; }

    public required string ModuleCode { get; set; }

    /// <summary>One of <c>NotificationKinds</c>.</summary>
    public required string Kind { get; set; }

    /// <summary>Who it is for; their chat is looked up when <see cref="ChatId"/> is not set.</summary>
    public long? RecipientUserId { get; set; }

    /// <summary>Where it goes when that is not a person (the monitoring group, a role chat).</summary>
    public long? ChatId { get; set; }

    /// <summary>The message itself, as JSON — the platform's <c>OutgoingMessage</c>.</summary>
    public required string Payload { get; set; }

    /// <summary>
    /// <c>&lt;module&gt;:&lt;subject_type&gt;:&lt;subject_id&gt;:&lt;event&gt;[:&lt;date&gt;]</c>, unique across the
    /// table. This is what makes a retried job safe: the second attempt to say the same thing is refused by the
    /// database rather than by a check that could race with itself.
    /// </summary>
    public string? DedupeKey { get; set; }

    /// <summary>One of <c>NotificationStatuses</c>.</summary>
    public required string Status { get; set; }

    public int Attempts { get; set; }

    /// <summary>Do not send before this; the backoff moves it, a reminder is queued with it in the future.</summary>
    public DateTimeOffset NotBefore { get; set; }

    /// <summary>Telegram's id of the message that was sent; the proof that makes a retry idempotent.</summary>
    public long? SentMessageId { get; set; }

    public string? LastError { get; set; }

    public Guid? CorrelationId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? SentAt { get; set; }
}
