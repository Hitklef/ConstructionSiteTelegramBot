namespace IBK.Bots.Core.Abstractions.Conversation;

/// <summary>
/// One button of the bottom keyboard. It carries both what the person reads and what the step means by it, because
/// Telegram sends back the caption and nothing else: a step that compared captions would break the moment somebody
/// changed a word, and would never recognise a keyboard still on screen in another language.
/// </summary>
/// <param name="Action">What the step means; stable, never shown.</param>
/// <param name="Caption">What the person reads, already in their language.</param>
/// <param name="Key">
/// The resource key the caption came from, when it came from one. The engine resolves it in every language, so a
/// person who switched language — or who still has yesterday's keyboard on screen — is still understood.
/// </param>
public sealed record ScreenOption(string Action, string Caption, string? Key = null)
{
    /// <summary>A button whose caption is data rather than a phrase: an object's name, a date, a person's name.</summary>
    public static ScreenOption Literal(string action, string caption) => new(action, caption);

    /// <summary>
    /// Set when the button opens a page of the Mini App instead of sending its caption back (plan/20, 2026-10-06).
    /// What the page sends back arrives as <see cref="StepInput.WebAppData"/>, never as this option's action. A step
    /// gets such an option through <c>IMiniAppLinks.KeyboardButton</c>, and nothing at all while the app is not published.
    /// </summary>
    public string? WebAppUrl { get; init; }

    public bool OpensWebApp => WebAppUrl is { Length: > 0 };
}

/// <summary>
/// One screen, as a step describes it and before anybody has thought about Telegram (UI_KIT §2). Every screen answers
/// the same three questions in the same order — where am I, what do I do now, what happens next — because a foreman
/// reading a message on a building site has no patience for a fourth. The engine renders it; a step never formats.
/// </summary>
/// <param name="Where">The breadcrumb: module, object, step. Built by <c>Screens.Breadcrumb</c>, not by hand.</param>
/// <param name="What">One or two sentences, imperative and concrete, with the input format when text is expected.</param>
/// <param name="Next">One sentence about what happens after this; <see langword="null"/> when the screen is the end.</param>
public sealed record Screen(string Where, string What, string? Next = null)
{
    /// <summary>The bottom keyboard; <see langword="null"/> leaves the one already on screen.</summary>
    public ScreenKeyboard? Keyboard { get; init; }

    /// <summary>Buttons under the message — decisions on a record, never navigation (UI_KIT §3).</summary>
    public IReadOnlyList<IReadOnlyList<ScreenButton>> Inline { get; init; } = [];

    /// <summary>
    /// Lines between <see cref="What"/> and <see cref="Next"/>: items, totals, a reviewer's comment. Rendered in a
    /// monospace block when <see cref="Monospace"/> is set, which is how amounts and item lists stay aligned.
    /// </summary>
    public IReadOnlyList<string> Details { get; init; } = [];

    public bool Monospace { get; init; }

    /// <summary>A one-line hint above everything else — what the engine says when input does not fit the step.</summary>
    public string? Hint { get; init; }

    /// <summary>Send this as a new message even when the screen of this flow is still on screen.</summary>
    public bool Fresh { get; init; }

    public Screen With(params string[] details) => this with { Details = [.. Details, .. details] };
}

/// <summary>The bottom keyboard of a screen: rows of options, plus whether the engine appends the navigation row.</summary>
/// <param name="Rows">Options, at most two per row on wizard steps (UI_KIT §3).</param>
/// <param name="Navigation">Whether ◀️ Назад · 🏠 Меню is appended; the main menu is the one screen without it.</param>
public sealed record ScreenKeyboard(IReadOnlyList<IReadOnlyList<ScreenOption>> Rows, bool Navigation = true)
{
    /// <summary>Takes the keyboard away — the only way an old one stops being pressable.</summary>
    public static ScreenKeyboard Removed { get; } = new([], Navigation: false) { Remove = true };

    public bool Remove { get; init; }

    /// <summary>Whether the keyboard asks the person to share their contact (onboarding).</summary>
    public bool RequestContact { get; init; }

    /// <summary>Whether the first button opens Telegram's picker of people (the admin panel's person form).</summary>
    public bool RequestUser { get; init; }

    /// <summary>Options laid out two per row, in the order given — the wizard shape of UI_KIT §3.</summary>
    public static ScreenKeyboard Pairs(IEnumerable<ScreenOption> options, bool navigation = true)
    {
        List<IReadOnlyList<ScreenOption>> rows = [];
        List<ScreenOption> row = [];
        foreach (ScreenOption option in options)
        {
            row.Add(option);
            if (row.Count == 2)
            {
                rows.Add([.. row]);
                row.Clear();
            }
        }

        if (row.Count > 0)
        {
            rows.Add([.. row]);
        }

        return new ScreenKeyboard(rows, navigation);
    }

    /// <summary>One option per row — the shape a list of choices takes when the captions are long.</summary>
    public static ScreenKeyboard Column(IEnumerable<ScreenOption> options, bool navigation = true) =>
        new([.. options.Select(static option => (IReadOnlyList<ScreenOption>)[option])], navigation);

    public IEnumerable<ScreenOption> Options => Rows.SelectMany(static row => row);
}

/// <summary>One inline button: what it says and the callback payload behind it.</summary>
/// <param name="Caption">What the person reads.</param>
/// <param name="Data">The rendered <c>CallbackData</c>; at most 64 bytes.</param>
/// <param name="WebAppUrl">
/// Set instead of <paramref name="Data"/> to open a page of the Mini App (part 20). A step builds one through
/// <c>IMiniAppLinks</c> rather than by hand, and gets nothing at all when no base address is configured — which is
/// what keeps the button out of the chat until there is something behind it.
/// </param>
public sealed record ScreenButton(string Caption, string Data, string? WebAppUrl = null)
{
    /// <summary>A button that opens a page of the Mini App rather than sending a callback.</summary>
    public static ScreenButton WebApp(string caption, string url) => new(caption, string.Empty, url);
}
