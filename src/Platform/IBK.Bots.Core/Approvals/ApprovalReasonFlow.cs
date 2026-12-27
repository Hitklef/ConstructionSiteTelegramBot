using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.Approvals;

/// <summary>
/// The question "why?", put to somebody who just pressed ❌ (plan/25 §4, A03). It is a whole conversation rather than
/// an optional field because a reason typed under duress is still a reason, and one that was never asked for is a
/// person on a building site learning only that their work was refused.
/// <para>
/// This is Core's own flow, not a module's: the rule belongs to the mechanism, so that every module that ever asks
/// for a decision gets it for free and none of them can forget it.
/// </para>
/// </summary>
/// <para>
/// It reaches <c>IApprovals</c> through the provider rather than through its constructor, and that is not laziness:
/// <c>ModuleRegistry</c> collects every <c>IFlow</c>, the approval service needs the registry's menu composer, and a
/// flow that asked for the service in its constructor would close that ring while the container is still being
/// built. Resolving it when somebody actually types a reason keeps the graph a graph.
/// </para>
public sealed class ApprovalReasonFlow(IServiceProvider services, IUserDirectory users, ITexts texts) : IFlow
{
    public const string FlowCode = "core.approval_reason";

    /// <summary>Where the approval's id waits while the person types; put there by the callback handler.</summary>
    public const string ApprovalKey = ApprovalFlowValues.ApprovalId;

    /// <summary>Which verdict the reason belongs to — a refusal, or a change to one line.</summary>
    public const string VerdictKey = "approval_verdict";

    /// <summary>What a reason may be at most — <see cref="ApprovalReasonStep.MaximumLength"/>, for the callers and tests outside this assembly.</summary>
    public const int MaximumLength = ApprovalReasonStep.MaximumLength;

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Core;

    /// <summary>It is never in a menu; the platform starts it, and only from a card.</summary>
    public string MenuKey => "approval.reason.title";

    public IReadOnlyList<IStep> Steps { get; } = [new ApprovalReasonStep(services, users, texts)];
}

/// <summary>
/// One text step whose completion is the decision. Nothing is written until something has been typed, which is the
/// whole point: a refusal without a reason never reaches the table.
/// </summary>
internal sealed class ApprovalReasonStep(IServiceProvider services, IUserDirectory users, ITexts texts) : IStep
{
    /// <summary>Short enough to be a tap, long enough to be a sentence: below this it is not a reason.</summary>
    public const int MinimumLength = 3;

    /// <summary>
    /// What a reason may be at most: the shortest column a module keeps it in (<c>materials.request_items.reject_comment</c>,
    /// <c>deliveries.reject_reason</c>: 500) — refused where it is typed rather than failing the decision's write
    /// after the person pressed ❌ (2026-10-02).
    /// </summary>
    public const int MaximumLength = 500;

    public string Code => "reason";

    public StepInput Accepts => StepInput.Text;

    public Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.FromResult(new Screen(
            context.Text("approval.reason.title"),
            context.Text("approval.reason.what"),
            context.Text("approval.reason.next"))
        {
            Keyboard = new ScreenKeyboard([]),
        });
    }

    public async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Text is not { } reason || reason.Length < MinimumLength)
        {
            return StepResult.Stay(context.Text("approval.reason.hint"));
        }

        if (reason.Length > MaximumLength)
        {
            return StepResult.Stay(context.Text("approval.reason.long", MaximumLength.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        // The id arrives as a string, because that is what a flow may be started with (FlowStart.Values); reading
        // it as a number gets nothing, which is how a refusal from a card silently decided nothing until part 17
        // pressed ❌ the way a person does.
        if (!long.TryParse(
                context.Draft.Get<string>(ApprovalReasonFlow.ApprovalKey),
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out long approvalId)
            || approvalId == 0)
        {
            // The draft lost the id — a deployment mid-conversation. Nothing was decided, and saying so is honest.
            return StepResult.Finish(new FlowResult(
                ProcessingStates.Failed,
                context.Text("approval.gone")));
        }

        string verdict = context.Draft.Get<string>(ApprovalReasonFlow.VerdictKey) ?? ItemVerdicts.Reject;
        Result<Approval> decided = await services.GetRequiredService<IApprovals>().DecideAsync(
            approvalId,
            new ApprovalDecision(verdict, reason),
            context.User.Id,
            cancellationToken);

        if (!decided.TryGet(out Approval? approval))
        {
            // Somebody was quicker, or the person lost the role while typing. Both are answers, not failures.
            string detail = decided.Error!.Code switch
            {
                ApprovalErrors.AlreadyDecided => context.Text("approval.already_decided", decided.Error.Detail),
                ApprovalErrors.Refused => decided.Error.Detail,
                _ => context.Text("approval.refused"),
            };
            return StepResult.Finish(new FlowResult(ProcessingStates.Failed, detail));
        }

        string who = users.FindById(approval.RequestedBy)?.FullName ?? string.Empty;
        return StepResult.Finish(new FlowResult(
            ProcessingStates.Done,
            texts.Resolve("approval.rejected_by_you", context.Language, who),
            Details: [reason],
            SubjectType: approval.SubjectType,
            SubjectId: approval.SubjectId));
    }
}
