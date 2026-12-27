using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Admin.Infrastructure.Callbacks;

/// <summary>
/// The presses this module owns (the <c>ad</c> prefix, UI_KIT §3). There is one, about a thing that outlives the
/// screen it was offered on: a conversation that has to be let go of. Everything else in the panel is a
/// bottom-keyboard step, because the panel is a conversation and not a wall of cards.
/// </summary>
public static class AdminCallbacks
{
    public const string Prefix = CallbackPrefixes.Admin;

    /// <summary>Let go of one stuck conversation, from 🧹 Активні чернетки on the status screen.</summary>
    public const string ResetAction = "reset";

    public static string Reset(long userId) => CallbackData.Render(Prefix, ResetAction, userId);
}
