using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Materials.Infrastructure.Callbacks;

/// <summary>
/// The presses under this module's messages (the <c>mt</c> prefix, UI_KIT §3). In this half of the module there is
/// one: taking a request back from the message that announced it. The office's decisions travel on the approvals
/// prefix (<c>ap</c>), which is part 25's, and the rest of what a foreman does here he does with the bottom keyboard.
/// </summary>
public static class MaterialsCallbacks
{
    public const string Prefix = CallbackPrefixes.Materials;

    /// <summary>❌ Скасувати, under the message that announced the request.</summary>
    public const string CancelAction = "cancel";

    public static string Cancel(long requestId) => CallbackData.Render(Prefix, CancelAction, requestId);

    /// <summary>➕ Ще заявка, under the result of a request (plan/15 §11 item 7): a new request on the same object.</summary>
    public const string MoreAction = "more";

    /// <summary>📋 Стан заявок, under the same result.</summary>
    public const string StatusesAction = "list";

    public static string More(long objectId) => CallbackData.Render(Prefix, MoreAction, objectId);

    public static string Statuses(long objectId) => CallbackData.Render(Prefix, StatusesAction, objectId);

    /// <summary>↩️ Скасувати проведення, under the office's card of a delivery the bot posted on its own (plan/16 §11).</summary>
    public const string ReverseAction = "rev";

    public static string Reverse(long deliveryId) => CallbackData.Render(Prefix, ReverseAction, deliveryId);
}
