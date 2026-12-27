using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;

namespace IBK.Bots.Core.Approvals;

/// <summary>
/// The three presses (plan/25 §4, the <c>ap</c> prefix). What makes this handler short is that it decides nothing:
/// it turns a press into a call and turns the answer into one line of toast. Who may decide, who was first and what
/// a verdict does all live where they can be got right once.
/// <para>
/// ✅ decides immediately — approving needs no explanation. ❌ does not: it opens the reason flow, and the decision
/// is written by that flow's last step, so a refusal without a sentence is not a shorter path, it is no path at all.
/// ✏️ hands the person to the module's own correction flow, when the kind has one.
/// </para>
/// <para>
/// Both put aside whatever the person had open and bring them back to it afterwards (part 13's suspended
/// conversation): a card is most often pressed from the office's own queue, which is a conversation too. Until
/// 2026-09-28 ❌ on a card opened from the queue answered «Спершу завершіть те, що почали» — the queue was the
/// thing begun — and the only way to refuse was to leave the queue first.
/// </para>
/// </summary>
public sealed class ApprovalCallbackHandler(
    IApprovals approvals,
    ApprovalHandlerRegistry handlers,
    ConversationEngine engine,
    IUserDirectory users,
    ITexts texts,
    IIncidentService incidents) : ICallbackHandler
{
    public string Prefix => ApprovalCallbacks.Prefix;

    public async Task<string?> HandleAsync(CallbackData data, IncomingUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(update);

        UserInfo? person = users.FindByTelegramUserId(update.TelegramUserId);
        string language = Onboarding.LanguageOf(person, update);

        // The row decides everything; the payload only names it (SECURITY §4).
        if (person is null || await approvals.FindAsync(data.Id, cancellationToken) is not { } approval)
        {
            return texts.Resolve("callback.expired", language);
        }

        if (!approval.IsOpen)
        {
            return Settled(approval, language);
        }

        return data.Action switch
        {
            ApprovalCallbacks.ApproveAction => await ApproveAsync(approval, person, update, language, cancellationToken),
            ApprovalCallbacks.RejectAction => await AskWhyAsync(approval, person, update, language, ItemVerdicts.Reject, cancellationToken),
            ApprovalCallbacks.CorrectAction => await CorrectAsync(approval, person, update, language, cancellationToken),
            _ => texts.Resolve("callback.expired", language),
        };
    }

    /// <summary>
    /// ✅ — the one verdict that needs no words, unless the kind approves through a conversation of its own (a request
    /// is approved by giving it a date, plan/25 §10): then ✅ opens that flow, for the same people ❌ would, and the flow
    /// decides when it ends.
    /// </summary>
    private async Task<string?> ApproveAsync(Approval approval, UserInfo person, IncomingUpdate update, string language, CancellationToken cancellationToken)
    {
        if (handlers.Find(approval.Kind)?.ApproveFlow(approval) is { } flow)
        {
            if (!MayDecide(approval, person))
            {
                return await NotYoursAsync(approval, person, update, language, "not the assignee or a holder of the role (✅)", cancellationToken);
            }

            return await StartAsync(flow, approval, person, update, language, cancellationToken);
        }

        Result<Approval> decided = await approvals.DecideAsync(
            approval.Id,
            new ApprovalDecision(ItemVerdicts.Approve),
            person.Id,
            cancellationToken);

        if (decided.TryGet(out _))
        {
            return texts.Resolve("approval.approved_toast", language);
        }

        if (decided.Error!.Code == ApprovalErrors.NotYours)
        {
            return await NotYoursAsync(approval, person, update, language, decided.Error.Detail, cancellationToken);
        }

        return decided.Error.Code switch
        {
            ApprovalErrors.AlreadyDecided => texts.Resolve("approval.already_decided", language, decided.Error.Detail),
            ApprovalErrors.Refused => decided.Error.Detail,
            _ => texts.Resolve("approval.refused", language),
        };
    }

    /// <summary>
    /// The row exists and this person is not who it was assigned to: a forwarded keyboard or a forged payload — a toast
    /// for them, a line for the monitoring group (SECURITY §3).
    /// </summary>
    private async Task<string?> NotYoursAsync(
        Approval approval,
        UserInfo person,
        IncomingUpdate update,
        string language,
        string detail,
        CancellationToken cancellationToken)
    {
        await incidents.RecordAsync(
            new AppError(CoreEvents.CallbackRefused, ErrorLevel.Notice, $"approval #{approval.Id.ToString(CultureInfo.InvariantCulture)} ({approval.Kind}): {detail}"),
            new IncidentContext(
                ModuleCode: approval.ModuleCode,
                Language: language,
                CorrelationId: update.CorrelationId,
                TelegramUserId: update.TelegramUserId,
                UserId: person.Id,
                ObjectId: approval.ObjectId,
                SubjectType: approval.SubjectType,
                SubjectId: approval.SubjectId),
            cancellationToken);
        return texts.Resolve("approval.not_yours", language);
    }

    /// <summary>
    /// Who may press ❌ and ✏️: the same person who may press ✅ — the named assignee, or an active holder of the role,
    /// read from the directory now. The service checks it again when the reason is written; checking it here keeps a
    /// stranger's press from putting their own conversation aside and asking them why (until 2026-10-02 it did).
    /// </summary>
    private static bool MayDecide(Approval approval, UserInfo person) =>
        person.CanWork
        && (approval.AssignedUserId is { } assignee ? assignee == person.Id : person.HasRole(approval.AssignedRole));

    /// <summary>❌ — the decision waits for the sentence that has to come with it.</summary>
    private async Task<string?> AskWhyAsync(
        Approval approval,
        UserInfo person,
        IncomingUpdate update,
        string language,
        string verdict,
        CancellationToken cancellationToken)
    {
        if (!MayDecide(approval, person))
        {
            return await NotYoursAsync(approval, person, update, language, "not the assignee or a holder of the role (❌)", cancellationToken);
        }

        StartOutcome outcome = await engine.StartFlowAsync(
            update.Bot,
            update.ChatId,
            person,
            new Abstractions.Reminders.FlowStart(
                ApprovalReasonFlow.FlowCode,
                approval.ObjectId,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [ApprovalReasonFlow.ApprovalKey] = approval.Id.ToString(CultureInfo.InvariantCulture),
                    [ApprovalReasonFlow.VerdictKey] = verdict,
                }),
            replaceDraft: false,
            suspendOpenDraft: true,
            cancellationToken: cancellationToken);

        return outcome switch
        {
            StartOutcome.Started => null,
            StartOutcome.Busy => texts.Resolve("approval.finish_first", language),
            _ => texts.Resolve("approval.refused", language),
        };
    }

    /// <summary>✏️ — the module's own conversation about what it should have been.</summary>
    private async Task<string?> CorrectAsync(
        Approval approval,
        UserInfo person,
        IncomingUpdate update,
        string language,
        CancellationToken cancellationToken)
    {
        if (!MayDecide(approval, person))
        {
            return await NotYoursAsync(approval, person, update, language, "not the assignee or a holder of the role (✏️)", cancellationToken);
        }

        if (handlers.Find(approval.Kind)?.CorrectionFlow(approval) is not { } flow)
        {
            return texts.Resolve("approval.no_correction", language);
        }

        return await StartAsync(flow, approval, person, update, language, cancellationToken);
    }

    /// <summary>
    /// A module's conversation about this approval, with the approval's id in it: whatever the person had open is put
    /// aside and comes back when the flow ends, as for ❌.
    /// </summary>
    private async Task<string?> StartAsync(
        IFlow flow,
        Approval approval,
        UserInfo person,
        IncomingUpdate update,
        string language,
        CancellationToken cancellationToken)
    {
        StartOutcome outcome = await engine.StartFlowAsync(
            update.Bot,
            update.ChatId,
            person,
            new Abstractions.Reminders.FlowStart(
                flow.Code,
                approval.ObjectId,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [ApprovalFlowValues.ApprovalId] = approval.Id.ToString(CultureInfo.InvariantCulture),
                }),
            replaceDraft: false,
            suspendOpenDraft: true,
            cancellationToken: cancellationToken);

        return outcome switch
        {
            StartOutcome.Started => null,
            StartOutcome.Busy => texts.Resolve("approval.finish_first", language),
            _ => texts.Resolve("approval.refused", language),
        };
    }

    /// <summary>What a press on a card that has already been answered says: who answered it.</summary>
    private string Settled(Approval approval, string language)
    {
        string who = approval.DecidedBy is { } id && users.FindById(id) is { } decider ? decider.FullName : string.Empty;
        return approval.Status == ApprovalStatuses.Cancelled
            ? texts.Resolve("approval.cancelled_toast", language)
            : texts.Resolve("approval.already_decided", language, who);
    }
}
