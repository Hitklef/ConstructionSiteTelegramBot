namespace IBK.Bots.Materials.Infrastructure.Persistence.Entities;

/// <summary>
/// <c>materials.resource_versions</c> (DB_SCHEMA §4). The model exists for the migration; the stores read and write
/// these columns through Npgsql, as every other store in this solution does.
/// </summary>
public sealed class ResourceVersionRow
{
    public long Id { get; set; }

    public long ObjectId { get; set; }

    /// <summary>1 for the first import of this object, 2 for the next; never reused.</summary>
    public int VersionNo { get; set; }

    /// <summary>Exactly one version of an object is current; the partial unique index says so.</summary>
    public bool IsCurrent { get; set; }

    public long? LoadedBy { get; set; }

    public DateTimeOffset LoadedAt { get; set; }

    /// <summary>The <c>core.files</c> row of the uploaded workbook, when it came as a file.</summary>
    public long? SourceFileId { get; set; }

    /// <summary>What the reader made of the file — the header row, what it skipped — for the record.</summary>
    public string? Note { get; set; }

    public int Positions { get; set; }
}

/// <summary><c>materials.resource_items</c>: the positions of one version of an estimate.</summary>
public sealed class ResourceItemRow
{
    public long Id { get; set; }

    public long VersionId { get; set; }

    /// <summary>Denormalised from the version so a lookup by object needs no join.</summary>
    public long ObjectId { get; set; }

    /// <summary>The number a foreman types; text, because estimates number «1.1» and «47-3».</summary>
    public string PosNo { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Unit { get; set; } = string.Empty;

    public decimal QtyPlan { get; set; }

    public long PricePlanKop { get; set; }

    /// <summary>Set when the estimator wrote the position by hand into a version the file had made (plan/15 §14).</summary>
    public DateTimeOffset? AddedAt { get; set; }

    public long? AddedBy { get; set; }

    /// <summary>Set when the estimator said the material had run out; the position stays, a request for it is ⛔.</summary>
    public DateTimeOffset? ExhaustedAt { get; set; }

    public long? ExhaustedBy { get; set; }

    /// <summary>
    /// Set when the estimator struck the position off. The mark sits on every row of the material across the
    /// object's versions, so the number is free and what was asked for under it stays its own in the reports.
    /// </summary>
    public DateTimeOffset? RemovedAt { get; set; }

    public long? RemovedBy { get; set; }
}

/// <summary><c>materials.requests</c>: the header, and the number everybody calls it by.</summary>
public sealed class RequestRow
{
    public long Id { get; set; }

    /// <summary><c>SON-00045</c>.</summary>
    public string PublicId { get; set; } = string.Empty;

    public long ObjectId { get; set; }

    public long CreatedBy { get; set; }

    /// <summary>Exactly what the foreman typed, so a misreading can always be traced back to it.</summary>
    public string? RawText { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// <c>materials.request_items</c>: one position of a request, and every fact about what has happened to it. The
/// status is not here — it is read off these columns (<c>v_request_items</c>), so it can never disagree with them.
/// </summary>
public sealed class RequestItemRow
{
    public long Id { get; set; }

    public long RequestId { get; set; }

    /// <summary>Denormalised from the request: every screen of this module filters by object first.</summary>
    public long ObjectId { get; set; }

    public int LineNo { get; set; }

    /// <summary>The sheet position it was resolved to; null for an off-sheet line.</summary>
    public long? ResourceItemId { get; set; }

    public string? PosNo { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Unit { get; set; } = string.Empty;

    public decimal QtyOrdered { get; set; }

    /// <summary>🔴 nothing on the sheet answers to it — allowed, and recorded.</summary>
    public bool OffSheet { get; set; }

    /// <summary>⚠️ more than the sheet left at the moment it was asked for.</summary>
    public bool OverPlan { get; set; }

    /// <summary>⛔ the position had been marked as run out when it was asked for (plan/15 §14).</summary>
    public bool Exhausted { get; set; }

    public DateTimeOffset? ApprovedAt { get; set; }

    public long? ApprovedBy { get; set; }

    public DateTimeOffset? RejectedAt { get; set; }

    public long? RejectedBy { get; set; }

    /// <summary>Why it was refused; the office cannot refuse without saying.</summary>
    public string? RejectComment { get; set; }

    public DateTimeOffset? OrderedAt { get; set; }

    public long? OrderedBy { get; set; }

    public DateOnly? ExpectedDate { get; set; }

    public string? Comment { get; set; }

    public DateTimeOffset? CancelledAt { get; set; }

    public long? CancelledBy { get; set; }

    /// <summary>Closed by hand — what was not delivered will not be (plan/15 §10, «🔒 Закрити заявку»).</summary>
    public DateTimeOffset? ClosedAt { get; set; }

    public long? ClosedBy { get; set; }

    /// <summary>Why it was closed with less than was ordered; the foreman reads it.</summary>
    public string? CloseReason { get; set; }
}

/// <summary><c>materials.request_events</c>: what happened to a line, when, and who did it.</summary>
public sealed class RequestEventRow
{
    public long Id { get; set; }

    public long RequestItemId { get; set; }

    public DateTimeOffset At { get; set; }

    public long? ActorUserId { get; set; }

    public string Event { get; set; } = string.Empty;

    /// <summary>Whatever the event needs said — a comment, a date — as JSON.</summary>
    public string? Details { get; set; }
}
