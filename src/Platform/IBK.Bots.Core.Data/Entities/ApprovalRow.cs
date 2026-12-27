namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.approvals</c> (DB_SCHEMA §1.5): one decision somebody owes somebody else. Core stores what it needs to
/// find the subject again and to ask the right people — never the subject itself, which stays in the module's schema
/// where it belongs.
/// </summary>
public sealed class ApprovalRow
{
    public long Id { get; set; }

    public required string ModuleCode { get; set; }

    /// <summary>Which <c>IApprovalHandler</c> renders and applies it.</summary>
    public required string Kind { get; set; }

    /// <summary>The module's own word for the thing: <c>invoice</c>, <c>request</c>.</summary>
    public required string SubjectType { get; set; }

    public long SubjectId { get; set; }

    public long? ObjectId { get; set; }

    public long RequestedBy { get; set; }

    /// <summary>The role that decides; everybody active who holds it is asked.</summary>
    public required string AssignedRole { get; set; }

    /// <summary>One named person instead, when the module knows who must decide.</summary>
    public long? AssignedUserId { get; set; }

    public required string Status { get; set; }

    public long? DecidedBy { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary>The whole decision as it was taken, items and all — the record of what was actually agreed.</summary>
    public string? Decision { get; set; }

    /// <summary>The reason, separate from the JSON because it is the part a person reads.</summary>
    public string? Comment { get; set; }

    public DateTimeOffset? DueAt { get; set; }

    public Guid CorrelationId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// Where the card was drawn — chat and message per recipient — so the decision can edit every copy of it rather
    /// than leaving offers standing on other people's phones.
    /// </summary>
    public string? CardMessageRefs { get; set; }
}

/// <summary>
/// <c>core.approval_events</c> (DB_SCHEMA §1.5): who did what, and when. It is not a log — it is the answer to "who
/// approved this?", asked months later by somebody holding an invoice.
/// </summary>
public sealed class ApprovalEventRow
{
    public long Id { get; set; }

    public long ApprovalId { get; set; }

    public DateTimeOffset At { get; set; }

    /// <summary>Who; <see langword="null"/> when the platform itself did it.</summary>
    public long? ActorUserId { get; set; }

    public required string Action { get; set; }

    public string? Details { get; set; }
}
