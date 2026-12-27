using System.Globalization;
using System.Text;
using IBK.Bots.Core.Abstractions.Reports;

namespace IBK.Bots.Reporting;

/// <summary>
/// A report as a PDF, written by hand (plan/19 §1). There is no library behind it and no licence to check: the file
/// is a few hundred lines of a format that has not changed since 2008, and the only part of it that is not obvious —
/// Cyrillic — is solved once, by embedding the font and addressing it by glyph.
/// <para>
/// It is deliberately dull. One font, one size, no transparency, no compression, the oldest constructs the format
/// has: a page tree, a content stream per page, a cross-reference table. That is the risk this part accepted in
/// exchange for the dependency it did not take (plan/19 §8), and dullness is how it is paid for — the file has to
/// open in Telegram's viewer, in Acrobat and in whatever a phone uses, and those three agree about 2008.
/// </para>
/// </summary>
public sealed class PdfTableRenderer : IReportRenderer
{
    /// <summary>A4, in points; a report of more than six columns is drawn on its side instead (plan/19 §4).</summary>
    public const double PageWidth = 595.276;

    public const double PageHeight = 841.890;

    public const double Margin = 36;

    public const double BodySize = 8.5;

    public const double TitleSize = 13;

    public const double RowHeight = 14;

    /// <summary>Above this many columns the page turns on its side.</summary>
    public const int LandscapeColumns = 6;

    /// <summary>Narrower than this a column shows nothing but an ellipsis, so it is never squeezed below it.</summary>
    public const double MinimumColumnWidth = 34;

    private readonly TrueTypeFont _font = TrueTypeFont.Embedded;

    public string Kind => ReportFileKinds.Pdf;

    public Task<byte[]> RenderAsync(ReportTable table, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(table);
        return Task.FromResult(Render(table));
    }

    /// <summary>The whole file, in memory. A report is a thousand rows at most, which is a few hundred kilobytes.</summary>
    public byte[] Render(ReportTable table)
    {
        ArgumentNullException.ThrowIfNull(table);

        bool landscape = table.Columns.Count > LandscapeColumns;
        double width = landscape ? PageHeight : PageWidth;
        double height = landscape ? PageWidth : PageHeight;
        double available = width - (2 * Margin);

        double top = height - Margin;
        double headerBottom = top - 34 - RowHeight;
        double footerTop = Margin + 16;
        int rowsPerPage = Math.Max(1, (int)((headerBottom - footerTop) / RowHeight));

        List<IReadOnlyList<ReportCell>> rows = [.. table.Rows];
        if (table.Totals.Count > 0)
        {
            rows.Add(TotalsRow(table));
        }

        // The sums are measured with everything else: a total is normally the widest number in its column, and a
        // column sized without it is a column whose last line reads «150 000…».
        double[] columns = Widths(table, rows, available);

        int pages = Math.Max(1, (rows.Count + rowsPerPage - 1) / rowsPerPage);
        HashSet<int> used = [];
        List<byte[]> contents = [];
        for (int page = 0; page < pages; page++)
        {
            contents.Add(Page(table, rows, columns, page, pages, rowsPerPage, width, height, used));
        }

        return Assemble(contents, width, height, used);
    }

    /// <summary>The last row: the word "Разом" under the first column and the sums under their own.</summary>
    private static ReportCell[] TotalsRow(ReportTable table)
    {
        ReportCell[] cells = new ReportCell[table.Columns.Count];
        for (int index = 0; index < cells.Length; index++)
        {
            ReportTotal? total = table.Totals.FirstOrDefault(candidate => candidate.Column.Name == table.Columns[index].Name);
            cells[index] = total is null
                ? index == 0 ? new ReportCell("Разом", null) : ReportCell.Empty
                : new ReportCell(total.Total, null);
        }

        return cells;
    }

    /// <summary>
    /// How wide each column is. The natural width is the widest thing in it; when the natural widths do not fit,
    /// every column is scaled by the same factor and then nothing is allowed below the minimum — so a table of
    /// twelve columns loses a little from each rather than everything from one.
    /// </summary>
    private double[] Widths(ReportTable table, IReadOnlyList<IReadOnlyList<ReportCell>> rows, double available)
    {
        double[] natural = new double[table.Columns.Count];
        for (int index = 0; index < table.Columns.Count; index++)
        {
            double widest = _font.Measure(table.Columns[index].Label, BodySize);
            foreach (IReadOnlyList<ReportCell> row in rows)
            {
                if (index < row.Count)
                {
                    widest = Math.Max(widest, _font.Measure(row[index].Text, BodySize));
                }
            }

            natural[index] = Math.Max(MinimumColumnWidth, widest + 8);
        }

        double total = natural.Sum();
        if (total <= available)
        {
            return natural;
        }

        double factor = available / total;
        double[] scaled = [.. natural.Select(value => Math.Max(MinimumColumnWidth, value * factor))];

        // Scaling can push a narrow column back up to the minimum and overflow again; the surplus then comes off
        // the widest columns, which are the ones that can spare it.
        double overflow = scaled.Sum() - available;
        while (overflow > 0.5)
        {
            int widest = Array.IndexOf(scaled, scaled.Max());
            double room = scaled[widest] - MinimumColumnWidth;
            if (room <= 0.5)
            {
                break;
            }

            double take = Math.Min(room, overflow);
            scaled[widest] -= take;
            overflow -= take;
        }

        return scaled;
    }

    private byte[] Page(
        ReportTable table,
        List<IReadOnlyList<ReportCell>> rows,
        double[] columns,
        int page,
        int pages,
        int rowsPerPage,
        double width,
        double height,
        HashSet<int> used)
    {
        StringBuilder content = new();
        double top = height - Margin;

        Text(content, used, table.Title, Margin, top - TitleSize, TitleSize, bold: true);
        Text(content, used, Subtitle(table), Margin, top - TitleSize - 12, BodySize, grey: true);

        double y = top - 34;
        Fill(content, Margin, y - RowHeight, width - (2 * Margin), RowHeight, 0.90);

        double x = Margin;
        for (int index = 0; index < table.Columns.Count; index++)
        {
            Cell(content, used, table.Columns[index].Label, x, y - RowHeight, columns[index], right: false, bold: true);
            x += columns[index];
        }

        y -= RowHeight;
        Line(content, Margin, y, width - Margin, y);

        for (int offset = 0; offset < rowsPerPage; offset++)
        {
            int index = (page * rowsPerPage) + offset;
            if (index >= rows.Count)
            {
                break;
            }

            IReadOnlyList<ReportCell> row = rows[index];
            bool totals = table.Totals.Count > 0 && index == rows.Count - 1;
            y -= RowHeight;
            x = Margin;
            for (int column = 0; column < table.Columns.Count; column++)
            {
                string text = column < row.Count ? row[column].Text : string.Empty;
                Cell(content, used, text, x, y, columns[column], ReportColumnFormats.IsNumeric(table.Columns[column].Format), totals);
                x += columns[column];
            }

            if (totals)
            {
                Line(content, Margin, y + RowHeight, width - Margin, y + RowHeight);
            }
        }

        Text(
            content,
            used,
            string.Create(CultureInfo.InvariantCulture, $"{page + 1} / {pages}"),
            width - Margin - 40,
            Margin,
            BodySize,
            grey: true);

        return Encoding.ASCII.GetBytes(content.ToString());
    }

    /// <summary>The line under the title: what was asked for, and when it was answered.</summary>
    private static string Subtitle(ReportTable table)
    {
        string when = table.RunAt.ToOffset(TimeSpan.FromHours(3)).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        string filters = table.Filters.Length > 0 ? table.Filters + " · " : string.Empty;
        string cut = table.Truncated ? " · обрізано" : string.Empty;
        return string.Create(CultureInfo.InvariantCulture, $"{filters}{table.Rows.Count} ряд. · {when}{cut}");
    }

    /// <summary>One cell: clipped to its column, and pushed to the right when it is a number.</summary>
    private void Cell(StringBuilder content, HashSet<int> used, string text, double x, double y, double width, bool right, bool bold = false)
    {
        string shown = Clip(text, width - 6);
        double at = right ? x + width - 3 - _font.Measure(shown, BodySize) : x + 3;
        Text(content, used, shown, at, y + 4, BodySize, bold);
    }

    /// <summary>As much of the text as fits, with an ellipsis when it did not.</summary>
    private string Clip(string text, double width)
    {
        if (width <= 0 || text.Length == 0 || _font.Measure(text, BodySize) <= width)
        {
            return text;
        }

        double ellipsis = _font.Measure("…", BodySize);
        StringBuilder kept = new();
        double used = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            double advance = _font.Measure(rune.ToString(), BodySize);
            if (used + advance + ellipsis > width)
            {
                break;
            }

            kept.Append(rune.ToString());
            used += advance;
        }

        return kept.Append('…').ToString();
    }

    /// <summary>
    /// Text at a point. The glyphs are addressed by id — that is what <c>Identity-H</c> means, and it is the whole
    /// trick: the reader does not have to know anything about Ukrainian, because the document carries both the
    /// letters' shapes and which shape each letter is.
    /// </summary>
    private void Text(StringBuilder content, HashSet<int> used, string text, double x, double y, double size, bool bold = false, bool grey = false)
    {
        if (text.Length == 0)
        {
            return;
        }

        StringBuilder hex = new();
        foreach ((ushort glyph, int codepoint) in _font.Glyphs(text))
        {
            hex.Append(glyph.ToString("X4", CultureInfo.InvariantCulture));
            used.Add(codepoint);
        }

        content.Append("BT\n");
        if (grey)
        {
            content.Append("0.45 0.45 0.45 rg\n");
        }

        // Faux bold: the glyphs are filled and stroked at once, which thickens them without a second font file.
        if (bold)
        {
            content.Append(CultureInfo.InvariantCulture, $"2 Tr {(size * 0.035).ToString("0.###", CultureInfo.InvariantCulture)} w\n");
        }

        content.Append(CultureInfo.InvariantCulture, $"/F1 {size.ToString("0.###", CultureInfo.InvariantCulture)} Tf\n");
        content.Append(CultureInfo.InvariantCulture, $"1 0 0 1 {Number(x)} {Number(y)} Tm\n");
        content.Append('<').Append(hex).Append("> Tj\n");
        if (bold)
        {
            content.Append("0 Tr\n");
        }

        if (grey)
        {
            content.Append("0 0 0 rg\n");
        }

        content.Append("ET\n");
    }

    private static void Fill(StringBuilder content, double x, double y, double width, double height, double grey) =>
        content.Append(CultureInfo.InvariantCulture, $"{Number(grey)} g\n{Number(x)} {Number(y)} {Number(width)} {Number(height)} re f\n0 g\n");

    private static void Line(StringBuilder content, double x1, double y1, double x2, double y2) =>
        content.Append(CultureInfo.InvariantCulture, $"0.7 G\n0.4 w\n{Number(x1)} {Number(y1)} m {Number(x2)} {Number(y2)} l S\n0 G\n");

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>
    /// The objects, the cross-reference table and the trailer. Seven fixed objects — the catalogue, the page tree,
    /// the two halves of the font, its descriptor, the <c>ToUnicode</c> map and the font file — and then two per
    /// page.
    /// </summary>
    private byte[] Assemble(List<byte[]> contents, double width, double height, HashSet<int> used)
    {
        const int fixedObjects = 7;
        int count = fixedObjects + (contents.Count * 2);
        List<long> offsets = new(count + 1) { 0 };

        using MemoryStream file = new();
        Write(file, "%PDF-1.7\n%âãÏÓ\n");

        string kids = string.Join(" ", Enumerable.Range(0, contents.Count).Select(page => $"{fixedObjects + 1 + (page * 2)} 0 R"));

        Object(file, offsets, 1, "<< /Type /Catalog /Pages 2 0 R >>");
        Object(file, offsets, 2, $"<< /Type /Pages /Kids [{kids}] /Count {contents.Count.ToString(CultureInfo.InvariantCulture)} >>");
        Object(
            file,
            offsets,
            3,
            "<< /Type /Font /Subtype /Type0 /BaseFont /" + TrueTypeFont.BaseFont
            + " /Encoding /Identity-H /DescendantFonts [4 0 R] /ToUnicode 6 0 R >>");
        Object(
            file,
            offsets,
            4,
            "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /" + TrueTypeFont.BaseFont
            + " /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >>"
            + " /FontDescriptor 5 0 R /DW 1000 /W [" + WidthArray(used) + "] /CIDToGIDMap /Identity >>");
        Object(
            file,
            offsets,
            5,
            "<< /Type /FontDescriptor /FontName /" + TrueTypeFont.BaseFont
            + " /Flags 32 /FontBBox [" + _font.Thousandths(_font.MinX) + " " + _font.Thousandths(_font.MinY)
            + " " + _font.Thousandths(_font.MaxX) + " " + _font.Thousandths(_font.MaxY) + "]"
            + " /ItalicAngle 0 /Ascent " + _font.Thousandths(_font.Ascender)
            + " /Descent " + _font.Thousandths(_font.Descender)
            + " /CapHeight " + _font.Thousandths(_font.CapHeight)
            + " /StemV 80 /FontFile2 7 0 R >>");
        Stream(file, offsets, 6, Encoding.ASCII.GetBytes(ToUnicode(used)), string.Empty);
        Stream(file, offsets, 7, _font.Program, $"/Length1 {_font.Program.Length.ToString(CultureInfo.InvariantCulture)} ");

        for (int page = 0; page < contents.Count; page++)
        {
            int pageObject = fixedObjects + 1 + (page * 2);
            Object(
                file,
                offsets,
                pageObject,
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + Number(width) + " " + Number(height) + "]"
                + " /Resources << /Font << /F1 3 0 R >> >> /Contents " + (pageObject + 1).ToString(CultureInfo.InvariantCulture) + " 0 R >>");
            Stream(file, offsets, pageObject + 1, contents[page], string.Empty);
        }

        long xref = file.Position;
        Write(file, $"xref\n0 {(count + 1).ToString(CultureInfo.InvariantCulture)}\n0000000000 65535 f \n");
        for (int index = 1; index <= count; index++)
        {
            Write(file, offsets[index].ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        }

        Write(
            file,
            $"trailer\n<< /Size {(count + 1).ToString(CultureInfo.InvariantCulture)} /Root 1 0 R >>\nstartxref\n{xref.ToString(CultureInfo.InvariantCulture)}\n%%EOF\n");
        return file.ToArray();
    }

    /// <summary>
    /// The widths of the glyphs this document actually uses. The rest fall back to <c>/DW</c>, which keeps the array
    /// to the few hundred characters a Ukrainian report contains rather than the font's six thousand glyphs.
    /// </summary>
    private string WidthArray(HashSet<int> used)
    {
        List<ushort> glyphs = [.. used.Select(_font.Glyph).Where(static glyph => glyph != 0).Distinct().Order()];
        StringBuilder array = new();
        foreach (ushort glyph in glyphs)
        {
            array
                .Append(glyph.ToString(CultureInfo.InvariantCulture))
                .Append(" [")
                .Append(_font.Thousandths(_font.Width(glyph)))
                .Append("] ");
        }

        return array.ToString().TrimEnd();
    }

    /// <summary>
    /// The map from glyph back to character. Without it a PDF is a picture of words: this is what makes the text
    /// selectable, searchable and copyable, which is the difference between a report and a screenshot.
    /// </summary>
    private string ToUnicode(HashSet<int> used)
    {
        List<(ushort Glyph, int Codepoint)> pairs =
        [
            .. used
                .Select(codepoint => (Glyph: _font.Glyph(codepoint), Codepoint: codepoint))
                .Where(static pair => pair.Glyph != 0)
                .DistinctBy(static pair => pair.Glyph)
                .OrderBy(static pair => pair.Glyph),
        ];

        StringBuilder map = new();
        map.Append(
            """
            /CIDInit /ProcSet findresource begin
            12 dict begin
            begincmap
            /CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def
            /CMapName /Adobe-Identity-UCS def
            /CMapType 2 def
            1 begincodespacerange
            <0000> <FFFF>
            endcodespacerange

            """);

        // A cmap section may hold at most a hundred entries, which is the format's rule and not ours.
        foreach (IReadOnlyList<(ushort Glyph, int Codepoint)> chunk in pairs.Chunk(100))
        {
            map.Append(CultureInfo.InvariantCulture, $"{chunk.Count} beginbfchar\n");
            foreach ((ushort glyph, int codepoint) in chunk)
            {
                map
                    .Append('<').Append(glyph.ToString("X4", CultureInfo.InvariantCulture)).Append("> <")
                    .Append(Utf16(codepoint))
                    .Append(">\n");
            }

            map.Append("endbfchar\n");
        }

        map.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return map.ToString();
    }

    /// <summary>A codepoint as the hex UTF-16 a <c>bfchar</c> entry carries; anything above the BMP is a pair.</summary>
    private static string Utf16(int codepoint)
    {
        string text = char.ConvertFromUtf32(codepoint);
        StringBuilder hex = new();
        foreach (char unit in text)
        {
            hex.Append(((ushort)unit).ToString("X4", CultureInfo.InvariantCulture));
        }

        return hex.ToString();
    }

    private static void Object(MemoryStream file, List<long> offsets, int number, string body)
    {
        offsets.Add(file.Position);
        Write(file, $"{number.ToString(CultureInfo.InvariantCulture)} 0 obj\n{body}\nendobj\n");
    }

    private static void Stream(MemoryStream file, List<long> offsets, int number, byte[] content, string extra)
    {
        offsets.Add(file.Position);
        Write(file, $"{number.ToString(CultureInfo.InvariantCulture)} 0 obj\n<< {extra}/Length {content.Length.ToString(CultureInfo.InvariantCulture)} >>\nstream\n");
        file.Write(content, 0, content.Length);
        Write(file, "\nendstream\nendobj\n");
    }

    /// <summary>
    /// Everything structural in a PDF is Latin-1; the text itself never goes through here, because it travels as
    /// glyph ids inside a hex string.
    /// </summary>
    private static void Write(MemoryStream file, string text)
    {
        byte[] bytes = Encoding.Latin1.GetBytes(text);
        file.Write(bytes, 0, bytes.Length);
    }
}
