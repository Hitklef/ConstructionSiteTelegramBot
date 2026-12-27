using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using IBK.Bots.Core.Abstractions.Reports;

namespace IBK.Bots.Reporting.Tests;

/// <summary>
/// The PDF written by hand (plan/19 §1/§8). The risk this part took on is that a file we produce ourselves might not
/// open, so the assertions are about the file rather than about a picture of it: the header and the trailer a reader
/// looks for, one cross-reference entry per object, a page for every page of rows — and, the part that matters most,
/// that the Ukrainian text comes back out of the document as Ukrainian text.
/// </summary>
public sealed class PdfTableRendererTests
{
    [Fact]
    public void ThePdfHasTheStructureAReaderLooksFor()
    {
        byte[] pdf = new PdfTableRenderer().Render(Tables.Sample(rows: 3));
        string text = Encoding.Latin1.GetString(pdf);

        Assert.StartsWith("%PDF-1.7", text, StringComparison.Ordinal);
        Assert.EndsWith("%%EOF\n", text, StringComparison.Ordinal);
        Assert.Contains("/Type /Catalog", text, StringComparison.Ordinal);
        Assert.Contains("/Subtype /CIDFontType2", text, StringComparison.Ordinal);
        Assert.Contains("/Encoding /Identity-H", text, StringComparison.Ordinal);
        Assert.Contains("/CIDToGIDMap /Identity", text, StringComparison.Ordinal);

        // The cross-reference table lists every object, and its offsets point at the objects they claim to. It is
        // found by the keyword on a line of its own — "startxref" ends with the same five letters.
        int xref = text.LastIndexOf("\nxref\n", StringComparison.Ordinal) + 1;
        Assert.True(xref > 0);
        string[] lines = text[xref..].Split('\n');
        int count = int.Parse(lines[1].Split(' ')[1], CultureInfo.InvariantCulture);

        // Seven fixed objects — the catalogue, the page tree, the two halves of the font, its descriptor, the
        // ToUnicode map and the font file — plus two per page, and the free object the table always starts with.
        Assert.Equal(10, count);
        for (int number = 1; number < count; number++)
        {
            long offset = long.Parse(lines[number + 2][..10], CultureInfo.InvariantCulture);
            Assert.StartsWith(
                number.ToString(CultureInfo.InvariantCulture) + " 0 obj",
                text[(int)offset..],
                StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The point of embedding a font: the text is drawn by glyph, and the <c>ToUnicode</c> map turns those glyphs
    /// back into letters — which is what makes a report searchable and copyable rather than a picture of a table.
    /// </summary>
    [Fact]
    public void TheUkrainianTextComesBackOutOfTheDocument()
    {
        byte[] pdf = new PdfTableRenderer().Render(Tables.Sample(rows: 2));
        string extracted = Extract(pdf);

        Assert.Contains("Люди за об'єктами", extracted, StringComparison.Ordinal);
        Assert.Contains("Соняшник", extracted, StringComparison.Ordinal);
        Assert.Contains("Хто працював", extracted, StringComparison.Ordinal);
        Assert.Contains("Петренко П., Іваненко І.", extracted, StringComparison.Ordinal);
        Assert.Contains("₴", extracted, StringComparison.Ordinal);
        Assert.Contains("01.09.2026–21.09.2026", extracted, StringComparison.Ordinal);
    }

    /// <summary>The sums are under the table, and the word for them is with them.</summary>
    [Fact]
    public void TheTotalsAreDrawnUnderTheTable()
    {
        string extracted = Extract(new PdfTableRenderer().Render(Tables.Sample(rows: 4)));

        Assert.Contains("Разом", extracted, StringComparison.Ordinal);
        Assert.Contains("4944.24 ₴", extracted, StringComparison.Ordinal);
    }

    /// <summary>A report of more than six columns is drawn on its side (plan/19 §4).</summary>
    [Fact]
    public void AWideReportIsDrawnLandscape()
    {
        string upright = Encoding.Latin1.GetString(new PdfTableRenderer().Render(Tables.Sample(rows: 1)));
        string wide = Encoding.Latin1.GetString(new PdfTableRenderer().Render(Tables.Wide()));

        Assert.Contains("/MediaBox [0 0 595.276 841.89]", upright, StringComparison.Ordinal);
        Assert.Contains("/MediaBox [0 0 841.89 595.276]", wide, StringComparison.Ordinal);
    }

    /// <summary>
    /// Long rows spill onto further pages, each with the header repeated and its own number — the two things that
    /// make a printed report readable away from the screen it was asked for on.
    /// </summary>
    [Fact]
    public void LongReportsRunOntoFurtherPagesWithTheHeaderRepeated()
    {
        byte[] pdf = new PdfTableRenderer().Render(Tables.Sample(rows: 200));
        string raw = Encoding.Latin1.GetString(pdf);
        string extracted = Extract(pdf);

        int pages = int.Parse(Regex.Match(raw, @"/Count (\d+)").Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.True(pages >= 4, $"200 rows should not fit on {pages} page(s)");
        Assert.Equal(pages, Regex.Count(extracted, "Хто працював"));
        Assert.Contains("1 / " + pages.ToString(CultureInfo.InvariantCulture), extracted, StringComparison.Ordinal);
        Assert.Contains(pages.ToString(CultureInfo.InvariantCulture) + " / " + pages.ToString(CultureInfo.InvariantCulture), extracted, StringComparison.Ordinal);
    }

    /// <summary>A result that was cut says so on the page, not only in the chat.</summary>
    [Fact]
    public void ACutResultSaysSoOnThePage()
    {
        Assert.Contains("обрізано", Extract(new PdfTableRenderer().Render(Tables.Sample(rows: 2, truncated: true))), StringComparison.Ordinal);
        Assert.DoesNotContain("обрізано", Extract(new PdfTableRenderer().Render(Tables.Sample(rows: 2))), StringComparison.Ordinal);
    }

    /// <summary>A value too long for its column is cut with an ellipsis rather than drawn over its neighbour.</summary>
    [Fact]
    public void AValueTooWideForItsColumnIsCut()
    {
        ReportTable table = Tables.Sample(rows: 1);
        ReportTable long_ = table with
        {
            Rows =
            [
                [
                    table.Rows[0][0],
                    table.Rows[0][1],
                    table.Rows[0][2],
                    table.Rows[0][3],
                    new ReportCell(new string('я', 400), null),
                ],
            ],
        };

        string extracted = Extract(new PdfTableRenderer().Render(long_));
        Assert.Contains("…", extracted, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('я', 400), extracted, StringComparison.Ordinal);
    }

    /// <summary>The same table gives the same bytes: a renderer with a clock inside it is one nobody can test.</summary>
    [Fact]
    public void TheSameTableGivesTheSameBytes() =>
        Assert.Equal(new PdfTableRenderer().Render(Tables.Sample(rows: 20)), new PdfTableRenderer().Render(Tables.Sample(rows: 20)));

    /// <summary>R10: a thousand rows is the most a report may return, and drawing them is not what takes the time.</summary>
    [Fact]
    public void AThousandRowsAreDrawnQuickly()
    {
        ReportTable table = Tables.Sample(rows: 1000);
        PdfTableRenderer renderer = new();
        renderer.Render(Tables.Sample(rows: 1));

        Stopwatch watch = Stopwatch.StartNew();
        byte[] pdf = renderer.Render(table);
        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"1000 rows took {watch.Elapsed}");
        Assert.True(pdf.Length > 400_000, "the embedded font alone is four hundred kilobytes");
    }

    /// <summary>
    /// The text of a document, read back the way a viewer reads it: the <c>ToUnicode</c> map says what each glyph
    /// means, and every hex string in every content stream is turned back into letters through it.
    /// </summary>
    private static string Extract(byte[] pdf)
    {
        string raw = Encoding.Latin1.GetString(pdf);
        Dictionary<int, string> map = [];
        foreach (Match entry in Regex.Matches(raw, "<([0-9A-F]{4})> <([0-9A-F]{4,})>"))
        {
            int glyph = int.Parse(entry.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            string value = entry.Groups[2].Value;
            StringBuilder text = new();
            for (int at = 0; at + 4 <= value.Length; at += 4)
            {
                text.Append((char)int.Parse(value.AsSpan(at, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            }

            map[glyph] = text.ToString();
        }

        Assert.NotEmpty(map);

        StringBuilder extracted = new();
        foreach (Match shown in Regex.Matches(raw, "<([0-9A-F]{4,})> Tj"))
        {
            string value = shown.Groups[1].Value;
            for (int at = 0; at + 4 <= value.Length; at += 4)
            {
                int glyph = int.Parse(value.AsSpan(at, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                extracted.Append(map.TryGetValue(glyph, out string? character) ? character : "?");
            }

            extracted.Append('\n');
        }

        return extracted.ToString();
    }
}
