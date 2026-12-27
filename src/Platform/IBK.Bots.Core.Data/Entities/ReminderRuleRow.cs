namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.reminder_rules</c> (DB_SCHEMA §1.6): an admin's standing instruction to notice that something has not been
/// done and say so once. Rows are never deleted — "delete" is the status <c>deleted</c>, like everywhere else
/// (SECURITY §2) — because a rule that stopped sending is a thing somebody will ask about.
/// </summary>
public sealed class ReminderRuleRow
{
    public long Id { get; set; }

    public required string ModuleCode { get; set; }

    /// <summary>The <c>IReminderKind</c> that knows whether anything is missing (<c>staffing_missing</c>).</summary>
    public required string Kind { get; set; }

    /// <summary>object / user.</summary>
    public required string ScopeType { get; set; }

    public long ScopeId { get; set; }

    /// <summary>Kyiv time, because that is what the admin typed and what the foreman lives in (ARCHITECTURE §4).</summary>
    public TimeOnly TimeLocal { get; set; }

    /// <summary>Monday = 1 … Sunday = 7; empty means every day.</summary>
    public int[] DaysOfWeek { get; set; } = [];

    /// <summary>The difference between a reminder and a nag: ask the module first.</summary>
    public bool OnlyIfMissing { get; set; }

    public required string Status { get; set; }

    public long? CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// <c>core.reminder_deliveries</c> (DB_SCHEMA §1.6): one row per rule per day per person, guaranteed by a unique
/// index. That index is the whole mechanism behind "exactly one reminder": the evaluator may run every minute, twice
/// at once, or again after a crash, and the second insert simply loses.
/// </summary>
public sealed class ReminderDelivery
{
    public long Id { get; set; }

    public long RuleId { get; set; }

    /// <summary>The Kyiv day it is about, so a reminder at 23:59 belongs to that day and not to the next one.</summary>
    public DateOnly ForDate { get; set; }

    public long UserId { get; set; }

    public long? ObjectId { get; set; }

    public DateTimeOffset SentAt { get; set; }

    /// <summary>The outbox row it became; <see langword="null"/> when nothing was sent.</summary>
    public long? NotificationId { get; set; }

    /// <summary>sent / skipped_done / skipped_inactive — why this person heard from us, or did not.</summary>
    public required string Outcome { get; set; }
}
