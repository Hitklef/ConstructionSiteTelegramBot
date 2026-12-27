using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Data.Reminders;

namespace IBK.Bots.Core.Reminders;

/// <summary>
/// What happens when somebody presses 👷 Подати зараз (plan/10 §4, the <c>rm</c> prefix). The button's whole job is
/// to remove the two steps between "I should do that" and doing it: the flow opens on the right object, and nobody
/// has to find it in the menu.
/// <para>
/// The press carries a delivery id and nothing else, and the row behind it is what decides everything — whose
/// reminder it was, which object, which module (SECURITY §4: a payload is never trusted, and the person pressing is
/// checked against the row before anything opens). A press from somebody else's phone opens nothing.
/// </para>
/// <para>
/// A conversation that is already underway is never overwritten. The person is asked instead, because losing a
/// half-finished report to a reminder about a different one is exactly the kind of thing that makes people stop
/// pressing buttons.
/// </para>
/// </summary>
public sealed class ReminderCallbackHandler(
    ReminderStore store,
    ReminderKindRegistry kinds,
    ConversationEngine engine,
    IBotSender sender,
    IUserDirectory users,
    ITexts texts) : ICallbackHandler
{
    public string Prefix => ReminderCallbacks.Prefix;

    public async Task<string?> HandleAsync(CallbackData data, IncomingUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(update);

        UserInfo? person = users.FindByTelegramUserId(update.TelegramUserId);
        string language = Onboarding.LanguageOf(person, update);

        if (data.Action == ReminderCallbacks.KeepAction)
        {
            // "Продовжити": the reminder is left where it is and the conversation carries on where it was.
            return await engine.ResumeAsync(update.Bot, update.ChatId, cancellationToken)
                ? null
                : texts.Resolve("callback.expired", language);
        }

        if (data.Action is not (ReminderCallbacks.StartAction or ReminderCallbacks.FreshAction))
        {
            return texts.Resolve("callback.expired", language);
        }

        if (person is null
            || await store.DeliveryAsync(data.Id, cancellationToken) is not { } delivery
            || delivery.UserId != person.Id
            || kinds.Find(delivery.Kind) is not { } kind)
        {
            return texts.Resolve("callback.expired", language);
        }

        FlowStart start = kind.StartAction(delivery.ObjectId);
        StartOutcome outcome = await engine.StartFlowAsync(
            update.Bot,
            update.ChatId,
            person,
            start,
            replaceDraft: data.Action == ReminderCallbacks.FreshAction,
            cancellationToken: cancellationToken);

        return outcome switch
        {
            StartOutcome.Started => null,
            StartOutcome.Busy => await AskAsync(update, delivery, language, cancellationToken),
            _ => texts.Resolve("reminder.unavailable", language),
        };
    }

    /// <summary>
    /// The unfinished-conversation question (UI_KIT §4): two buttons, and the id of the reminder on both of them, so
    /// that the answer still knows what it was about however long it takes to arrive.
    /// </summary>
    private async Task<string?> AskAsync(IncomingUpdate update, ReminderDeliveryInfo delivery, string language, CancellationToken cancellationToken)
    {
        OutgoingMessage question = new(texts.Resolve("reminder.busy", language))
        {
            InlineKeyboard = new InlineKeyboard(
            [
                [
                    new InlineButton(texts.Resolve("reminder.keep", language), ReminderCallbacks.Keep(delivery.Id)),
                    new InlineButton(texts.Resolve("reminder.fresh", language), ReminderCallbacks.Fresh(delivery.Id)),
                ],
            ]),
        };

        await sender.SendNowAsync(update.Bot, update.ChatId, question, cancellationToken);
        return null;
    }
}
