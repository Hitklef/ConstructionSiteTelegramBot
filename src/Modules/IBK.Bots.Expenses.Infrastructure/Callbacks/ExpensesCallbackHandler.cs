using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Expenses.Application.Abstractions;
using IBK.Bots.Expenses.Infrastructure.Flows;
using IBK.Bots.Expenses.Infrastructure.Submissions;

namespace IBK.Bots.Expenses.Infrastructure.Callbacks;

/// <summary>
/// Every press under this module's cards (the <c>ex</c> prefix, UI_KIT §3). The handler decides nothing about the
/// submission: it resolves the person, reads the payload as a name for a row, and calls the service, which re-reads
/// the row and checks the person before anything happens (SECURITY §3). A press that opens a conversation — a name
/// to retype, a date, a photo, an answer — is started over whatever the person was doing and returns them there.
/// </summary>
internal sealed class ExpensesCallbackHandler(
    SubmissionService submissions,
    ISubmissionStore store,
    ConversationEngine engine,
    IUserDirectory users,
    ITexts texts) : ICallbackHandler
{
    public string Prefix => ExpensesCallbacks.Prefix;

    public async Task<string?> HandleAsync(CallbackData data, IncomingUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(update);

        UserInfo? person = users.FindByTelegramUserId(update.TelegramUserId);
        string language = Onboarding.LanguageOf(person, update);
        if (person is null || !person.CanWork)
        {
            return texts.Resolve("callback.expired", language);
        }

        int card = update.Callback?.MessageId ?? 0;
        return data.Action switch
        {
            ExpensesCallbacks.WriteAction => await submissions.ConfirmAsync(data.Id, person, card, cancellationToken),
            ExpensesCallbacks.CancelAction => await submissions.CancelAsync(data.Id, person, card, cancellationToken),
            ExpensesCallbacks.UndoAction => await submissions.UndoAsync(data.Id, person, card, cancellationToken),
            ExpensesCallbacks.FixAction or ExpensesCallbacks.CardAction or ExpensesCallbacks.KeyAction or ExpensesCallbacks.CurrencyAction =>
                await submissions.ShowMenuAsync(data.Id, person, card, data.Action, data.Argument, cancellationToken),
            ExpensesCallbacks.AmountAction when ExpensesCallbacks.TryParseItem(data.Argument, out int item, out _) =>
                await submissions.ShowMenuAsync(data.Id, person, card, ExpensesCallbacks.KeyAction, ExpensesCallbacks.Item(item) + "_", cancellationToken),
            ExpensesCallbacks.AmountAction => await submissions.ShowMenuAsync(data.Id, person, card, ExpensesCallbacks.AmountAction, null, cancellationToken),
            ExpensesCallbacks.SetAmountAction when ExpensesCallbacks.TryParseItem(data.Argument, out int item, out string digits) =>
                ExpensesCallbacks.Kopecks(digits) is { } kopecks and > 0
                    ? await submissions.SetAmountAsync(data.Id, item, kopecks, person, card, cancellationToken)
                    : texts.Resolve("expenses.toast.amount_empty", language),
            ExpensesCallbacks.SetCurrencyAction when data.Argument is { Length: 3 } currency =>
                await submissions.SetCurrencyAsync(data.Id, currency, person, card, cancellationToken),
            ExpensesCallbacks.NameAction when ExpensesCallbacks.TryParseItem(data.Argument, out int item, out _) =>
                await OpenAsync(FixNameFlow.FlowCode, data.Id, person, update, card, item, cancellationToken),
            ExpensesCallbacks.NameAction => await NameAsync(data.Id, person, update, card, cancellationToken),
            ExpensesCallbacks.DateAction => await OpenAsync(FixDateFlow.FlowCode, data.Id, person, update, card, null, cancellationToken),
            ExpensesCallbacks.PhotoAction => await OpenAsync(FixPhotoFlow.FlowCode, data.Id, person, update, card, null, cancellationToken),
            ExpensesCallbacks.AnswerAction => await OpenAsync(AnswerFlow.FlowCode, data.Id, person, update, card, null, cancellationToken),
            _ => texts.Resolve("callback.expired", language),
        };
    }

    /// <summary>✏️ Назва with several items asks which one first; with one it goes straight to the flow.</summary>
    private async Task<string?> NameAsync(long submissionId, UserInfo person, IncomingUpdate update, int card, CancellationToken cancellationToken)
    {
        Submission? submission = await store.FindAsync(submissionId, cancellationToken);
        return submission?.Prepared is { Items.Count: 1 }
            ? await OpenAsync(FixNameFlow.FlowCode, submissionId, person, update, card, 0, cancellationToken)
            : await submissions.ShowMenuAsync(submissionId, person, card, ExpensesCallbacks.NameAction, null, cancellationToken);
    }

    /// <summary>Opens a correction conversation over whatever the person was doing; the card is redrawn when it finishes.</summary>
    private async Task<string?> OpenAsync(string flowCode, long submissionId, UserInfo person, IncomingUpdate update, int card, int? item, CancellationToken cancellationToken)
    {
        // Somebody else's submission is a toast and a core.callback_refused line, exactly as on the other buttons.
        Submission? submission = await submissions.OwnAsync(submissionId, person, cancellationToken);
        if (submission is null)
        {
            return texts.Resolve("callback.expired", person.Language);
        }

        StartOutcome outcome = await engine.StartFlowAsync(
            update.Bot,
            update.ChatId,
            person,
            CorrectionFlows.Start(flowCode, submission, card == 0 ? null : card, item),
            replaceDraft: false,
            suspendOpenDraft: true,
            cancellationToken);

        return outcome switch
        {
            StartOutcome.Started => null,
            _ => texts.Resolve("callback.expired", person.Language),
        };
    }
}
