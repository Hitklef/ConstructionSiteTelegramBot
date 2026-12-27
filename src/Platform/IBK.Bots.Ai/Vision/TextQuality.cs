using System.Globalization;
using System.Text.RegularExpressions;

namespace IBK.Bots.Ai.Vision;

/// <summary>What the profile's usability rule saw in one page's text.</summary>
/// <param name="IsUsable">Good enough for the model to work from text alone.</param>
/// <param name="TextLength">Non-whitespace characters.</param>
/// <param name="DigitCount">Decimal digits.</param>
/// <param name="MeanConfidence">Tesseract's mean word confidence, when known.</param>
/// <param name="PriceLikeLines">Lines with a price-like token.</param>
/// <param name="TableRows">Lines with at least two numbers — a table row that survived.</param>
/// <param name="Total">The grand total found in the text, if any.</param>
internal readonly record struct TextQuality(
    bool IsUsable,
    int TextLength,
    int DigitCount,
    double? MeanConfidence,
    int PriceLikeLines,
    int TableRows,
    decimal? Total);

/// <summary>
/// Decides whether OCR text is good enough for the model to work from without the image (plan/11 §4). Length and
/// digit counts are the legacy safety net; the real signals are Tesseract's mean word confidence, the number of
/// price-like lines (receipts) or of rows carrying two numbers (invoices), and whether the total line was read at all.
/// </summary>
internal static partial class TextQualityEvaluator
{
    public static TextQuality Evaluate(string? text, DocumentProfile profile, double? meanConfidence)
    {
        string normalized = string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim();
        int textLength = normalized.Count(static character => !char.IsWhiteSpace(character));
        int digitCount = normalized.Count(static character => char.GetUnicodeCategory(character) == UnicodeCategory.DecimalDigitNumber);
        int priceLikeLines = OcrTotalParser.CountPriceLikeLines(normalized);
        int tableRows = CountTableRows(normalized);
        decimal? total = OcrTotalParser.TryParseTotal(normalized);

        bool isUsable =
            textLength >= profile.MinimumTextLength
            && digitCount >= profile.MinimumDigitCount
            && priceLikeLines >= profile.MinimumPriceLikeLines
            && tableRows >= profile.MinimumTableRows
            && (meanConfidence is null || meanConfidence >= profile.MinimumMeanConfidence)
            && (!profile.RequireTotalLine || total is not null);

        return new TextQuality(isUsable, textLength, digitCount, meanConfidence, priceLikeLines, tableRows, total);
    }

    /// <summary>Lines that read like a row of a table: a name and at least two numbers (quantity and a price, say).</summary>
    public static int CountTableRows(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? 0
            : text.Split('\n').Count(line => NumberRegex().Count(line) >= 2 && line.Any(char.IsLetter));

    [GeneratedRegex(@"(?<![\d,.])\d+(?:[,.]\d+)?(?![\d,.])")]
    private static partial Regex NumberRegex();
}
