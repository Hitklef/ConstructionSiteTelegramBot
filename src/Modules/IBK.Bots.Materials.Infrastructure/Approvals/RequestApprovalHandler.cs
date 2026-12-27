using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Infrastructure.Flows;

namespace IBK.Bots.Materials.Infrastructure.Approvals;

/// <summary>
/// The office deciding on a request (plan/15 §4, plan/25 §4). Core owns the card's delivery, who may press, who got
/// there first and the trail; this owns what the card says and what a verdict actually does to the request. The
/// verdict is applied on Core's own connection inside Core's own transaction, so a decision that was announced and
/// not applied cannot happen.
/// </summary>
/// <para>
/// Since 2026-10-07 the estimator approves by giving the request a date (plan/15 §10): ✅ is «📅 Дата доставки» and
/// opens <see cref="RequestDecisionFlow"/>, the settled card says «📅 Погодив», and the foreman is told the dates
/// rather than who pressed what.
/// </para>
internal sealed class RequestApprovalHandler(RequestService requests, RequestDecisionFlow decision, ITexts texts) : IApprovalHandler
{
    public string Kind => ApprovalKinds.RequestApproval;

    public string ModuleCode => ModuleCodes.Materials;

    public string ApproveCaptionKey => "materials.approval.date_btn";

    public IFlow? ApproveFlow(Approval approval) => decision;

    public string? SettledKey(string status) => status switch
    {
        ApprovalStatuses.Approved => "materials.approval.settled.approved",
        ApprovalStatuses.Corrected => "materials.approval.settled.corrected",
        _ => null,
    };

    public async Task<string?> RequesterMessageAsync(Approval approval, UserInfo requester, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(approval);

        // A refusal keeps Core's own words — who refused and why; an approval is the dates, which is the news.
        if (approval.Status is not (ApprovalStatuses.Approved or ApprovalStatuses.Corrected)
            || await requests.FindAsync(approval.SubjectId, cancellationToken) is not { } request
            || !request.Items.Any(static item => item.OrderedAt is not null))
        {
            return null;
        }

        return requests.Cards.DecisionMessage(request, language);
    }

    public async Task<Screen> RenderCardAsync(Approval approval, UserInfo viewer, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(approval);

        Request? request = await requests.FindAsync(approval.SubjectId, cancellationToken);
        if (request is null)
        {
            return new Screen(string.Empty, texts.Resolve("materials.toast.expired", language));
        }

        string objectName = requests.ObjectName(request.ObjectId);
        Screen card = new(
            string.Empty,
            texts.Resolve("materials.approval.what", language, request.PublicId, objectName),
            texts.Resolve("materials.approval.next", language))
        {
            Details = requests.Cards.Approval(request, objectName, requests.AuthorName(request.CreatedBy), language, await requests.PlanTotalAsync(request, cancellationToken)),
        };

        // A decided approval is no longer an offer: the card becomes the record of what was decided.
        return approval.IsOpen
            ? card
            : card with { Hint = texts.Resolve("materials.approval.decided", language, requests.Cards.Status(request.Status, language)) };
    }

    public Task ApplyAsync(ApprovalContext context, CancellationToken cancellationToken) =>
        requests.ApplyAsync(context, cancellationToken);
}
