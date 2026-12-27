using System.Text;
using System.Text.RegularExpressions;

namespace IBK.Bots.Materials.Domain;

/// <summary>
/// How two names of the same material are recognised as the same thing (plan/16 §4). A
/// delivery note says «Цем. М-400 ПЦ І-500 міш.25кг» where the estimate says «Цемент М400, мішок 25 кг», and no
/// amount of exact matching will ever join those; what does is normalising away the punctuation and the Latin
/// look-alikes, then comparing trigrams — with one refinement that matters more than the rest: the technical
/// tokens. «Суміш М150» and «Суміш М200» are ninety per cent the same string and two different materials, so a
/// mark that disagrees costs half the score.
/// </summary>
public static partial class NameMatch
{
    /// <summary>Below this a candidate is not worth showing anybody.</summary>
    public const double CandidateFloor = 0.3;

    /// <summary>At or above this, with a clear gap to the next, the match needs nobody's opinion.</summary>
    public const double ObviousScore = 0.9;

    /// <summary>How far ahead of the second candidate the first has to be to count as obvious.</summary>
    public const double ObviousGap = 0.15;

    /// <summary>Latin letters that look like Cyrillic ones; applied only in a mostly Cyrillic name.</summary>
    private static readonly Dictionary<char, char> LookAlikes = new()
    {
        ['a'] = 'а',
        ['c'] = 'с',
        ['e'] = 'е',
        ['i'] = 'і',
        ['o'] = 'о',
        ['p'] = 'р',
        ['x'] = 'х',
        ['y'] = 'у',
        ['k'] = 'к',
        ['m'] = 'м',
        ['t'] = 'т',
        ['b'] = 'в',
        ['h'] = 'н',
    };

    /// <summary>The comparison form of a name: lower case, punctuation as spaces, one space between words.</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        string lowered = text.Trim().ToLowerInvariant();
        bool cyrillic = LooksCyrillic(lowered);
        StringBuilder builder = new(lowered.Length);
        foreach (char ch in lowered)
        {
            builder.Append(ch switch
            {
                'ё' or 'э' => 'е',
                'ы' => 'и',
                'ъ' => 'ь',
                '«' or '»' or '"' or '\'' or '`' or '„' or '“' or '”' => ' ',
                ',' or ';' or ':' or '(' or ')' or '[' or ']' or '/' or '\\' or '|' => ' ',
                '.' => ' ',
                '-' or '–' or '—' => '-',
                ' ' or ' ' or '\t' => ' ',
                _ => cyrillic && LookAlikes.TryGetValue(ch, out char twin) ? twin : ch,
            });
        }

        // «м-500» and «м500» are one mark written two ways, so the hyphen between a letter and a number goes; the
        // one between two numbers («щебінь 5-20») and the one between two letters («пц іі/а-ш») stays, because
        // there it is part of what the thing is.
        return MarkDash().Replace(DashSpaces().Replace(Spaces().Replace(builder.ToString(), " ").Trim(), "-"), string.Empty);
    }

    /// <summary>Marks, diameters and classes — «м150», «ø12», «а500с», «25кг» — the tokens that decide identity.</summary>
    public static HashSet<string> TechnicalTokens(string normalized)
    {
        HashSet<string> tokens = new(StringComparer.Ordinal);
        foreach (Match match in TechnicalToken().Matches(normalized))
        {
            tokens.Add(match.Value
                .Replace(" ", string.Empty, StringComparison.Ordinal)
                .Replace("-", string.Empty, StringComparison.Ordinal));
        }

        return tokens;
    }

    /// <summary>
    /// 0…1. Dice over trigrams carries four fifths of it and the technical tokens the last fifth; a mark that
    /// disagrees — the same letters with a different number — halves the result, because that is not the same
    /// material however alike the two names read.
    /// </summary>
    public static double Similarity(string normalizedA, string normalizedB)
    {
        ArgumentNullException.ThrowIfNull(normalizedA);
        ArgumentNullException.ThrowIfNull(normalizedB);

        if (normalizedA.Length == 0 || normalizedB.Length == 0)
        {
            return 0;
        }

        if (string.Equals(normalizedA, normalizedB, StringComparison.Ordinal))
        {
            return 1;
        }

        double trigrams = Dice(Trigrams(normalizedA), Trigrams(normalizedB));
        HashSet<string> techA = TechnicalTokens(normalizedA);
        HashSet<string> techB = TechnicalTokens(normalizedB);
        if (techA.Count == 0 || techB.Count == 0)
        {
            return trigrams;
        }

        int shared = techA.Count(techB.Contains);
        double technical = (double)shared / Math.Max(techA.Count, techB.Count);
        bool conflict = techA.Any(one => !techB.Contains(one)
            && techB.Any(other => !techA.Contains(other) && string.Equals(Prefix(one), Prefix(other), StringComparison.Ordinal)));
        double score = (0.8 * trigrams) + (0.2 * technical);
        return conflict ? score * 0.5 : score;
    }

    /// <summary>
    /// Units that mean the same amount of the same thing. A delivery note counts cement in bags where the estimate
    /// counts it in pieces; that is not a reason to doubt the match. Units that genuinely disagree — «м» against
    /// «м²» — cost a third of the score, and a note that gives no unit at all costs nothing.
    /// </summary>
    public static double AdjustForUnit(double score, string? documentUnit, string? orderedUnit)
    {
        string a = Normalize(documentUnit);
        string b = Normalize(orderedUnit);
        if (a.Length == 0 || b.Length == 0 || string.Equals(a, b, StringComparison.Ordinal))
        {
            return score;
        }

        bool compatible = (a, b) switch
        {
            ("шт", "мішок") or ("мішок", "шт") or ("шт", "міш") or ("міш", "шт") => true,
            ("т", "кг") or ("кг", "т") => true,
            ("м", "мп") or ("мп", "м") or ("м", "м п") or ("м п", "м") => true,
            ("уп", "пак") or ("пак", "уп") => true,
            _ => false,
        };

        return compatible ? score : score * 0.7;
    }

    private static string Prefix(string token)
    {
        int digits = token.IndexOfAny(['0', '1', '2', '3', '4', '5', '6', '7', '8', '9']);
        return digits <= 0 ? token : token[..digits];
    }

    private static HashSet<string> Trigrams(string text)
    {
        string padded = "  " + text + " ";
        HashSet<string> set = new(StringComparer.Ordinal);
        for (int index = 0; index + 3 <= padded.Length; index++)
        {
            set.Add(padded.Substring(index, 3));
        }

        return set;
    }

    private static double Dice(HashSet<string> a, HashSet<string> b) =>
        a.Count == 0 || b.Count == 0 ? 0 : 2.0 * a.Count(b.Contains) / (a.Count + b.Count);

    /// <summary>Look-alikes are replaced only in a mostly Cyrillic name, so «Knauf» stays «Knauf».</summary>
    private static bool LooksCyrillic(string text)
    {
        int cyrillic = 0;
        int latin = 0;
        foreach (char ch in text)
        {
            if (ch is (>= 'а' and <= 'я') or 'і' or 'ї' or 'є' or 'ґ')
            {
                cyrillic++;
            }
            else if (ch is >= 'a' and <= 'z')
            {
                latin++;
            }
        }

        return cyrillic > latin;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\s*-\s*")]
    private static partial Regex DashSpaces();

    /// <summary>The hyphen of a mark: between a letter and a number, in either order.</summary>
    [GeneratedRegex(@"(?<=[а-яіїєґa-z])-(?=\d)|(?<=\d)-(?=[а-яіїєґa-z])")]
    private static partial Regex MarkDash();

    [GeneratedRegex(@"(?:ø\s?\d+(?:[.,]\d+)?|[а-яіїєa-z]{1,3}\s?-?\s?\d+(?:[.,]\d+)?(?:[а-яіїєa-z]{1,2})?|\d+(?:[.,]\d+)?\s?(?:кг|мм|см|м|л|т|шт|мм²|м²|м³))", RegexOptions.IgnoreCase)]
    private static partial Regex TechnicalToken();
}
