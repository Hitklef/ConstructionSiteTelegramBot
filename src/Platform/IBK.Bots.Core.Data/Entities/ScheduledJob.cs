namespace IBK.Bots.Core.Data.Entities;

/// <summary>What a job may be doing (DB_SCHEMA §1.6).</summary>
public static class JobStatuses
{
    /// <summary>Waiting for its time, or waiting to be tried again.</summary>
    public const string Scheduled = "scheduled";

    /// <summary>Claimed by a worker. A row left here by a crash is claimable again after the lock goes stale.</summary>
    public const string Running = "running";

    public const string Done = "done";

    /// <summary>Failed as often as it is allowed to; an incident carries its code.</summary>
    public const string Error = "error";

    public const string Cancelled = "cancelled";

    public static IReadOnlyList<string> All { get; } = [Scheduled, Running, Done, Error, Cancelled];

    /// <summary>The two a purge may remove; everything else is either live or worth reading (DB_SCHEMA header).</summary>
    public static IReadOnlyList<string> Purgeable { get; } = [Done, Cancelled];
}

/// <summary>
/// <c>core.scheduled_jobs</c> (DB_SCHEMA §1.6): one row per piece of work that outlives the message that asked for
/// it. The row is the queue, the retry state and the audit trail at once — which is the point: a restart, a second
/// container or a crash mid-run costs nothing that is not written down here.
/// </summary>
public sealed class ScheduledJob
{
    public long Id { get; set; }

    /// <summary>Whose work it is; <see langword="null"/> for the platform's own.</summary>
    public string? ModuleCode { get; set; }

    /// <summary>Which handler runs it (<c>core.log_retention</c>, <c>expenses.process_submission</c>).</summary>
    public required string Kind { get; set; }

    /// <summary>What the handler is given, as JSON; the recurring jobs need nothing.</summary>
    public string? Payload { get; set; }

    public DateTimeOffset DueAt { get; set; }

    /// <summary>Five-field cron in Kyiv time when this job repeats; <see langword="null"/> for a one-shot.</summary>
    public string? Cron { get; set; }

    public required string Status { get; set; }

    public int Attempts { get; set; }

    public int MaxAttempts { get; set; }

    /// <summary>Which worker holds it, and since when — how a crashed run is told from a slow one.</summary>
    public string? LockedBy { get; set; }

    public DateTimeOffset? LockedAt { get; set; }

    public string? LastError { get; set; }

    /// <summary>Makes enqueuing idempotent: a retried handler cannot ask for the same work twice.</summary>
    public string? DedupeKey { get; set; }

    /// <summary>The update this grew out of, so one failure reads as one story (plan/06 §4).</summary>
    public Guid CorrelationId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }
}

/// <summary>
/// <c>core.job_runs</c> (DB_SCHEMA §1.6): what actually happened, attempt by attempt. It is separate from the job so
/// that a job retried four times reads as four lines rather than as one row that keeps being overwritten — which is
/// the difference between "it failed" and "it has been failing since Tuesday at 03:10".
/// </summary>
public sealed class JobRun
{
    public long Id { get; set; }

    public long JobId { get; set; }

    public int Attempt { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>done / error, as the attempt ended — not as the job ended.</summary>
    public required string Outcome { get; set; }

    public string? Error { get; set; }

    public int DurationMs { get; set; }
}
