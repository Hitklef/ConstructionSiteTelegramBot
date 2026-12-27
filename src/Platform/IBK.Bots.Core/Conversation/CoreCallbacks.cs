using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Core.Conversation;

/// <summary>
/// The payloads Core's own buttons carry (UI_KIT §3: the <c>co</c> prefix). There are only four, and three of them
/// exist because a person must be able to answer a message that is no longer the message they are looking at: the
/// confirmation card, the language switch and the "you have something unfinished" question all stay pressable after
/// the conversation has moved on, and the engine decides what a stale press means rather than guessing.
/// </summary>
public static class CoreCallbacks
{
    public const string Prefix = CallbackPrefixes.Core;

    /// <summary>An inline button that belongs to the step on screen; its argument is the step's own action.</summary>
    public const string StepAction = "step";

    /// <summary>The language switch in Help; its argument is uk, en or ru.</summary>
    public const string LanguageAction = "lang";

    /// <summary>Back to the main menu from an inline button.</summary>
    public const string MenuAction = "menu";

    /// <summary>The payload of an inline button of the current step.</summary>
    public static string Step(string action) => CallbackData.Render(Prefix, StepAction, 0, action);

    public static string Language(string language) => CallbackData.Render(Prefix, LanguageAction, 0, language);

    public static string Menu() => CallbackData.Render(Prefix, MenuAction, 0);

}
