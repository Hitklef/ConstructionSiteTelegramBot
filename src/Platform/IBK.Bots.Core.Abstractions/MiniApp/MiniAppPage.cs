using IBK.Bots.Core.Abstractions.Reports;

namespace IBK.Bots.Core.Abstractions.MiniApp;

/// <summary>
/// One page, as its provider describes it and before anybody has thought about HTML (plan/20 §1). It is
/// <see cref="Conversation.Screen"/>'s bargain again, one surface along: a module says what the page contains and the
/// shell decides how it looks, so a module needs neither Razor nor an opinion about phones, and the whole Mini App
/// changes its appearance in one project.
/// <para>
/// A page is deliberately not a tree of arbitrary elements. It is a title, a sentence, at most one table, at most one
/// form or picker and a list of links — which is every page served, and a shape a person can hold in their head. The form
/// (2026-10-06) is the one thing a page writes, and it writes it into the chat, not to the server: its values go back
/// as <see cref="Telegram.IncomingKind.WebAppData"/> to the conversation that opened the page.
/// </para>
/// </summary>
/// <param name="Title">What the page is, in the reader's language; also the browser title.</param>
public sealed record MiniAppPage(string Title)
{
    /// <summary>One sentence under the title: the period, the object, how many rows — the page's own breadcrumb.</summary>
    public string? Lead { get; init; }

    /// <summary>The table, when the page is one. Columns come from <see cref="ReportColumn"/> — a table is a table.</summary>
    public MiniAppTable? Table { get; init; }

    /// <summary>The form, when the page is one; its submit sends the values into the chat and closes the app.</summary>
    public MiniAppForm? Form { get; init; }

    /// <summary>
    /// The list to pick quantities from, when the page is one (2026-10-22): like the form, it answers into the chat
    /// with <c>sendData</c> and closes. A page has a table, a form or a picker — never two of them.
    /// </summary>
    public MiniAppPicker? Picker { get; init; }

    /// <summary>Links to other pages of the app, or back into the chat.</summary>
    public IReadOnlyList<MiniAppLink> Links { get; init; } = [];

    /// <summary>What to say instead of an empty table; the shell shows it when the table has no rows.</summary>
    public string? Empty { get; init; }

    /// <summary>Lines under everything else: a warning, a total, what was left out.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>
    /// Titled parts under the lead (2026-10-15: a report's sheets on one page — the summary, then its blocks and
    /// journals). A page with sections has no <see cref="Table"/> of its own; each section carries its lines and its
    /// table.
    /// </summary>
    public IReadOnlyList<MiniAppSection> Sections { get; init; } = [];

    /// <summary>
    /// The page as a file, when the page is one (2026-10-15: the report's <c>.xlsx</c>). The shell sends the bytes
    /// instead of markup, and a <see cref="MiniAppLink.Download"/> on another page is how the phone gets there.
    /// </summary>
    public MiniAppFile? File { get; init; }
}

/// <summary>A titled part of a page: a few label–value lines, a table, or both.</summary>
/// <param name="Title">The heading, in the reader's language.</param>
public sealed record MiniAppSection(string Title)
{
    /// <summary>Label and value pairs — a summary, a header's fields.</summary>
    public IReadOnlyList<MiniAppLine> Lines { get; init; } = [];

    public MiniAppTable? Table { get; init; }

    /// <summary>What to say instead of a table with no rows.</summary>
    public string? Empty { get; init; }
}

/// <summary>One line of a section: what it is, and what it says.</summary>
public sealed record MiniAppLine(string Label, string Value);

/// <summary>A file a page is: its name on the phone, its media type, its bytes.</summary>
public sealed record MiniAppFile(string Name, string MediaType, ReadOnlyMemory<byte> Content);

/// <summary>
/// A table on a page. It reuses part 19's column and cell, because those already answer the two questions a table
/// asks — what is this column, and what does this cell say as well as what it is — and a second pair of records for
/// the same two questions would drift from the first one within a part.
/// </summary>
/// <param name="Columns">The headers, in order.</param>
/// <param name="Rows">The rows; every row has one cell per column.</param>
public sealed record MiniAppTable(
    IReadOnlyList<ReportColumn> Columns,
    IReadOnlyList<IReadOnlyList<ReportCell>> Rows)
{
    /// <summary>The line under the table, for the columns worth adding up.</summary>
    public IReadOnlyList<ReportTotal> Totals { get; init; } = [];

    /// <summary>Whether the rows are all of them; the shell says so on the page rather than leaving it to be assumed.</summary>
    public bool Truncated { get; init; }

    /// <summary>
    /// Where each row leads when it is pressed (2026-10-06: the panel's lists open the record's form from the row),
    /// one route under <c>/app/</c> per row, null for a row that leads nowhere; empty when no row does. The shell
    /// draws the row as a link and adds the ✏️ column.
    /// </summary>
    public IReadOnlyList<string?> RowRoutes { get; init; } = [];

    /// <summary>Which page of rows this is, when the result is paged; 1-based, and 0 means the table is not paged.</summary>
    public int Page { get; init; }

    /// <summary>How many pages there are in total; only read when <see cref="Page"/> is set.</summary>
    public int Pages { get; init; }

    public bool IsEmpty => Rows.Count == 0;
}

/// <summary>
/// A form on a page (plan/20 revision 2026-10-06). Its fields are few in kind on purpose — text, a phone, a number, one
/// choice, several ticks, a switch, and a heading between them — because every value comes back into the chat as text the step checks as if typed, and
/// a kind the step cannot check is a kind the page must not offer. Submitting is Telegram's own main button: the
/// values go back as one JSON object, <c>{"form": Id, "values": {key: value}}</c> — a string for text, a phone and a
/// choice, an array of strings for ticks, a boolean for a switch — through <c>sendData</c>, and the app closes.
/// </summary>
/// <param name="Id">What the step reads first: which form answered. Short, ASCII, the step's own.</param>
/// <param name="Fields">In the order shown.</param>
/// <param name="Submit">The caption of the button that sends; the person's language.</param>
public sealed record MiniAppForm(string Id, IReadOnlyList<MiniAppField> Fields, string Submit)
{
    /// <summary>Telegram's limit on what <c>sendData</c> carries; a form that could exceed it is a form with too many fields.</summary>
    public const int MaxBytes = 4096;

    /// <summary>What the page says when a required field is empty; the person's language.</summary>
    public string Required { get; init; } = string.Empty;
}

public enum MiniAppFieldKind
{
    Text = 0,

    /// <summary>A phone number; the keyboard the phone shows is the numeric one, the value is still text.</summary>
    Phone = 1,

    /// <summary>One of <see cref="MiniAppField.Options"/>.</summary>
    Choice = 2,

    /// <summary>Any number of <see cref="MiniAppField.Options"/>.</summary>
    Ticks = 3,

    /// <summary>On or off.</summary>
    Toggle = 4,

    /// <summary>
    /// Not shown at all: a value the page carries back as it was given — which record the form is about, when a row
    /// of a list opened it (2026-10-06). The step treats it as it treats everything else from the page: as a claim.
    /// </summary>
    Hidden = 5,

    /// <summary>
    /// Not a value at all: a heading that starts a group of fields — «1. Цемент М500 — 20 мішок» over the fields of one
    /// line of a document (2026-10-07, the delivery correction form). Its label is shown, its hint under it; nothing
    /// is sent for it.
    /// </summary>
    Section = 6,

    /// <summary>A number — a quantity, a price; the phone shows its numeric keyboard, the value is still text.</summary>
    Number = 7,
}

/// <summary>One field of a form.</summary>
/// <param name="Key">What the value comes back under; short, ASCII, the step's own.</param>
/// <param name="Label">What the person reads, in their language.</param>
/// <param name="Kind">Which of the kinds it is.</param>
public sealed record MiniAppField(string Key, string Label, MiniAppFieldKind Kind)
{
    /// <summary>The value shown first: the text, the phone, the chosen option's value, or "1" for a switch that is on.</summary>
    public string? Value { get; init; }

    /// <summary>The ticked options' values, for <see cref="MiniAppFieldKind.Ticks"/>.</summary>
    public IReadOnlyList<string> Values { get; init; } = [];

    /// <summary>What may be chosen or ticked.</summary>
    public IReadOnlyList<MiniAppOption> Options { get; init; } = [];

    /// <summary>Whether the page refuses to send without it; the step checks again regardless.</summary>
    public bool Required { get; init; }

    /// <summary>A line under the field: the format, an example, what a blank means.</summary>
    public string? Hint { get; init; }
}

/// <summary>One option of a choice or a ticks field.</summary>
/// <param name="Value">What comes back; short, ASCII or a number.</param>
/// <param name="Caption">What the person reads.</param>
public sealed record MiniAppOption(string Value, string Caption);

/// <summary>
/// A link on a page. It is either another page of the app or a return to the chat — never an arbitrary URL, because a
/// page that could link anywhere is a page that could be made to link somewhere else.
/// </summary>
/// <param name="Route">The target route under <c>/app/</c>, query string included; empty closes the app.</param>
/// <param name="Caption">What the person reads.</param>
public sealed record MiniAppLink(string Route, string Caption)
{
    /// <summary>Closes the Mini App and returns to the conversation it was opened from.</summary>
    public static MiniAppLink Close(string caption) => new(string.Empty, caption);

    /// <summary>
    /// Saves a page that is a file onto the phone (2026-10-15): Telegram downloads it under <paramref name="fileName"/>
    /// through its own client, so the shell signs the address with the bot's ticket rather than relying on the page's
    /// header. <paramref name="route"/> is the file page's route, query included.
    /// </summary>
    public static MiniAppLink Download(string route, string caption, string fileName) =>
        new(route, caption) { FileName = fileName };

    /// <summary>Set on a download link: what the file is called on the phone.</summary>
    public string? FileName { get; init; }

    public bool ClosesApp => Route.Length == 0;

    public bool IsDownload => FileName is { Length: > 0 };
}
