using System.Globalization;
using System.Text.RegularExpressions;

namespace IBK.Bots.Ai.Vision;

/// <summary>
/// Finds the grand total printed on a receipt in OCR text: the largest price-like token on lines labelled
/// СУМА / ВСЬОГО / РАЗОМ / ИТОГО / TOTAL / ДО СПЛАТИ / К ОПЛАТЕ, ignoring VAT, discount, cash and change lines.
/// </summary>
internal static partial class OcrTotalParser
{
    public static decimal? TryParseTotal(string? ocrText)
    {
        if (string.IsNullOrWhiteSpace(ocrText))
        {
            return null;
        }

        string[] lines = ocrText.Split('\n').Select(line => line.Trim()).ToArray();
        List<decimal> candidates = [];

        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index];
            if (line.Length == 0 || !TotalKeywordRegex().IsMatch(line) || ExcludedKeywordRegex().IsMatch(line))
            {
                continue;
            }

            decimal? amount = LastAmount(line);

            // "СУМА" printed on its own line with the amount on the next one (only when the label line has no digits).
            if (amount is null &&
                !line.Any(char.IsDigit) &&
                index + 1 < lines.Length &&
                !TotalKeywordRegex().IsMatch(lines[index + 1]) &&
                !ExcludedKeywordRegex().IsMatch(lines[index + 1]))
            {
                amount = LastAmount(lines[index + 1]);
            }

            if (amount is { } value && value > 0)
            {
                candidates.Add(value);
            }
        }

        return candidates.Count == 0 ? null : candidates.Max();
    }

    /// <summary>Count of lines that contain at least one price-like token (<c>12,50</c>, <c>1 850.00</c>).</summary>
    public static int CountPriceLikeLines(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        return text.Split('\n').Count(line => PriceLikeRegex().IsMatch(line));
    }

    private static decimal? LastAmount(string line)
    {
        MatchCollection matches = PriceLikeRegex().Matches(line);
        if (matches.Count == 0)
        {
            return null;
        }

        string token = string.Concat(matches[^1].Groups[1].Value.Where(character => !char.IsWhiteSpace(character)))
            .Replace(',', '.');

        return decimal.TryParse(token, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal amount)
            ? amount
            : null;
    }

    // Digits (optionally grouped in thousands by a space) followed by a decimal separator and exactly two decimals.
    [GeneratedRegex(@"(?<![\d,.])((?:\d{1,3}(?:[   ]\d{3})+|\d+)[,.]\d{2})(?![\d,.])")]
    private static partial Regex PriceLikeRegex();

    [GeneratedRegex(@"(СУМ[АA]|ВСЬОГО|РАЗОМ|ИТОГО|TOTAL|ДО\s*СПЛАТИ|К\s*ОПЛАТЕ|SUMA)", RegexOptions.IgnoreCase)]
    private static partial Regex TotalKeywordRegex();

    [GeneratedRegex(@"(ПДВ|НДС|VAT|ЗНИЖК|СКИДК|ГОТІВК|НАЛИЧН|РЕШТА|ЗДАЧА|CASH|CHANGE|ПОДАТ|НАЛОГ|ПОЗИЦ)", RegexOptions.IgnoreCase)]
    private static partial Regex ExcludedKeywordRegex();
}
