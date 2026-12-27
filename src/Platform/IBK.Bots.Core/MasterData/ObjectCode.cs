using System.Globalization;
using System.Text;

namespace IBK.Bots.Core.MasterData;

/// <summary>
/// Builds the short code of an object from its name. <c>core.objects.code</c> accepts <c>^[A-Z0-9][A-Z0-9_-]*$</c> up
/// to 16 characters, and sites are named in Ukrainian, so the name is transliterated (the official KMU 2010 table,
/// shortened to what site names actually use) and cut to something a person can read in a request number
/// (<c>SON-00045</c>). Two callers: the foremen import, which names a placeholder with a long root until an admin
/// gives it a real code, and the admin panel, whose new-object form asks for the name only and shows the short code
/// it made (owner's request 2026-09-28).
/// </summary>
public static class ObjectCode
{
    public const int MaxLength = 16;

    /// <summary>The import's root: room for <c>-99</c> when two project names transliterate to the same code.</summary>
    public const int ImportRootLength = 12;

    /// <summary>The panel's root: three letters, the way people already wrote site codes (<c>SON</c>, <c>LYP</c>).</summary>
    public const int ShortRootLength = 3;

    private const string Fallback = "OBJ";

    /// <summary>The letters <see cref="Romanised"/> covers, in the same order (lower case; the name is lowered first).</summary>
    private const string Cyrillic = "абвгґдеєжзиіїйклмнопрстуфхцчшщюяыэё";

    /// <summary>Letters that romanise to nothing: the two signs and both apostrophes people type.</summary>
    private const string Silent = "ьъ'’";

    /// <summary>KMU 2010 romanisation of each letter of <see cref="Cyrillic"/>, in the same order.</summary>
    private static readonly string[] Romanised =
        "A|B|V|H|G|D|E|IE|ZH|Z|Y|I|I|I|K|L|M|N|O|P|R|S|T|U|F|KH|TS|CH|SH|SHCH|IU|IA|Y|E|E".Split('|');

    public static string FromName(string name, int rootLength = ImportRootLength)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentOutOfRangeException.ThrowIfLessThan(rootLength, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rootLength, MaxLength);

        StringBuilder code = new(MaxLength);
        foreach (char character in name.ToLowerInvariant())
        {
            if (code.Length >= rootLength)
            {
                break;
            }

            if (Transliterate(character) is { } latin)
            {
                code.Append(latin);
            }
            else if (char.IsAsciiLetterOrDigit(character))
            {
                code.Append(char.ToUpperInvariant(character));
            }
        }

        string result = code.Length > rootLength ? code.ToString(0, rootLength) : code.ToString();
        return result.Length > 0 && char.IsAsciiLetterOrDigit(result[0]) ? result : Fallback;
    }

    /// <summary>
    /// The letter as the KMU 2010 table romanises it, the empty string for a letter that romanises to nothing, and
    /// <see langword="null"/> when this is not a letter of the table — then the caller decides what to do with it.
    /// </summary>
    public static string? Transliterate(char character)
    {
        int index = Cyrillic.IndexOf(character, StringComparison.Ordinal);
        if (index >= 0)
        {
            return Romanised[index];
        }

        return Silent.Contains(character, StringComparison.Ordinal) ? string.Empty : null;
    }

    /// <summary>The table is two parallel lists; a test keeps them the same length.</summary>
    public static (int Letters, int Romanisations) TableSize => (Cyrillic.Length, Romanised.Length);

    /// <summary><c>SONIASHNYK</c> + 2 → <c>SONIASHNYK-2</c>, still within the 16 characters the column allows.</summary>
    public static string WithSuffix(string root, int suffix)
    {
        ArgumentNullException.ThrowIfNull(root);

        string tail = "-" + suffix.ToString(CultureInfo.InvariantCulture);
        string head = root.Length + tail.Length <= MaxLength ? root : root[..(MaxLength - tail.Length)];
        return head + tail;
    }

    /// <summary>
    /// The first code nobody uses: the name's own root, then <c>-2</c>, <c>-3</c>…; <see langword="null"/> when a
    /// thousand are taken — which only a name typed a thousand times could do.
    /// </summary>
    public static string? Free(string name, Func<string, bool> isTaken, int rootLength = ImportRootLength)
    {
        ArgumentNullException.ThrowIfNull(isTaken);

        string root = FromName(name, rootLength);
        if (!isTaken(root))
        {
            return root;
        }

        for (int suffix = 2; suffix < 1000; suffix++)
        {
            string candidate = WithSuffix(root, suffix);
            if (!isTaken(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
