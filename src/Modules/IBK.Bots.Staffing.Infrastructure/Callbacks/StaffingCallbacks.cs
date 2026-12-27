using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Staffing.Infrastructure.Callbacks;

/// <summary>
/// The presses under this module's messages (the <c>st</c> prefix, UI_KIT §3). There is exactly one: taking a
/// report back. Everything else a foreman does here he does with the bottom keyboard, because a timesheet has no
/// decisions to make — it is either right or it is sent again.
/// </summary>
public static class StaffingCallbacks
{
    public const string Prefix = CallbackPrefixes.Staffing;

    /// <summary>↩️ Скасувати, on the result card and in «📋 Мої записи».</summary>
    public const string UndoAction = "undo";

    public static string Undo(long reportId) => CallbackData.Render(Prefix, UndoAction, reportId);
}
