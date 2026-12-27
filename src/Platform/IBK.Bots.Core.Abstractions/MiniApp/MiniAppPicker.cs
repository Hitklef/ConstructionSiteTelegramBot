namespace IBK.Bots.Core.Abstractions.MiniApp;

/// <summary>
/// A list to pick quantities from (plan/20 revision 2026-10-22): every position of a sheet with a counter beside it,
/// a search over the list, the person's frequent picks as chips, and a box for what the sheet does not have. Like
/// the form, it writes into the chat and not to the server: the chosen lines go back as
/// <see cref="Telegram.IncomingKind.WebAppData"/> — <c>{"form": Id, "values": {"sheet": "key:qty;key:qty",
/// "off": "one written line per row"}}</c>, a written line being «name qty unit», followed by a tab and the money
/// in kopecks and a tab and the «замість» key where the picker takes them — and the step that opened the page reads
/// every value as a claim.
/// </summary>
/// <param name="Id">Which picker answered; the step checks it first.</param>
/// <param name="Items">The positions, in the order of the sheet.</param>
/// <param name="Texts">Every word the page shows, in the reader's language.</param>
public sealed record MiniAppPicker(string Id, IReadOnlyList<MiniAppPickerItem> Items, MiniAppPickerTexts Texts)
{
    /// <summary>The keys of the items offered as chips above the list — what this person picks most often.</summary>
    public IReadOnlyList<string> Frequent { get; init; } = [];

    /// <summary>Whether the page offers a form for positions the sheet does not have.</summary>
    public bool AllowsOffSheet { get; init; } = true;

    /// <summary>
    /// The units the form for a position off the sheet offers (owner, 2026-10-26: a list to choose from, not a word
    /// to spell), the first one chosen by default; the module names them, the shell only lists them. Empty when the
    /// form is not offered.
    /// </summary>
    public IReadOnlyList<string> Units { get; init; } = [];

    /// <summary>
    /// Written lines already in the list when the page opens — what the person had picked before coming back to
    /// the page from the card's «✏️ Виправити» — each a row of its own under the sheet's.
    /// </summary>
    public IReadOnlyList<MiniAppPickerLine> OffLines { get; init; } = [];

    /// <summary>The most lines one answer may carry — the page refuses to send more, and the step checks again.</summary>
    public int MaximumLines { get; init; } = 50;

    /// <summary>
    /// The form for a position off the list takes the line's money too (plan/16 §11, «Вартість за весь матеріал»),
    /// optional; and every row off the list carries the field.
    /// </summary>
    public bool TakesMoney { get; init; }

    /// <summary>
    /// The form offers «замість позиції» — a choice among <see cref="Items"/> that a position off the list came
    /// instead of (plan/16 §11); optional; every row off the list carries the choice.
    /// </summary>
    public bool TakesInstead { get; init; }
}

/// <summary>One position of the list.</summary>
/// <param name="Key">What comes back for it; short, ASCII — the position's id.</param>
/// <param name="Number">Its number on the sheet.</param>
/// <param name="Name">What it is.</param>
/// <param name="Unit">Its unit, shown beside the counter.</param>
/// <param name="Step">What «+» and «−» add: 1 for things counted in pieces, 0.1 for what is measured.</param>
public sealed record MiniAppPickerItem(string Key, string Number, string Name, string Unit, decimal Step)
{
    /// <summary>How much of it this person has already asked for on this object; zero is not shown.</summary>
    public decimal Ordered { get; init; }

    /// <summary>The estimator said it has run out; it is still offered, and a line for it goes through flagged.</summary>
    public bool Exhausted { get; init; }

    /// <summary>The quantity the counter shows when the page opens — what the person had picked before; zero is nothing.</summary>
    public decimal Quantity { get; init; }

    /// <summary>
    /// How much of it has arrived so far, against <see cref="Ordered"/> (plan/16 §11, «Прийшло D із O · лишилось R»);
    /// null when the row is not about a delivery — then <see cref="Ordered"/> alone is said.
    /// </summary>
    public decimal? Delivered { get; init; }
}

/// <summary>A written line of the list: what the sheet does not have, as the person wrote it.</summary>
/// <param name="Name">What it is.</param>
/// <param name="Quantity">How much.</param>
/// <param name="Unit">Its unit, as written; empty when none was.</param>
public sealed record MiniAppPickerLine(string Name, decimal Quantity, string Unit)
{
    /// <summary>The whole line's money in kopecks, when the person typed it (<see cref="MiniAppPicker.TakesMoney"/>).</summary>
    public long? SumKop { get; init; }

    /// <summary>The key of the item this came instead of, when the person said so (<see cref="MiniAppPicker.TakesInstead"/>).</summary>
    public string? InsteadKey { get; init; }
}

/// <summary>The words of the picker page — the shell holds no texts of its own.</summary>
/// <param name="SearchPlaceholder">In the search box.</param>
/// <param name="AllFields">The search switch: every field.</param>
/// <param name="NumberField">The search switch: by number.</param>
/// <param name="NameField">The search switch: by name.</param>
/// <param name="Found">«Знайдено {0} з {1}» — the count under the search, with two placeholders.</param>
/// <param name="Frequent">The label before the chips.</param>
/// <param name="Ordered">«Замовлено: {0} {1}» — the quantity and the unit, with two placeholders.</param>
/// <param name="Exhausted">The mark on a position that ran out.</param>
/// <param name="SheetGroup">The heading over the sheet's positions.</param>
/// <param name="OffSheetGroup">The heading over the positions the person wrote themselves.</param>
/// <param name="OffSheetLink">The link that opens the form for a position the sheet does not have.</param>
/// <param name="OffSheetPlaceholder">The example in the form's name field.</param>
/// <param name="OffSheetHint">The line under the form.</param>
/// <param name="OffSheetAdd">The button that moves the form's position into the list.</param>
/// <param name="Nothing">When the search finds nothing.</param>
/// <param name="NothingChosen">The bar when no quantity is set.</param>
/// <param name="Chosen">«Вибрано {0} поз.» — the bar, with one placeholder.</param>
/// <param name="Next">The button that sends.</param>
/// <param name="TooMany">«Не більше {0} позицій» — with one placeholder.</param>
/// <param name="BadQuantity">Under a quantity that is not one.</param>
/// <param name="TooLong">When the written lines together are more than the chat can carry (Telegram's 4096 bytes).</param>
/// <param name="OffName">The label of the form's name field.</param>
/// <param name="OffQuantity">The label of the form's quantity field.</param>
/// <param name="OffUnit">The label of the form's unit field.</param>
/// <param name="BadName">Under a name that is empty or has no letter or digit in it.</param>
/// <param name="WholeOnly">«Для «{0}» — ціле число» — under a fraction of a thing counted in pieces, with the unit as the placeholder.</param>
public sealed record MiniAppPickerTexts(
    string SearchPlaceholder,
    string AllFields,
    string NumberField,
    string NameField,
    string Found,
    string Frequent,
    string Ordered,
    string Exhausted,
    string SheetGroup,
    string OffSheetGroup,
    string OffSheetLink,
    string OffSheetPlaceholder,
    string OffSheetHint,
    string OffSheetAdd,
    string Nothing,
    string NothingChosen,
    string Chosen,
    string Next,
    string TooMany,
    string BadQuantity,
    string TooLong,
    string OffName,
    string OffQuantity,
    string OffUnit,
    string BadName,
    string WholeOnly)
{
    /// <summary>«Прийшло {0} із {1}» — under a row with <see cref="MiniAppPickerItem.Delivered"/>, with two placeholders.</summary>
    public string Received { get; init; } = string.Empty;

    /// <summary>«лишилось {0} →» — the tap that fills the counter with what is still owed, with one placeholder.</summary>
    public string Left { get; init; } = string.Empty;

    /// <summary>What a row says when nothing is owed on it any more.</summary>
    public string Complete { get; init; } = string.Empty;

    /// <summary>The label of the money field (<see cref="MiniAppPicker.TakesMoney"/>).</summary>
    public string Money { get; init; } = string.Empty;

    /// <summary>Under money that is not a number at or above zero.</summary>
    public string BadMoney { get; init; } = string.Empty;

    /// <summary>The label of the «замість» choice (<see cref="MiniAppPicker.TakesInstead"/>).</summary>
    public string Instead { get; init; } = string.Empty;

    /// <summary>Its first option: this came instead of nothing.</summary>
    public string InsteadNone { get; init; } = string.Empty;
}

/// <summary>
/// The words of the search the shell draws over every table (2026-10-22). They come from the host's texts, in the
/// reader's language; the shell's own default is Ukrainian, for a page rendered outside the host — the tests.
/// </summary>
/// <param name="Placeholder">In the search box.</param>
/// <param name="AllFields">The switch's first option: every column.</param>
/// <param name="Found">«Знайдено {0} з {1}», with two placeholders.</param>
/// <param name="ThisPage">The note under a paged table: the search looks at this page only.</param>
public sealed record MiniAppSearchTexts(string Placeholder, string AllFields, string Found, string ThisPage)
{
    public static MiniAppSearchTexts Default { get; } = new("Пошук у таблиці", "Усі поля", "Знайдено {0} з {1}", "Пошук — у поточній сторінці таблиці.");
}
