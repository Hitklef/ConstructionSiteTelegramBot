using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Office.Infrastructure.Callbacks;

/// <summary>
/// The presses this module owns (the <c>of</c> prefix, UI_KIT §3). There is exactly one: «open this entry of the
/// queue as a card». The decisions themselves travel on the approvals prefix (<c>ap</c>) — they are part 25's, and
/// the office deliberately does not own a second way to say ✅, because two ways to approve is two behaviours to
/// keep in step.
/// </summary>
public static class OfficeCallbacks
{
    public const string Prefix = CallbackPrefixes.Office;

    /// <summary>Draw one waiting decision into the chat, with its own module's card and Core's buttons.</summary>
    public const string OpenAction = "open";

    public static string Open(long approvalId) => CallbackData.Render(Prefix, OpenAction, approvalId);
}
