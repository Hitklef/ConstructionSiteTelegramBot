using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Conversation;

namespace IBK.Bots.Core.Ui;

/// <summary>
/// Buttons under a message that belong to the step on screen (UI_KIT §3, owner's request 2026-09-28): a form's fields,
/// a card's actions, and their ◀️ Назад · 🏠 Меню. They stay in view while the phone's own keyboard covers the bottom
/// one — which is why a screen that waits for typing puts its actions here — and a press is the step's own action,
/// the very value a bottom button of that step would carry (<see cref="CoreCallbacks.Step"/>). A press on an older
/// copy of the screen is refused by the engine rather than applied to whatever is on screen now.
/// </summary>
public static class InlineButtons
{
    /// <summary>A button whose press is <paramref name="action"/> of the step on screen: 1–24 of a-z, 0-9 and _.</summary>
    public static ScreenButton Step(string caption, string action) => new(caption, CoreCallbacks.Step(action));

    /// <summary>◀️ Назад, under the message: the engine's own back, exactly as the bottom button.</summary>
    public static ScreenButton Back(FlowContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Step(context.Text(ScreenRenderer.BackKey), ScreenRenderer.BackAction);
    }

    /// <summary>🏠 Меню, under the message: the draft is dropped and the main menu shown, exactly as the bottom button.</summary>
    public static ScreenButton Menu(FlowContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Step(context.Text(ScreenRenderer.MenuKey), ScreenRenderer.MenuAction);
    }

    /// <summary>The last row of a card: ◀️ Назад · 🏠 Меню.</summary>
    public static IReadOnlyList<ScreenButton> Navigation(FlowContext context) => [Back(context), Menu(context)];

    /// <summary>Buttons two to a row, in the order given — the width a phone shows without cutting a caption.</summary>
    public static IReadOnlyList<IReadOnlyList<ScreenButton>> Pairs(IEnumerable<ScreenButton> buttons)
    {
        ArgumentNullException.ThrowIfNull(buttons);
        return [.. buttons.Chunk(2).Select(static row => (IReadOnlyList<ScreenButton>)row)];
    }
}
