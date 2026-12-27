using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Core.Reminders;

/// <summary>
/// The buttons a reminder carries (UI_KIT §3, the <c>rm</c> prefix). Everything they need is the delivery row's id:
/// which rule, which person, which object and which day all hang off it, so nothing a person could edit decides
/// anything (SECURITY §4). A press is still authorised against that row before it opens anything.
/// </summary>
public static class ReminderCallbacks
{
    public const string Prefix = CallbackPrefixes.Reminders;

    /// <summary>👷 Подати зараз — open the module's flow with the object already chosen.</summary>
    public const string StartAction = "start";

    /// <summary>The answer "продовжити" to a conversation that was already open.</summary>
    public const string KeepAction = "keep";

    /// <summary>The answer "почати заново": drop what was open and start the reminder's flow.</summary>
    public const string FreshAction = "fresh";

    public static string Start(long deliveryId) => CallbackData.Render(Prefix, StartAction, deliveryId);

    public static string Keep(long deliveryId) => CallbackData.Render(Prefix, KeepAction, deliveryId);

    public static string Fresh(long deliveryId) => CallbackData.Render(Prefix, FreshAction, deliveryId);
}
