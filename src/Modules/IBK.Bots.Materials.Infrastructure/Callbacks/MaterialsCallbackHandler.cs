using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Materials.Infrastructure.Deliveries;
using IBK.Bots.Materials.Infrastructure.Flows;

namespace IBK.Bots.Materials.Infrastructure.Callbacks;

/// <summary>
/// Every press under this module's cards (the <c>mt</c> prefix): ❌ under a request, ➕ Ще заявка / 📋 Стан заявок under
/// its result, and ↩️ Скасувати проведення under the office's card of a delivery the bot posted on its own (plan/16 §11). The handler decides nothing: it resolves the person and hands the id to the service,
/// which re-reads the row and checks whose it is before anything happens (SECURITY §3). A press on somebody else's
/// record is a toast for them and a line for the monitoring group.
/// </summary>
internal sealed class MaterialsCallbackHandler(
    RequestService requests,
    DeliveryService deliveries,
    IUserDirectory users,
    ConversationEngine engine,
    ITexts texts) : ICallbackHandler
{
    public string Prefix => MaterialsCallbacks.Prefix;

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

        return data.Action switch
        {
            MaterialsCallbacks.CancelAction => await requests.CancelAsync(data.Id, person, cancellationToken),
            MaterialsCallbacks.MoreAction => await OpenAsync(update, person, data.Id, RequestFlow.NewAction, cancellationToken),
            MaterialsCallbacks.StatusesAction => await OpenAsync(update, person, data.Id, RequestFlow.StatusesAction, cancellationToken),
            MaterialsCallbacks.ReverseAction when person.HasRole(RoleCodes.Office) || person.HasRole(RoleCodes.Admin) => await deliveries.ReverseAsync(data.Id, person, cancellationToken),
            _ => texts.Resolve("callback.expired", language),
        };
    }

    /// <summary>
    /// ➕ Ще заявка / 📋 Стан заявок under a request's result: the materials conversation, opened on that object and
    /// straight at the step the button names. The engine checks that the person may open it, as the menu does; an
    /// object they no longer have is simply not preset, and the picker asks.
    /// </summary>
    private async Task<string?> OpenAsync(IncomingUpdate update, UserInfo person, long objectId, string action, CancellationToken cancellationToken)
    {
        StartOutcome outcome = await engine.StartFlowAsync(
            update.Bot,
            update.ChatId,
            person,
            new FlowStart(RequestFlow.FlowCode, objectId, new Dictionary<string, string>(StringComparer.Ordinal) { [RequestFlow.GotoKey] = action }),
            replaceDraft: false,
            suspendOpenDraft: false,
            cancellationToken);

        return outcome switch
        {
            StartOutcome.Started => null,
            StartOutcome.Busy => texts.Resolve("materials.toast.busy", person.Language),
            _ => texts.Resolve("callback.expired", person.Language),
        };
    }
}
