using System.Data.Common;
using IBK.Bots.Materials.Domain;

namespace IBK.Bots.Materials.Application.Abstractions;

/// <summary>What a trail records about one position of a request (DB_SCHEMA §4 <c>request_events</c>).</summary>
public static class RequestEvents
{
    public const string Created = "created";

    public const string Approved = "approved";

    public const string Rejected = "rejected";

    public const string Ordered = "ordered";

    public const string Cancelled = "cancelled";

    /// <summary>Written by part 16 when a delivery is posted against the item.</summary>
    public const string Delivered = "delivered";

    /// <summary>Closed by hand with what was delivered (plan/15 §10, «🔒 Закрити заявку»).</summary>
    public const string Closed = "closed";

    public static bool IsKnown(string? code) =>
        code is Created or Approved or Rejected or Ordered or Cancelled or Delivered or Closed;
}

/// <summary>One line of a request, as it is stored and read back (DB_SCHEMA §4 <c>request_items</c>).</summary>
/// <param name="Id">Its id.</param>
/// <param name="RequestId">Which request it belongs to.</param>
/// <param name="LineNo">Its place in the request, as the foreman wrote it.</param>
/// <param name="ResourceItemId">The sheet position it resolved to, or null when it is off the sheet.</param>
/// <param name="PosNo">The position number, as written; null for an off-sheet line.</param>
/// <param name="Name">What was asked for.</param>
/// <param name="Unit">Its unit.</param>
/// <param name="QtyOrdered">How much.</param>
/// <param name="QtyDelivered">How much has arrived (part 16); zero until then.</param>
/// <param name="OffSheet">🔴 the sheet does not have it at all.</param>
/// <param name="OverPlan">⚠️ more than the sheet leaves.</param>
/// <param name="ApprovedAt">When the office approved it.</param>
/// <param name="RejectedAt">When the office refused it.</param>
/// <param name="RejectComment">Why it was refused — the office must say.</param>
/// <param name="OrderedAt">When it was ordered from a supplier.</param>
/// <param name="ExpectedDate">When it is expected, when whoever ordered it said.</param>
/// <param name="CancelledAt">When the foreman took it back.</param>
/// <param name="Status">Computed, never stored (<see cref="RequestStatuses"/>).</param>
/// <param name="ClosedAt">When it was closed by hand with less than was ordered (plan/15 §10); then it is done.</param>
/// <param name="CloseReason">Why — the foreman reads it.</param>
/// <param name="Exhausted">⛔ the position had been marked as run out when it was asked for (plan/15 §14).</param>
public sealed record RequestItem(
    long Id,
    long RequestId,
    int LineNo,
    long? ResourceItemId,
    string? PosNo,
    string Name,
    string Unit,
    decimal QtyOrdered,
    decimal QtyDelivered,
    bool OffSheet,
    bool OverPlan,
    DateTimeOffset? ApprovedAt,
    DateTimeOffset? RejectedAt,
    string? RejectComment,
    DateTimeOffset? OrderedAt,
    DateOnly? ExpectedDate,
    DateTimeOffset? CancelledAt,
    string Status,
    DateTimeOffset? ClosedAt = null,
    string? CloseReason = null,
    bool Exhausted = false);

/// <summary>A request as the foreman and the office see it (DB_SCHEMA §4 <c>requests</c>).</summary>
/// <param name="Id">Its id.</param>
/// <param name="PublicId">What it is called: <c>SON-00045</c>.</param>
/// <param name="ObjectId">Which site it is for.</param>
/// <param name="CreatedBy">Who sent it.</param>
/// <param name="CreatedAt">When.</param>
/// <param name="RawText">Exactly what was typed, kept so a misreading can always be traced back.</param>
/// <param name="Items">Its lines.</param>
public sealed record Request(
    long Id,
    string PublicId,
    long ObjectId,
    long CreatedBy,
    DateTimeOffset CreatedAt,
    string? RawText,
    IReadOnlyList<RequestItem> Items)
{
    /// <summary>The one status shown for the whole request — the worst of its lines.</summary>
    public string Status => RequestStatuses.Worst(Items.Select(static item => item.Status));

    /// <summary>The lines somebody may still take back.</summary>
    public IEnumerable<RequestItem> Cancellable => Items.Where(static item => RequestStatuses.CanCancel(item.Status));
}

/// <summary>A line about to be written, already resolved against the sheet.</summary>
/// <param name="ResourceItemId">The sheet position, or null when it is off the sheet.</param>
/// <param name="PosNo">Its number, as written.</param>
/// <param name="Name">What it is.</param>
/// <param name="Unit">Its unit.</param>
/// <param name="QtyOrdered">How much.</param>
/// <param name="OffSheet">🔴.</param>
/// <param name="OverPlan">⚠️.</param>
/// <param name="Exhausted">⛔ the position has run out (plan/15 §14).</param>
public sealed record NewRequestItem(
    long? ResourceItemId,
    string? PosNo,
    string Name,
    string Unit,
    decimal QtyOrdered,
    bool OffSheet,
    bool OverPlan,
    bool Exhausted = false);

/// <summary>A request about to be created.</summary>
/// <param name="ObjectId">Which site.</param>
/// <param name="CreatedBy">Who.</param>
/// <param name="RawText">What was typed, as typed.</param>
/// <param name="Items">The lines, in the order they were written.</param>
public sealed record NewRequest(
    long ObjectId,
    long CreatedBy,
    string? RawText,
    IReadOnlyList<NewRequestItem> Items);

/// <summary>One entry of a line's trail.</summary>
public sealed record RequestTrail(
    long Id,
    long RequestItemId,
    DateTimeOffset At,
    long? ActorUserId,
    string Event,
    string? Details);

/// <summary>
/// The requests of an object, stored (plan/15 §5). A request lives for weeks — that is the difference between this
/// module and the two before it — so every change to a line is a fact with a time and an actor, and the status is
/// read off those facts rather than kept beside them.
/// </summary>
public interface IRequestStore
{
    /// <summary>Creates the request, its lines and their <c>created</c> events in one transaction.</summary>
    Task<Request> CreateAsync(NewRequest request, string publicId, DateTimeOffset at, CancellationToken cancellationToken = default);

    Task<Request?> FindAsync(long requestId, CancellationToken cancellationToken = default);

    Task<Request?> FindByPublicIdAsync(string publicId, CancellationToken cancellationToken = default);

    /// <summary>The request one line belongs to — what a per-line action needs to tell its author about.</summary>
    Task<Request?> FindByItemAsync(long requestItemId, CancellationToken cancellationToken = default);

    /// <summary>The requests of one object, newest first; <paramref name="userId"/> narrows them to one person's.</summary>
    Task<IReadOnlyList<Request>> OfObjectAsync(
        long objectId,
        long? userId,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// What one person has asked for on one object, per sheet position (plan/15 §16): the standing total, and how
    /// many lines since <paramref name="since"/> — what the picker shows under a name and offers as a chip. A position
    /// is its number across the sheet's versions, as the balance counts it; struck-off ones are left out.
    /// </summary>
    Task<IReadOnlyList<PositionUse>> PositionUseAsync(long objectId, long userId, DateTimeOffset since, CancellationToken cancellationToken = default);

    /// <summary>What this person sent today, for «що я надсилав сьогодні» (NOTIFICATIONS §2).</summary>
    Task<IReadOnlyList<Request>> OfDayAsync(long userId, DateOnly day, CancellationToken cancellationToken = default);

    /// <summary>
    /// Everything this object still owes: approved or ordered lines with something undelivered, oldest first. It is
    /// what a delivery note is matched against (part 16), so it is read from the view and not recomputed.
    /// </summary>
    Task<IReadOnlyList<OpenRequestItem>> OpenItemsAsync(long objectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The office's decision on a set of lines, applied in one transaction with their events. Lines already decided
    /// are left alone, so a second press changes nothing. When Core has a transaction open — an approval is applied
    /// inside one (plan/25 §4) — it is handed in, and this write lives or dies with Core's own.
    /// </summary>
    Task<int> DecideAsync(
        IReadOnlyList<RequestDecision> decisions,
        long actorUserId,
        DateTimeOffset at,
        DbConnection? connection = null,
        DbTransaction? transaction = null,
        CancellationToken cancellationToken = default);

    /// <summary>Takes a line back; refuses when it is no longer the foreman's to take back.</summary>
    Task<bool> CancelAsync(long requestItemId, long actorUserId, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>Takes back every line of a request that can still be taken back; answers how many.</summary>
    Task<int> CancelRequestAsync(long requestId, long actorUserId, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>The requests of an object that «🔒 Закрити заявку» can close, oldest first, at most <paramref name="limit"/> (plan/15 §10).</summary>
    Task<IReadOnlyList<Request>> ClosableAsync(long objectId, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Closes by hand every approved line of a request not delivered in full, with the reason, each with its event;
    /// answers how many (plan/15 §10).
    /// </summary>
    Task<int> CloseRequestAsync(long requestId, long actorUserId, string reason, DateTimeOffset at, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RequestTrail>> TrailAsync(long requestId, CancellationToken cancellationToken = default);
}

/// <summary>One verdict of the office on one line.</summary>
/// <param name="RequestItemId">Which line.</param>
/// <param name="Approved">Yes or no.</param>
/// <param name="Comment">Why not — required for a refusal.</param>
/// <param name="Ordered">
/// Approved <i>and</i> ordered in the same write — the estimator approves a request by giving it a date (plan/15 §10,
/// 2026-10-07), so the line goes from «new» to «ordered» with no stage between.
/// </param>
/// <param name="Expected">When the ordered line is expected; null for «без дати».</param>
public sealed record RequestDecision(long RequestItemId, bool Approved, string? Comment, bool Ordered = false, DateOnly? Expected = null);

/// <summary>One sheet position as one person has used it (plan/15 §16).</summary>
/// <param name="PosNo">The position's number.</param>
/// <param name="Ordered">What they asked for under it in all their standing requests.</param>
/// <param name="Recent">How many of their lines named it since the date asked.</param>
public sealed record PositionUse(string PosNo, decimal Ordered, int Recent);
