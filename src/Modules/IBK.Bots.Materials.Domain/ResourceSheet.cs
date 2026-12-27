using System.Globalization;

namespace IBK.Bots.Materials.Domain;

/// <summary>One position as the estimate spells it, before it has an id.</summary>
/// <param name="PosNo">The number the foreman will type; taken from the file or given in order.</param>
/// <param name="Name">What it is, exactly as written in the estimate — never corrected.</param>
/// <param name="Unit">Its unit; «шт» when the file does not say.</param>
/// <param name="QtyPlan">How much of it the estimate plans for.</param>
/// <param name="PricePlanKop">The planned unit price in kopecks, zero when the file has no price column.</param>
public sealed record SheetPosition(string PosNo, string Name, string Unit, decimal QtyPlan, long PricePlanKop);

/// <summary>Which column held what; -1 means the file has no such column.</summary>
public sealed record SheetColumns(int PosNo, int Name, int Unit, int Qty, int Price)
{
    /// <summary>A sheet is readable when it says what a thing is and how much of it is planned. Nothing else.</summary>
    public bool IsUsable => Name >= 0 && Qty >= 0;
}

/// <summary>What was read out of a file, and what the reader made of it.</summary>
/// <param name="Positions">The positions, in the order of the file.</param>
/// <param name="HeaderRow">Which row the header was found on; -1 when it was not.</param>
/// <param name="Skipped">Non-empty rows that are not positions — sections, «Разом», signatures.</param>
/// <param name="Duplicates">Rows dropped because their position number had already been seen.</param>
/// <param name="Columns">Where the reader found each column.</param>
/// <param name="Failure">Why nothing could be read, one of <see cref="SheetFailures"/>; null when it could.</param>
public sealed record SheetRead(
    IReadOnlyList<SheetPosition> Positions,
    int HeaderRow,
    int Skipped,
    int Duplicates,
    SheetColumns Columns,
    string? Failure);

/// <summary>
/// Why a sheet gave nothing. They are codes, not sentences: the person reads them in their own language, from the
/// module's texts (<c>materials.import.&lt;code&gt;</c>). Until 2026-09-28 they were English sentences, and an
/// office that sent the wrong file read «Не вдалося прочитати файл: no header with…».
/// </summary>
public static class SheetFailures
{
    /// <summary>No row among the first ones says «Найменування» and «К-сть».</summary>
    public const string NoHeader = "no_header";

    /// <summary>There is a header, and under it not one line with a quantity above zero.</summary>
    public const string NoPositions = "no_positions";

    /// <summary>The file is not a workbook at all, or a part of it is broken.</summary>
    public const string NotAWorkbook = "not_xlsx";
}

/// <summary>
/// An AVK estimate exported to Excel, turned into positions (plan/15 §4). The format is deliberately not pinned
/// down: estimates carry a header above the header — the site's name, dates, signatures — so the real header is
/// looked for by its words in the first rows, and the only columns that must exist are the name and the quantity.
/// A position number is taken from a «№» column when there is one and handed out in order when there is not,
/// because a foreman orders by number. Prices come from «Ціна за одиницю»; a «Сума» column is left alone, since it
/// is quantity times price and adds nothing. Section rows, «Разом» and trailing notes are skipped and counted, so
/// the report can say how many.
/// </summary>
public static class ResourceSheet
{
    /// <summary>How far down to look for the header before giving up.</summary>
    public const int HeaderSearchRows = 60;

    /// <summary>A sheet longer than this is not an estimate; it is a wrong file.</summary>
    public const int MaximumPositions = 20_000;

    /// <summary>The longest a position's name may be; estimates sometimes put a paragraph in the cell.</summary>
    public const int MaximumNameLength = 300;

    private static readonly string[] PositionWords = ["№", "поз", "п/п", "п.п"];

    /// <summary>A resource code or cipher column («Шифр ресурсу», «Код») — never the name, never the unit.</summary>
    private static readonly string[] CodeWords = ["шифр", "код"];

    private static readonly string[] NameWords = ["найменування", "назва", "ресурс", "матеріал", "наименование", "опис"];

    private static readonly string[] UnitWords = ["од", "одиниц", "ед", "измер"];

    private static readonly string[] QuantityWords = ["кільк", "к-сть", "ксть", "обсяг", "кол-во", "количество"];

    private static readonly string[] PriceWords = ["ціна", "цена"];

    private static readonly string[] TotalWords = ["разом", "всього", "усього", "підсумок", "итого"];

    /// <summary>Reads the rows of the first worksheet into positions.</summary>
    public static SheetRead Read(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        int headerRow = -1;
        SheetColumns columns = new(-1, -1, -1, -1, -1);
        for (int index = 0; index < Math.Min(rows.Count, HeaderSearchRows); index++)
        {
            SheetColumns candidate = MapColumns(rows[index]);
            if (candidate.IsUsable)
            {
                headerRow = index;
                columns = candidate;
                break;
            }
        }

        if (headerRow < 0)
        {
            return new SheetRead([], -1, 0, 0, columns, SheetFailures.NoHeader);
        }

        List<SheetPosition> positions = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        int skipped = 0;
        int duplicates = 0;
        int numbered = 0;
        for (int index = headerRow + 1; index < rows.Count && positions.Count < MaximumPositions; index++)
        {
            IReadOnlyList<string> row = rows[index];
            string name = Cell(row, columns.Name);
            decimal? qty = Number(Cell(row, columns.Qty));
            if (name.Length == 0 || qty is not > 0 || IsTotal(name))
            {
                if (row.Any(static cell => cell.Trim().Length > 0))
                {
                    skipped++;
                }

                continue;
            }

            numbered++;
            string posNo = columns.PosNo >= 0 ? NormalizePosition(Cell(row, columns.PosNo)) : string.Empty;
            if (posNo.Length == 0)
            {
                posNo = numbered.ToString(CultureInfo.InvariantCulture);
            }

            if (!seen.Add(posNo))
            {
                duplicates++;
                continue;
            }

            string unit = Cell(row, columns.Unit);
            long price = columns.Price >= 0 ? Kopecks(Cell(row, columns.Price)) : 0;
            positions.Add(new SheetPosition(
                posNo,
                name.Length > MaximumNameLength ? name[..MaximumNameLength] : name,
                unit.Length > 0 ? unit : "шт",
                qty.Value,
                price));
        }

        return new SheetRead(
            positions,
            headerRow,
            skipped,
            duplicates,
            columns,
            positions.Count == 0 ? SheetFailures.NoPositions : null);
    }

    /// <summary>A header row read as column indexes; only the name and the quantity are required.</summary>
    public static SheetColumns MapColumns(IReadOnlyList<string> row)
    {
        ArgumentNullException.ThrowIfNull(row);

        int pos = -1;
        int name = -1;
        int unit = -1;
        int qty = -1;
        int price = -1;
        for (int column = 0; column < row.Count; column++)
        {
            string text = Normalize(row[column]);
            if (text.Length == 0 || Has(text, CodeWords))
            {
                // An AVK «Відомість ресурсів» puts «Шифр ресурсу» or «Код» before the name: with the words matched
                // anywhere in the cell it took the name column («ресурс») or the unit column («од» inside «код»);
                // since 2026-10-02 a word counts only at the start of a word, and a code column is nobody's.
                continue;
            }

            if (name < 0 && Has(text, NameWords))
            {
                name = column;
            }
            else if (qty < 0 && Has(text, QuantityWords))
            {
                qty = column;
            }
            else if (price < 0 && Has(text, PriceWords))
            {
                price = column;
            }
            else if (unit < 0 && Has(text, UnitWords))
            {
                unit = column;
            }
            else if (pos < 0 && Has(text, PositionWords))
            {
                pos = column;
            }
        }

        return new SheetColumns(pos, name, unit, qty, price);
    }

    /// <summary>«1.0» → «1», « 12 » → «12», «1.1» stays «1.1»: a number is a label, not arithmetic.</summary>
    public static string NormalizePosition(string? raw)
    {
        string text = (raw ?? string.Empty).Trim();
        return text.EndsWith(".0", StringComparison.Ordinal) ? text[..^2] : text;
    }

    /// <summary>A number as a spreadsheet writes one: «215,50», «1 200», «1200.5», non-breaking spaces and all.</summary>
    public static decimal? Number(string? cell)
    {
        if (string.IsNullOrWhiteSpace(cell))
        {
            return null;
        }

        Span<char> digits = stackalloc char[cell.Length];
        int length = 0;
        foreach (char ch in cell)
        {
            if (char.IsWhiteSpace(ch) || ch == ' ' || ch == '\'')
            {
                continue;
            }

            digits[length++] = ch == ',' ? '.' : ch;
        }

        return decimal.TryParse(
            digits[..length],
            NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture,
            out decimal value)
            ? value
            : null;
    }

    /// <summary>The same number as kopecks, rounded the way money is.</summary>
    public static long Kopecks(string? cell) =>
        Number(cell) is { } value ? (long)Math.Round(value * 100m, MidpointRounding.AwayFromZero) : 0;

    private static bool IsTotal(string name)
    {
        string text = Normalize(name);
        return Array.Exists(TotalWords, word => text.StartsWith(word, StringComparison.Ordinal));
    }

    /// <summary>A header cell from Excel: non-breaking spaces, line breaks inside the cell, trailing punctuation.</summary>
    private static string Normalize(string cell) => cell
        .Replace(' ', ' ')
        .Replace('\n', ' ')
        .Replace('\r', ' ')
        .Trim()
        .ToLowerInvariant()
        .Trim(' ', '.', ',', ':', ';');

    /// <summary>Whether one of the words starts a word of the cell: «од. вим.» has «од», «код» does not.</summary>
    private static bool Has(string text, string[] words) =>
        Array.Exists(words, word => StartsAWord(text, word));

    private static bool StartsAWord(string text, string word)
    {
        int at = text.IndexOf(word, StringComparison.Ordinal);
        while (at >= 0)
        {
            if (at == 0 || !char.IsLetter(text[at - 1]))
            {
                return true;
            }

            at = text.IndexOf(word, at + 1, StringComparison.Ordinal);
        }

        return false;
    }

    private static string Cell(IReadOnlyList<string> row, int column) =>
        column >= 0 && column < row.Count ? row[column].Trim() : string.Empty;
}
