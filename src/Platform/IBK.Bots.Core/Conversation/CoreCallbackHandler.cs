using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Core.Conversation;

/// <summary>
/// The buttons Core draws under its own messages (UI_KIT §3, prefix <c>co</c>). They exist because an inline button
/// outlives the screen it was drawn on: a person can press the confirmation card long after the conversation moved
/// on, and a press must then mean something sensible rather than nothing at all.
/// Everything that belongs to the step on screen is handed straight back to the engine, so a card's ✅ and a
/// keyboard's ✅ take exactly the same path and cannot drift apart.
/// </summary>
public sealed class CoreCallbackHandler(
    ConversationEngine engine,
    IUserAdministration people,
    IUserDirectory users,
    ITexts texts) : ICallbackHandler
{
    public string Prefix => CoreCallbacks.Prefix;

    public async Task<string?> HandleAsync(CallbackData data, IncomingUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(update);

        UserInfo? person = users.FindByTelegramUserId(update.TelegramUserId);
        string language = Onboarding.LanguageOf(person, update);

        switch (data.Action)
        {
            case CoreCallbacks.LanguageAction when person is not null && Languages.IsSupported(data.Argument):
                await people.UpdateAsync(person.Id, new UserEdit(Language: data.Argument), person.Id, cancellationToken);
                await engine.ShowMenuAsync(update.Bot, update.ChatId, person.Id, data.Argument!, legend: true, cancellationToken);
                return texts.Resolve("lang.changed", data.Argument!);

            case CoreCallbacks.MenuAction when person is not null:
                await engine.ShowMenuAsync(update.Bot, update.ChatId, person.Id, language, legend: false, cancellationToken);
                return null;

            case CoreCallbacks.StepAction when data.Argument is { Length: > 0 } && engine.IsOnScreen(update):
                // The step on screen owns this press; the engine walks the same path as for a keyboard tap.
                await engine.HandleAsync(update, cancellationToken);
                return null;

            default:
                // A button from a screen that no longer exists — an older copy of a form still in the chat, say — or
                // from a version that no longer runs (UI_KIT §3).
                return texts.Resolve("callback.expired", language);
        }
    }
}
