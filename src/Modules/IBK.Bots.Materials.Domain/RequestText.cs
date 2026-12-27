using System.Globalization;

namespace IBK.Bots.Materials.Domain;

/// <summary>What one segment of a foreman's message turned out to be.</summary>
public enum RequestLineKind
{
    /// <summary>A position number and a quantity — «12 50». The resource sheet says what it is.</summary>
    Numbered,

    /// <summary>Anything else — «скотч армований 10 шт». Off the sheet, read as best as words allow.</summary>
    Written,
}

/// <summary>What is wrong with a line, said plainly enough to draw beside it.</summary>
[Flags]
public enum RequestLineProblem
{
    None = 0,

    /// <summary>The same position number twice in one message.</summary>
    Duplicate = 1,

    /// <summary>Zero, negative, or a quantity nobody orders — almost always a slip of the thumb.</summary>
    Quantity = 2,

    /// <summary>
    /// A numbered line written with a unit the sheet does not count that position in — «6 500 кг» for armature the
    /// estimate plans in tonnes. Set once the sheet has been read (<c>RequestDraft</c>), never by the parser.
    /// </summary>
    Unit = 4,
}

/// <summary>
/// One segment of what the foreman wrote, before the resource sheet has been consulted.
/// </summary>
/// <param name="Kind">Numbered pair or free text.</param>
/// <param name="PosNo">The position number of a numbered pair, as written.</param>
/// <param name="Qty">How much; zero for a written line with no number in it.</param>
/// <param name="Text">The segment as written, for a written line.</param>
/// <param name="Problem">What is wrong with it, if anything.</param>
/// <param name="Unit">The unit a numbered line was written with («12 50 шт»), as <see cref="RequestText.Unit"/>
/// reads it; null when none was written, which is the usual case — the sheet says what the unit is.</param>
public readonly record struct RequestLine(
    RequestLineKind Kind,
    string? PosNo,
    decimal Qty,
    string? Text,
    RequestLineProblem Problem,
    string? Unit = null)
{
    public static RequestLine Numbered(string posNo, decimal qty, RequestLineProblem problem, string? unit = null) =>
        new(RequestLineKind.Numbered, posNo, qty, null, problem, unit);

    public static RequestLine Written(string text) =>
        new(RequestLineKind.Written, null, 0, text, RequestLineProblem.None);
}

/// <summary>
/// What a foreman wrote, read without asking anybody (plan/15 §4). «12 50. 15 200. скотч армований 10 шт» is two
/// positions of the resource sheet and one thing that is not on it — and that is the whole trick: the fast path is
/// numbers, because a foreman who knows the sheet types four characters a line, and everything else still gets
/// through as words rather than being refused.
/// <para>
/// One pass over the span, no regular expressions. A segment ends at a line break, a «;», or a full stop followed
/// by a space or the end («1 10. 11 20. 6 1,5. 2 2» — the owner's format of 2026-10-22); a full stop inside a token
/// is a sub-number of the sheet («1.1») or a decimal point («3.5») and ends nothing. A comma is only ever a decimal
/// separator («1,5»): until 2026-10-22 it also ended a segment, and «12 50,15 200» — two positions typed without a
/// space — read as one quantity «50,15» and became a line of words. A segment of exactly two tokens where the first
/// is a position number and the second a positive number is a numbered pair; anything else is text. Nothing here
/// reads the sheet or the database — <c>DraftLine</c> does that.
/// </para>
/// <para>
/// A unit is read the way people write it, not only the way an estimate does: «мішки», «мішків», «шт.», «штук»,
/// «тонни», Russian forms, and a quantity glued to it («10шт», «0,5т»). A numbered pair may carry one («12 50 шт»),
/// and then the sheet checks it; words may start with the quantity («5 мішків цементу»). Until 2026-09-28 only the
/// fourteen forms of the list were units, «цемент 5 мішки» had no quantity, and «12 50 шт» became an off-sheet
/// line called «12».
/// </para>
/// </summary>
public static class RequestText
{
    /// <summary>Above this a quantity is a typo, not an order.</summary>
    public const decimal MaximumQuantity = 1_000_000m;

    /// <summary>A message longer than this is not a request (SECURITY §4 caps the input before this anyway).</summary>
    public const int MaximumLines = 100;

    private const int MaximumPositionLength = 10;

    private const int MaximumQuantityLength = 12;

    /// <summary>What people write for each stored unit: Ukrainian and Russian forms, a few English ones.</summary>
    private static readonly (string Unit, string[] Forms)[] WrittenUnits =
    [
        ("шт", ["шт", "штук", "штука", "штуки", "штуку", "pcs", "pc"]),
        ("м", ["м", "метр", "метра", "метри", "метрів", "метров", "пм", "п.м", "пог.м", "м.п", "мп"]),
        ("м2", ["м2", "кв.м", "м.кв", "мкв"]),
        ("м3", ["м3", "куб", "куба", "куби", "кубів", "кубов", "куб.м", "м.куб"]),
        ("м²", ["м²"]),
        ("м³", ["м³"]),
        ("кг", ["кг", "кілограм", "кілограми", "кілограмів", "килограмм", "килограмма", "килограммов", "kg"]),
        ("т", ["т", "тн", "тонна", "тонни", "тонн", "тонну", "тонны"]),
        ("л", ["л", "літр", "літри", "літрів", "литр", "литра", "литров"]),
        ("рул", ["рул", "рулон", "рулони", "рулонів", "рулона", "рулонов"]),
        ("компл", ["компл", "комплект", "комплекти", "комплектів", "комплекта", "комплектов", "к-т"]),
        ("уп", ["уп", "упак", "упаковка", "упаковки", "упаковок", "упаковку"]),
        ("пак", ["пак", "пакет", "пакети", "пакетів", "пакета", "пакетов"]),
        ("мішок", ["мішок", "мішки", "мішків", "мішка", "міш", "мешок", "мешка", "мешков", "меш", "bag", "bags"]),
        ("лист", ["лист", "листи", "листів", "листа", "листов", "арк", "аркуш", "аркуші", "аркушів"]),
        ("пач", ["пач", "пачка", "пачки", "пачок", "пачку"]),
        ("відро", ["відро", "відра", "відер", "ведро", "ведра", "ведер"]),
        ("ящ", ["ящ", "ящик", "ящики", "ящиків", "ящика", "ящиков"]),
        ("піддон", ["піддон", "піддони", "піддонів", "піддона", "поддон", "поддоны", "поддонов", "палета", "палети", "палет"]),
    ];

    private static readonly Dictionary<string, string> UnitForms = BuildUnitForms(WrittenUnits);

    /// <summary>
    /// The units a foreman may choose for a position off the sheet (owner, 2026-10-26: a list, not a word to spell),
    /// the usual ones first; every one of them is a unit <see cref="Unit"/> knows, spelled as the sheet spells it.
    /// </summary>
    public static IReadOnlyList<string> PickerUnits { get; } =
        ["шт", "кг", "т", "м", "м²", "м³", "л", "мішок", "уп", "пак", "рул", "лист", "пач", "компл", "відро", "ящ", "піддон"];

    /// <summary>Reads the message into segments; an empty message gives an empty list.</summary>
    public static IReadOnlyList<RequestLine> Parse(string? written)
    {
        if (string.IsNullOrWhiteSpace(written))
        {
            return [];
        }

        ReadOnlySpan<char> input = written.AsSpan();
        List<RequestLine> lines = new(4);
        HashSet<string>? seen = null;
        int start = 0;
        for (int index = 0; index <= input.Length && lines.Count < MaximumLines; index++)
        {
            if (index < input.Length && !EndsSegment(input, index))
            {
                continue;
            }

            // A segment with no letter and no digit in it — «,,,», a stray dash — is nothing anybody asked for; since
            // the comma stopped ending a segment (2026-10-22) it would otherwise be a line of words called «,,,».
            ReadOnlySpan<char> segment = input[start..Math.Min(index, input.Length)].Trim();
            if (HasContent(segment))
            {
                lines.Add(Read(segment, ref seen));
            }

            start = index + 1;
        }

        return lines;
    }

    /// <summary>
    /// The tail of a written line: «скотч армований 10 шт» is a name, a quantity and a unit; «скотч армований» is a
    /// name and nothing else, and then the flow asks. The number is looked for from the right, so a name with a
    /// number in it («профіль 60х27 12 шт») keeps the number that belongs to it.
    /// </summary>
    public static (string Name, decimal Qty, string? Unit) ReadWritten(string text)
    {
        string[] tokens = (text ?? string.Empty).Split(
            (char[])[' ', '\t'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        for (int index = tokens.Length - 1; index >= 1; index--)
        {
            // «цемент 10шт»: the quantity and its unit in one token, which can only be the last one.
            if (index == tokens.Length - 1 && TryGlued(tokens[index], out decimal glued, out string? gluedUnit) && glued > 0)
            {
                return (Capitalize(string.Join(' ', tokens[..index])), glued, gluedUnit);
            }

            if (!TryQuantity(tokens[index], out decimal qty) || qty <= 0)
            {
                continue;
            }

            string? unit = index + 1 < tokens.Length && Unit(tokens[index + 1]) is { } known ? known : null;

            // A number followed by something that is not a unit is part of the name — «профіль 60х27» — unless it is
            // the last token, where it can only be the quantity.
            if (index + 1 < tokens.Length && unit is null)
            {
                continue;
            }

            return (Capitalize(string.Join(' ', tokens[..index])), qty, unit);
        }

        // «5 мішків цементу», «10шт скотч»: the quantity first, then its unit, then the name. Only with a unit — a
        // bare number in front («3 шари утеплювача») is as likely to be part of the name.
        if (tokens.Length >= 3 && TryQuantity(tokens[0], out decimal first) && first > 0 && Unit(tokens[1]) is { } firstUnit)
        {
            return (Capitalize(string.Join(' ', tokens[2..])), first, firstUnit);
        }

        if (tokens.Length >= 2 && TryGlued(tokens[0], out decimal leading, out string? leadingUnit) && leading > 0)
        {
            return (Capitalize(string.Join(' ', tokens[1..])), leading, leadingUnit);
        }

        return (Capitalize(string.Join(' ', tokens)), 0, null);
    }

    /// <summary>
    /// The unit a token stands for, as the sheet spells it — «мішків» is «мішок», «шт.» is «шт» — or
    /// <see langword="null"/> when the token is not a unit.
    /// </summary>
    public static string? Unit(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        string lowered = token.Trim().ToLowerInvariant();
        if (lowered.Length > 1 && lowered[^1] == '.')
        {
            lowered = lowered[..^1];
        }

        return UnitForms.GetValueOrDefault(lowered);
    }

    /// <summary>
    /// Whether two units count the same thing: what a foreman wrote against what the sheet says, each read as
    /// <see cref="Unit"/> reads it (and as itself when it is none of them), «м²» and «м2» being one unit.
    /// </summary>
    public static bool SameUnit(string? written, string? sheet)
    {
        static string Canonical(string? unit) =>
            (Unit(unit) ?? (unit ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant())
                .Replace('²', '2')
                .Replace('³', '3');

        return string.Equals(Canonical(written), Canonical(sheet), StringComparison.Ordinal);
    }

    /// <summary>A quantity as a person writes one: digits with at most one decimal comma or point.</summary>
    public static bool TryQuantity(string? token, out decimal qty) =>
        TryQuantity(token.AsSpan(), out qty);

    private static bool HasContent(ReadOnlySpan<char> segment)
    {
        foreach (char ch in segment)
        {
            if (char.IsLetterOrDigit(ch))
            {
                return true;
            }
        }

        return false;
    }

    private static bool EndsSegment(ReadOnlySpan<char> input, int index) =>
        input[index] switch
        {
            ';' or '\n' or '\r' => true,
            '.' => index + 1 == input.Length || char.IsWhiteSpace(input[index + 1]),
            _ => false,
        };

    private static RequestLine Read(ReadOnlySpan<char> segment, ref HashSet<string>? seen)
    {
        int firstEnd = NextSpace(segment);
        ReadOnlySpan<char> first = segment[..firstEnd];
        ReadOnlySpan<char> rest = segment[firstEnd..].TrimStart();
        int secondEnd = NextSpace(rest);
        ReadOnlySpan<char> second = rest[..secondEnd];
        ReadOnlySpan<char> tail = rest[secondEnd..].TrimStart();
        int thirdEnd = NextSpace(tail);
        ReadOnlySpan<char> third = tail[..thirdEnd];

        // «12 50», «12 50 шт», «12 50шт» — a position, its quantity and at most the unit it was counted in.
        decimal qty = 0;
        string? unit = null;
        bool numbered = IsPosition(first)
            && !second.IsEmpty
            && tail[thirdEnd..].TrimStart().IsEmpty
            && (third.IsEmpty
                ? TryQuantity(second, out qty) || TryGlued(new string(second), out qty, out unit)
                : TryQuantity(second, out qty) && (unit = Unit(new string(third))) is not null);

        if (!numbered)
        {
            return RequestLine.Written(new string(segment));
        }

        string posNo = new(first);
        RequestLineProblem problem = qty is <= 0 or > MaximumQuantity ? RequestLineProblem.Quantity : RequestLineProblem.None;
        seen ??= new HashSet<string>(StringComparer.Ordinal);
        if (!seen.Add(posNo))
        {
            problem |= RequestLineProblem.Duplicate;
        }

        return RequestLine.Numbered(posNo, qty, problem, unit);
    }

    /// <summary>«10шт», «0,5т», «3м3»: a quantity with its unit glued on; «60х27» is not one.</summary>
    private static bool TryGlued(string token, out decimal qty, out string? unit)
    {
        qty = 0;
        unit = null;
        int split = 0;
        while (split < token.Length && (char.IsAsciiDigit(token[split]) || token[split] is '.' or ','))
        {
            split++;
        }

        return split > 0
            && split < token.Length
            && TryQuantity(token.AsSpan(0, split), out qty)
            && (unit = Unit(token[split..])) is not null;
    }

    private static Dictionary<string, string> BuildUnitForms((string Unit, string[] Forms)[] units)
    {
        Dictionary<string, string> forms = new(StringComparer.Ordinal);
        foreach ((string unit, string[] written) in units)
        {
            foreach (string form in written)
            {
                forms.Add(form, unit);
            }
        }

        return forms;
    }

    private static int NextSpace(ReadOnlySpan<char> span)
    {
        for (int index = 0; index < span.Length; index++)
        {
            if (char.IsWhiteSpace(span[index]))
            {
                return index;
            }
        }

        return span.Length;
    }

    /// <summary>
    /// A position number: starts with a digit; digits, dashes («47-3») and dots («1.1», the sub-numbers an estimate
    /// keeps — <c>ResourceSheet.NormalizePosition</c> keeps them too); neither at the end, never two in a row. A
    /// quantity typed first («1.5 т цементу») is still read as written, because the token after it is not a quantity.
    /// </summary>
    private static bool IsPosition(ReadOnlySpan<char> token)
    {
        if (token.IsEmpty || token.Length > MaximumPositionLength || !char.IsAsciiDigit(token[0]) || token[^1] is '-' or '.')
        {
            return false;
        }

        char previous = '0';
        foreach (char ch in token)
        {
            if (!char.IsAsciiDigit(ch) && ch is not ('-' or '.'))
            {
                return false;
            }

            if (ch is ('-' or '.') && previous is ('-' or '.'))
            {
                return false;
            }

            previous = ch;
        }

        return true;
    }

    private static bool TryQuantity(ReadOnlySpan<char> token, out decimal qty)
    {
        qty = 0;
        if (token.IsEmpty || token.Length > MaximumQuantityLength || !char.IsAsciiDigit(token[0]))
        {
            return false;
        }

        Span<char> normalized = stackalloc char[token.Length];
        int separators = 0;
        for (int index = 0; index < token.Length; index++)
        {
            char ch = token[index];
            if (ch is '.' or ',')
            {
                separators++;
                normalized[index] = '.';
                continue;
            }

            if (!char.IsAsciiDigit(ch))
            {
                return false;
            }

            normalized[index] = ch;
        }

        return separators <= 1
            && decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out qty);
    }

    private static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];
}
