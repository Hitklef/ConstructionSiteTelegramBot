namespace IBK.Bots.Core.Abstractions.Approvals;

/// <summary>Where an approval is in its life (DB_SCHEMA §1.5). Only <c>pending</c> can still be decided.</summary>
public static class ApprovalStatuses
{
    public const string Pending = "pending";

    public const string Approved = "approved";

    /// <summary>Some items were changed or rejected while others were approved — the common answer to an invoice.</summary>
    public const string Corrected = "corrected";

    public const string Rejected = "rejected";

    /// <summary>Nothing expires by itself in release 1; the status exists for the day something does.</summary>
    public const string Expired = "expired";

    /// <summary>The submitter withdrew the thing before anybody decided.</summary>
    public const string Cancelled = "cancelled";

    public static bool IsKnown(string? status) =>
        status is Pending or Approved or Corrected or Rejected or Expired or Cancelled;

    /// <summary>Whether a decision is still possible; everything else has been settled by somebody.</summary>
    public static bool IsOpen(string? status) => status == Pending;
}

/// <summary>
/// What one item of a decision says (plan/25 §4). An invoice is approved line by line far more often than as a whole,
/// which is why a verdict is a list rather than a boolean.
/// </summary>
/// <summary>What a flow started from a card is given to find its approval (plan/25 §10).</summary>
public static class ApprovalFlowValues
{
    /// <summary>The approval's id, as a string — a flow is started with strings (<c>FlowStart.Values</c>).</summary>
    public const string ApprovalId = "approval_id";
}

public static class ItemVerdicts
{
    public const string Approve = "approve";

    public const string Reject = "reject";

    /// <summary>Accepted, but not as submitted — the changes travel with it.</summary>
    public const string Change = "change";

    public static bool IsKnown(string? verdict) => verdict is Approve or Reject or Change;
}

/// <summary>The kinds release 1 has; all of them belong to the materials module (plan/25 §4).</summary>
public static class ApprovalKinds
{
    public const string RequestApproval = "request_approval";

    public const string InvoiceReview = "invoice_review";

    public const string DeliveryByWords = "delivery_by_words";

    public const string UnrequestedDelivery = "unrequested_delivery";
}

/// <summary>
/// A module asking for somebody's decision (plan/25 §4). The subject is the module's own record — Core never looks
/// inside it, and stores only enough to find it again and to show it to the right people.
/// </summary>
/// <param name="ModuleCode">Whose record it is.</param>
/// <param name="Kind">Which <c>IApprovalHandler</c> renders and applies it.</param>
/// <param name="SubjectType">The module's own name for the thing (<c>invoice</c>, <c>request</c>).</param>
/// <param name="SubjectId">Its id in the module's schema.</param>
/// <param name="RequestedBy">Who submitted it; the person who hears the outcome.</param>
/// <param name="AssignedRole">The role that decides — everybody active who holds it is asked.</param>
/// <param name="ObjectId">The construction object it concerns, when it concerns one.</param>
/// <param name="AssignedUserId">One named person instead of a role, when the module knows who must decide.</param>
/// <param name="DueAt">When it starts being late; the stale job reads this before the global setting.</param>
/// <param name="CorrelationId">The update this came out of; taken from the ambient scope when not given.</param>
public sealed record ApprovalRequest(
    string ModuleCode,
    string Kind,
    string SubjectType,
    long SubjectId,
    long RequestedBy,
    string AssignedRole,
    long? ObjectId = null,
    long? AssignedUserId = null,
    DateTimeOffset? DueAt = null,
    Guid CorrelationId = default);

/// <summary>One item's verdict inside a decision.</summary>
/// <param name="ItemId">The module's own id for the line.</param>
/// <param name="Verdict">One of <see cref="ItemVerdicts"/>.</param>
/// <param name="Comment">Why — required for anything but an approval.</param>
/// <param name="Changes">What it should be instead, in the module's own shape.</param>
public sealed record ItemVerdict(
    long ItemId,
    string Verdict,
    string? Comment = null,
    IReadOnlyDictionary<string, string>? Changes = null);

/// <summary>
/// What somebody decided (plan/25 §4): the whole subject at once, or line by line. A decision with items is not a
/// second mechanism — it is the same one, and <see cref="Status"/> works out what the list adds up to, so a module
/// never has to.
/// </summary>
/// <param name="Verdict">The whole-subject verdict when there are no items.</param>
/// <param name="Comment">Why; required for a rejection, and kept for an approval when somebody wrote one.</param>
/// <param name="Items">Per-line verdicts; when there are any, they decide the status.</param>
public sealed record ApprovalDecision(
    string Verdict,
    string? Comment = null,
    IReadOnlyList<ItemVerdict>? Items = null)
{
    /// <summary>Every item that was not plainly approved — what the module has to act on.</summary>
    public IReadOnlyList<ItemVerdict> Objections =>
        [.. (Items ?? []).Where(static item => item.Verdict != ItemVerdicts.Approve)];

    /// <summary>
    /// What this decision makes the approval. Nothing objected to is an approval; everything objected to is a
    /// rejection; anything in between is <c>corrected</c>, which is the honest word for "we took it, but not as sent".
    /// </summary>
    public string Status()
    {
        if (Items is not { Count: > 0 } items)
        {
            return Verdict == ItemVerdicts.Approve ? ApprovalStatuses.Approved : ApprovalStatuses.Rejected;
        }

        int objected = Objections.Count;
        return objected == 0
            ? ApprovalStatuses.Approved
            : objected == items.Count && items.All(static item => item.Verdict == ItemVerdicts.Reject)
                ? ApprovalStatuses.Rejected
                : ApprovalStatuses.Corrected;
    }

    /// <summary>
    /// Whether this decision may be written at all. Refusing or changing somebody's work without saying why is the
    /// one thing this mechanism must never allow: the person on the other end is owed a reason, not a red cross.
    /// </summary>
    public bool HasItsReasons =>
        (Verdict == ItemVerdicts.Approve || !string.IsNullOrWhiteSpace(Comment))
        && Objections.All(static item => !string.IsNullOrWhiteSpace(item.Comment));
}

/// <summary>One approval as Core knows it; what a handler is given and what a queue screen lists.</summary>
/// <param name="Id">Row id — what a button carries.</param>
/// <param name="ModuleCode">Whose record it is.</param>
/// <param name="Kind">Which handler owns it.</param>
/// <param name="SubjectType">The module's name for the thing.</param>
/// <param name="SubjectId">Its id in the module's schema.</param>
/// <param name="ObjectId">The object it concerns.</param>
/// <param name="RequestedBy">Who submitted it.</param>
/// <param name="AssignedRole">The role that decides.</param>
/// <param name="AssignedUserId">The one person who decides, when it is not a role.</param>
/// <param name="Status">One of <see cref="ApprovalStatuses"/>.</param>
/// <param name="DecidedBy">Who decided, once somebody has.</param>
/// <param name="DecidedAt">When.</param>
/// <param name="Comment">The reason they gave.</param>
/// <param name="DueAt">When it starts being late.</param>
/// <param name="CreatedAt">When it was asked for.</param>
/// <param name="CorrelationId">The trail it belongs to.</param>
public sealed record Approval(
    long Id,
    string ModuleCode,
    string Kind,
    string SubjectType,
    long SubjectId,
    long? ObjectId,
    long RequestedBy,
    string AssignedRole,
    long? AssignedUserId,
    string Status,
    long? DecidedBy,
    DateTimeOffset? DecidedAt,
    string? Comment,
    DateTimeOffset? DueAt,
    DateTimeOffset CreatedAt,
    Guid CorrelationId)
{
    public bool IsOpen => ApprovalStatuses.IsOpen(Status);
}

/// <summary>One line of the trail: who did what to an approval, and when (DB_SCHEMA §1.5).</summary>
/// <param name="Id">Row id.</param>
/// <param name="ApprovalId">Which approval.</param>
/// <param name="At">When.</param>
/// <param name="ActorUserId">Who; <see langword="null"/> for the platform itself.</param>
/// <param name="Action">requested / decided / cancelled / reminded.</param>
/// <param name="Details">Whatever the action is worth keeping, as JSON.</param>
public sealed record ApprovalEvent(
    long Id,
    long ApprovalId,
    DateTimeOffset At,
    long? ActorUserId,
    string Action,
    string? Details);

/// <summary>
/// What a handler is given when a decision is applied (plan/25 §4, A06). It carries the open connection and
/// transaction on purpose: the module's write and Core's status change are one transaction, so a process that dies
/// between them leaves nothing half-done. A module using EF joins it with
/// <c>context.Database.UseTransaction(scope.Transaction)</c> on a context built over <see cref="Connection"/>.
/// </summary>
public sealed class ApprovalContext
{
    public required Approval Approval { get; init; }

    public required ApprovalDecision Decision { get; init; }

    /// <summary>Who decided; already checked against the assignment before this is called.</summary>
    public required long ActorUserId { get; init; }

    /// <summary>The open connection Core's own write is on.</summary>
    public required System.Data.Common.DbConnection Connection { get; init; }

    /// <summary>The transaction both halves live in; committed by Core when this returns.</summary>
    public required System.Data.Common.DbTransaction Transaction { get; init; }
}

/// <summary>The actions a trail records.</summary>
public static class ApprovalActions
{
    public const string Requested = "requested";

    public const string Decided = "decided";

    public const string Cancelled = "cancelled";

    /// <summary>A card that was refreshed on somebody's phone after the decision.</summary>
    public const string Refreshed = "refreshed";
}

/// <summary>What an approval can be refused for.</summary>
public static class ApprovalErrors
{
    public const string NotFound = "approvals.not_found";

    /// <summary>Somebody else got there first — the common case, and not a failure of anything.</summary>
    public const string AlreadyDecided = "approvals.already_decided";

    /// <summary>No module in this binary handles that kind.</summary>
    public const string KindUnknown = "approvals.kind_unknown";

    public const string RoleUnknown = "approvals.role_unknown";

    public const string VerdictUnknown = "approvals.verdict_unknown";

    /// <summary>A rejection or a change without a reason.</summary>
    public const string CommentRequired = "approvals.comment_required";

    /// <summary>The person pressing does not hold the role this was assigned to.</summary>
    public const string NotYours = "approvals.not_yours";

    /// <summary>The module would not take this decision now; the detail is the sentence for the decider (2026-10-02).</summary>
    public const string Refused = "approvals.refused";
}

/// <summary>
/// How a module asks for a decision and how anything else acts on one (plan/25 §4). Core owns the queue, who is
/// asked, who got there first and what is written down; the module owns what the card says and what a verdict
/// actually changes. That split is the whole point: an invoice review and a request approval are this mechanism with
/// different cards.
/// </summary>
public interface IApprovals
{
    /// <summary>Queues a decision and sends the card to everyone who can take it.</summary>
    Task<Result<Approval>> RequestAsync(ApprovalRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records a decision, applies it through the module and tells the requester — or fails with
    /// <see cref="ApprovalErrors.AlreadyDecided"/> when somebody was quicker, which is an answer, not an error.
    /// </summary>
    Task<Result<Approval>> DecideAsync(long approvalId, ApprovalDecision decision, long actorUserId, CancellationToken cancellationToken = default);

    /// <summary>The submitter withdrew the subject; the cards say so and nobody can decide it any more.</summary>
    Task<Result<Approval>> CancelAsync(long approvalId, long? actorUserId, CancellationToken cancellationToken = default);

    Task<Approval?> FindAsync(long approvalId, CancellationToken cancellationToken = default);

    /// <summary>
    /// What is still waiting to be decided on one record of a module — how a module finds the question to withdraw
    /// when its submitter takes the record back (a foreman cancelling a request).
    /// </summary>
    Task<IReadOnlyList<Approval>> OpenForSubjectAsync(string moduleCode, string subjectType, long subjectId, CancellationToken cancellationToken = default);

    /// <summary>What is waiting for a role — what the office screens of part 17 and the Mini App list.</summary>
    Task<IReadOnlyList<Approval>> PendingForRoleAsync(string roleCode, CancellationToken cancellationToken = default);

    /// <summary>Everything that has happened to one approval, oldest first.</summary>
    Task<IReadOnlyList<ApprovalEvent>> TrailAsync(long approvalId, CancellationToken cancellationToken = default);

    /// <summary>
    /// What a role settled on one day and what is still waiting for it — the three numbers the office's daily
    /// digest is made of (plan/17 §4). The day is a Kyiv day, because that is the day the office worked.
    /// </summary>
    Task<ApprovalTally> TallyForRoleAsync(string roleCode, DateOnly day, CancellationToken cancellationToken = default);
}

/// <summary>A day of one role's decisions: how many went through, how many did not, how many are still open.</summary>
public sealed record ApprovalTally(int Approved, int Rejected, int Open);
