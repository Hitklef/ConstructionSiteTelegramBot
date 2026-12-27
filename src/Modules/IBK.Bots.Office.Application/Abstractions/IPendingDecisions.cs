using IBK.Bots.Core.Abstractions.Approvals;

namespace IBK.Bots.Office.Application.Abstractions;

/// <summary>
/// One entry of the queue: the approval itself, and the two things the screen needs about it that the row does not
/// carry — what it is about in the person's words, and whether this binary still has a module that can draw it.
/// </summary>
/// <param name="Approval">The row.</param>
/// <param name="Kind">Its kind, promoted for the filter buttons.</param>
/// <param name="IsRenderable">Whether some module in this process answers for that kind (plan/25 §4).</param>
public sealed record QueueEntry(Approval Approval, string Kind, bool IsRenderable);

/// <summary>
/// What is waiting for this role to decide (plan/17 §5). Deliberately thin: the office module owns no table, so
/// this is Core's approval list, ordered the way a queue is read — oldest first, because the thing that has been
/// waiting longest is the thing somebody is waiting on — and narrowed by what the person asked to see.
/// </summary>
public interface IPendingDecisions
{
    /// <summary>
    /// Everything open for <paramref name="roleCode"/>, oldest first. <paramref name="kind"/> narrows it to one
    /// kind of decision; an unknown kind narrows it to nothing, which is the honest answer to a stale button.
    /// </summary>
    Task<IReadOnlyList<QueueEntry>> PendingAsync(string roleCode, string? kind = null, CancellationToken cancellationToken = default);

    /// <summary>How many are waiting — the number the queue screen opens with.</summary>
    Task<int> CountAsync(string roleCode, CancellationToken cancellationToken = default);

    /// <summary>What was decided today, for the digest: approved, rejected, and what is still open.</summary>
    Task<QueueTally> TallyAsync(string roleCode, DateOnly day, CancellationToken cancellationToken = default);
}

/// <summary>The three numbers a day of the office comes down to (plan/17 §4).</summary>
public sealed record QueueTally(int Approved, int Rejected, int Open);
