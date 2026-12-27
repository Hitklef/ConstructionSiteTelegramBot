using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Approvals;
using IBK.Bots.Office.Application.Abstractions;

namespace IBK.Bots.Office.Infrastructure;

/// <summary>
/// The queue, which is Core's approval list read the way a queue is read (plan/17 §5). There is no table behind
/// this and no cache in front of it: the office is a viewer, and the truth about what is waiting is one row of
/// <c>core.approvals</c> per decision. The only judgement here is which entries this binary can actually draw —
/// a kind whose module was switched off is still a row, and saying so is better than an empty screen.
/// </summary>
internal sealed class ReviewQueue(IApprovals approvals, ApprovalHandlerRegistry handlers) : IPendingDecisions
{
    public async Task<IReadOnlyList<QueueEntry>> PendingAsync(
        string roleCode,
        string? kind = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<Approval> pending = await approvals.PendingForRoleAsync(roleCode, cancellationToken);
        return
        [
            .. pending
                .Where(approval => kind is null || string.Equals(approval.Kind, kind, StringComparison.Ordinal))
                .Select(approval => new QueueEntry(approval, approval.Kind, handlers.IsKnown(approval.Kind))),
        ];
    }

    public async Task<int> CountAsync(string roleCode, CancellationToken cancellationToken = default) =>
        (await approvals.PendingForRoleAsync(roleCode, cancellationToken)).Count;

    public async Task<QueueTally> TallyAsync(string roleCode, DateOnly day, CancellationToken cancellationToken = default)
    {
        ApprovalTally tally = await approvals.TallyForRoleAsync(roleCode, day, cancellationToken);
        return new QueueTally(tally.Approved, tally.Rejected, tally.Open);
    }
}
