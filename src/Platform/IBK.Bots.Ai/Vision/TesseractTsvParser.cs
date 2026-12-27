using System.Globalization;

namespace IBK.Bots.Ai.Vision;

/// <summary>Text plus recognition confidence rebuilt from one Tesseract <c>tsv</c> run.</summary>
internal sealed record TesseractTsvPage(string Text, double? MeanWordConfidence, int WordCount)
{
    public static readonly TesseractTsvPage Empty = new(string.Empty, null, 0);
}

/// <summary>
/// Parses Tesseract <c>tsv</c> output (<c>level page_num block_num par_num line_num word_num left top width height conf text</c>).
/// Rebuilding the text from word rows gives the same lines as the plain text renderer while also yielding the per-word
/// confidence that the plain renderer hides.
/// </summary>
internal static class TesseractTsvParser
{
    private const int WordLevel = 5;
    private const int ExpectedColumns = 12;

    public static TesseractTsvPage Parse(string? tsv)
    {
        if (string.IsNullOrWhiteSpace(tsv))
        {
            return TesseractTsvPage.Empty;
        }

        List<string> lines = [];
        List<string> currentLine = [];
        (int Block, int Paragraph, int Line)? currentKey = null;
        double confidenceSum = 0;
        int wordCount = 0;

        foreach (string row in tsv.Split('\n'))
        {
            string[] columns = row.TrimEnd('\r').Split('\t');
            if (columns.Length < ExpectedColumns || !int.TryParse(columns[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int level))
            {
                continue;
            }

            if (level != WordLevel)
            {
                continue;
            }

            // Text may itself contain tabs in rare cases; everything after the confidence column is the word.
            string word = string.Join('\t', columns.Skip(ExpectedColumns - 1)).Trim();
            if (word.Length == 0)
            {
                continue;
            }

            (int Block, int Paragraph, int Line) key = (
                ParseInt(columns[2]),
                ParseInt(columns[3]),
                ParseInt(columns[4]));

            if (currentKey is { } previous && previous != key)
            {
                FlushLine(lines, currentLine, previous.Block != key.Block || previous.Paragraph != key.Paragraph);
            }

            currentKey = key;
            currentLine.Add(word);

            if (double.TryParse(columns[10], NumberStyles.Float, CultureInfo.InvariantCulture, out double confidence) && confidence >= 0)
            {
                confidenceSum += confidence;
                wordCount++;
            }
        }

        if (currentLine.Count > 0)
        {
            FlushLine(lines, currentLine, startsNewParagraph: false);
        }

        string text = string.Join(Environment.NewLine, lines).Trim();
        double? meanConfidence = wordCount == 0 ? null : Math.Round(confidenceSum / wordCount, 1);
        return new TesseractTsvPage(text, meanConfidence, wordCount);
    }

    private static void FlushLine(List<string> lines, List<string> currentLine, bool startsNewParagraph)
    {
        lines.Add(string.Join(' ', currentLine));
        currentLine.Clear();
        if (startsNewParagraph)
        {
            lines.Add(string.Empty);
        }
    }

    private static int ParseInt(string value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0;
}
