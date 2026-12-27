using System.Globalization;
using System.IO.Compression;
using System.Text;
using IBK.Bots.Core.Abstractions.Reports;

namespace IBK.Bots.Reporting;

/// <summary>
/// A report as a spreadsheet, written by hand (plan/19 §1). It is the writing counterpart of part 15's
/// <c>XlsxRows</c>: the same format, read there and produced here, and for the same reason — an <c>.xlsx</c> is a
/// zip of half a dozen small XML files, and half a dozen small XML files are cheaper than a dependency.
/// <para>
/// The one decision worth naming is that numbers stay numbers. A money column is written as a number with a money
/// format, not as the text «1 234,56 ₴» — because the first thing anybody does with a report in Excel is add a
/// column up, and a column of strings cannot be added up.
/// </para>
/// </summary>
public sealed class XlsxTableRenderer : IReportRenderer
{
    /// <summary>Excel's own limit on a sheet's name.</summary>
    public const int MaximumSheetName = 31;

    /// <summary>The widest a column is made; beyond this a long description would push everything else off screen.</summary>
    public const double MaximumColumnWidth = 60;

    /// <summary>
    /// The style indexes of <c>styles.xml</c>, in the order they are written there. They are referenced by number
    /// in every cell, so the order is part of the format and not a detail.
    /// </summary>
    internal const int Plain = 0;
    internal const int Bold = 1;
    private const int DateStyle = 2;
    private const int DateTimeStyle = 3;
    internal const int MoneyStyle = 4;
    private const int PercentStyle = 5;
    internal const int NumberStyle = 6;
    internal const int TitleStyle = 7;

    /// <summary>A fixed timestamp on every entry, so the same table always produces the same bytes.</summary>
    internal static readonly DateTimeOffset Epoch = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public string Kind => ReportFileKinds.Xlsx;

    public Task<byte[]> RenderAsync(ReportTable table, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(table);
        return Task.FromResult(Render(table));
    }

    public static byte[] Render(ReportTable table)
    {
        ArgumentNullException.ThrowIfNull(table);

        using MemoryStream file = new();
        using (ZipArchive package = new(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(package, "[Content_Types].xml", ContentTypes);
            Add(package, "_rels/.rels", Relationships);
            Add(package, "xl/workbook.xml", Workbook(table));
            Add(package, "xl/_rels/workbook.xml.rels", WorkbookRelationships);
            Add(package, "xl/styles.xml", Styles);
            Add(package, "xl/worksheets/sheet1.xml", Sheet(table));
        }

        return file.ToArray();
    }

    internal static void Add(ZipArchive package, string path, string content)
    {
        ZipArchiveEntry entry = package.CreateEntry(path, CompressionLevel.Optimal);
        entry.LastWriteTime = Epoch;
        using StreamWriter writer = new(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    internal const string ContentTypes =
        """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
          <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
          <Default Extension="xml" ContentType="application/xml"/>
          <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
          <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
          <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
        </Types>
        """;

    internal const string Relationships =
        """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
          <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
        </Relationships>
        """;

    private const string WorkbookRelationships =
        """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
          <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
          <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
        </Relationships>
        """;

    /// <summary>
    /// The formats, in the order their indexes assume. <c>164</c> upwards is where a file's own number formats live;
    /// everything below is Excel's and cannot be redefined.
    /// </summary>
    internal const string Styles =
        """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
          <numFmts count="4">
            <numFmt numFmtId="164" formatCode="#,##0.00"/>
            <numFmt numFmtId="165" formatCode="dd\.mm\.yyyy"/>
            <numFmt numFmtId="166" formatCode="dd\.mm\.yyyy\ hh:mm"/>
            <numFmt numFmtId="167" formatCode="0.0%"/>
          </numFmts>
          <fonts count="3">
            <font><sz val="11"/><name val="Calibri"/></font>
            <font><b/><sz val="11"/><name val="Calibri"/></font>
            <font><b/><sz val="14"/><name val="Calibri"/></font>
          </fonts>
          <fills count="3">
            <fill><patternFill patternType="none"/></fill>
            <fill><patternFill patternType="gray125"/></fill>
            <fill><patternFill patternType="solid"><fgColor rgb="FFE8EEF4"/><bgColor indexed="64"/></patternFill></fill>
          </fills>
          <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
          <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
          <cellXfs count="8">
            <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
            <xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1"/>
            <xf numFmtId="165" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/>
            <xf numFmtId="166" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/>
            <xf numFmtId="164" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/>
            <xf numFmtId="167" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/>
            <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
            <xf numFmtId="0" fontId="2" fillId="0" borderId="0" xfId="0" applyFont="1"/>
          </cellXfs>
          <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
        </styleSheet>
        """;

    private static string Workbook(ReportTable table) =>
        """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
          <sheets><sheet name="{NAME}" sheetId="1" r:id="rId1"/></sheets>
        </workbook>
        """.Replace("{NAME}", Escape(SheetName(table.Title)), StringComparison.Ordinal);

    /// <summary>Excel refuses a sheet name with these characters in it, or one longer than thirty-one.</summary>
    public static string SheetName(string title)
    {
        ArgumentNullException.ThrowIfNull(title);

        StringBuilder name = new();
        foreach (char character in title)
        {
            name.Append(character is '\\' or '/' or '?' or '*' or '[' or ']' or ':' ? ' ' : character);
        }

        string cleaned = name.ToString().Trim();
        if (cleaned.Length == 0)
        {
            return "Звіт";
        }

        return cleaned.Length <= MaximumSheetName ? cleaned : cleaned[..MaximumSheetName];
    }

    /// <summary>
    /// The sheet: the title, the filters, the header, the rows and the sums. The header is frozen and filtered, so
    /// the first thing a person does with a long report — scroll and sort — works without them setting it up.
    /// </summary>
    private static string Sheet(ReportTable table)
    {
        int columns = Math.Max(1, table.Columns.Count);
        string last = Column(columns - 1);

        StringBuilder sheet = new();
        sheet.Append(
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">

            """);

        sheet.Append("  <sheetViews><sheetView workbookViewId=\"0\">")
            .Append("<pane ySplit=\"3\" topLeftCell=\"A4\" activePane=\"bottomLeft\" state=\"frozen\"/>")
            .Append("</sheetView></sheetViews>\n");

        sheet.Append("  <cols>\n");
        for (int index = 0; index < columns; index++)
        {
            sheet.Append(CultureInfo.InvariantCulture, $"    <col min=\"{index + 1}\" max=\"{index + 1}\" width=\"{Width(table, index)}\" customWidth=\"1\"/>\n");
        }

        sheet.Append("  </cols>\n  <sheetData>\n");

        sheet.Append(CultureInfo.InvariantCulture, $"    <row r=\"1\"><c r=\"A1\" s=\"{TitleStyle}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Escape(table.Title)}</t></is></c></row>\n");
        sheet.Append(CultureInfo.InvariantCulture, $"    <row r=\"2\"><c r=\"A2\" s=\"{Plain}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Escape(Subtitle(table))}</t></is></c></row>\n");

        sheet.Append("    <row r=\"3\">");
        for (int index = 0; index < table.Columns.Count; index++)
        {
            sheet.Append(CultureInfo.InvariantCulture, $"<c r=\"{Column(index)}3\" s=\"{Bold}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Escape(table.Columns[index].Label)}</t></is></c>");
        }

        sheet.Append("</row>\n");

        int row = 4;
        foreach (IReadOnlyList<ReportCell> line in table.Rows)
        {
            sheet.Append(CultureInfo.InvariantCulture, $"    <row r=\"{row}\">");
            for (int index = 0; index < table.Columns.Count; index++)
            {
                sheet.Append(Cell(Column(index) + row.ToString(CultureInfo.InvariantCulture), index < line.Count ? line[index] : ReportCell.Empty, table.Columns[index].Format, false));
            }

            sheet.Append("</row>\n");
            row++;
        }

        if (table.Totals.Count > 0)
        {
            sheet.Append(CultureInfo.InvariantCulture, $"    <row r=\"{row}\">");
            for (int index = 0; index < table.Columns.Count; index++)
            {
                ReportTotal? total = table.Totals.FirstOrDefault(candidate => candidate.Column.Name == table.Columns[index].Name);
                string reference = Column(index) + row.ToString(CultureInfo.InvariantCulture);
                sheet.Append(total is null
                    ? index == 0
                        ? $"<c r=\"{reference}\" s=\"{Bold}\" t=\"inlineStr\"><is><t>Разом</t></is></c>"
                        : $"<c r=\"{reference}\" s=\"{Bold}\"/>"
                    : $"<c r=\"{reference}\" s=\"{Bold}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Escape(total.Total)}</t></is></c>");
            }

            sheet.Append("</row>\n");
            row++;
        }

        sheet.Append("  </sheetData>\n");
        sheet.Append(CultureInfo.InvariantCulture, $"  <autoFilter ref=\"A3:{last}{Math.Max(3, row - 1).ToString(CultureInfo.InvariantCulture)}\"/>\n");
        sheet.Append("</worksheet>\n");
        return sheet.ToString();
    }

    private static string Subtitle(ReportTable table)
    {
        string when = table.RunAt.ToOffset(TimeSpan.FromHours(3)).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        string filters = table.Filters.Length > 0 ? table.Filters + " · " : string.Empty;
        string cut = table.Truncated ? " · обрізано" : string.Empty;
        return string.Create(CultureInfo.InvariantCulture, $"{filters}{table.Rows.Count} ряд. · {when}{cut}");
    }

    /// <summary>
    /// One cell. A value that is genuinely a number or a date is written as one, with the style that formats it;
    /// everything else is written as text, inline rather than through a shared-strings table because a report is
    /// read once and a second part to keep in step is a second thing to get wrong.
    /// </summary>
    internal static string Cell(string reference, ReportCell cell, string format, bool bold)
    {
        int style = bold ? Bold : format switch
        {
            ReportColumnFormats.Money => MoneyStyle,
            ReportColumnFormats.Date => DateStyle,
            ReportColumnFormats.DateTime => DateTimeStyle,
            ReportColumnFormats.Percent => PercentStyle,
            ReportColumnFormats.Number => NumberStyle,
            _ => Plain,
        };

        if (cell.Text.Length == 0)
        {
            return $"<c r=\"{reference}\" s=\"{style.ToString(CultureInfo.InvariantCulture)}\"/>";
        }

        if (cell.Value is { } value && Numeric(value, format) is { } number)
        {
            return $"<c r=\"{reference}\" s=\"{style.ToString(CultureInfo.InvariantCulture)}\"><v>{number}</v></c>";
        }

        return $"<c r=\"{reference}\" s=\"{style.ToString(CultureInfo.InvariantCulture)}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Escape(cell.Text)}</t></is></c>";
    }

    /// <summary>
    /// The value as a spreadsheet stores it, or <see langword="null"/> when it is text. A date is a day count from
    /// the last day of 1899 — the format's own oddity, kept because every spreadsheet expects it.
    /// </summary>
    private static string? Numeric(object value, string format) => value switch
    {
        DateOnly day when format is ReportColumnFormats.Date or ReportColumnFormats.DateTime => Serial(day.ToDateTime(TimeOnly.MinValue)),
        DateTime moment when format is ReportColumnFormats.Date or ReportColumnFormats.DateTime => Serial(moment),
        DateTimeOffset instant when format is ReportColumnFormats.Date or ReportColumnFormats.DateTime => Serial(instant.DateTime),
        decimal number when format is not ReportColumnFormats.Text => number.ToString(CultureInfo.InvariantCulture),
        long number when format is not ReportColumnFormats.Text => number.ToString(CultureInfo.InvariantCulture),
        int number when format is not ReportColumnFormats.Text => number.ToString(CultureInfo.InvariantCulture),
        short number when format is not ReportColumnFormats.Text => number.ToString(CultureInfo.InvariantCulture),
        double number when format is not ReportColumnFormats.Text => number.ToString(CultureInfo.InvariantCulture),
        _ => null,
    };

    private static string Serial(DateTime moment) =>
        (moment - new DateTime(1899, 12, 30, 0, 0, 0, DateTimeKind.Unspecified)).TotalDays.ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>Wide enough for the widest value, in the character units a spreadsheet measures columns in.</summary>
    private static string Width(ReportTable table, int index)
    {
        int widest = index < table.Columns.Count ? table.Columns[index].Label.Length : 8;
        foreach (IReadOnlyList<ReportCell> row in table.Rows)
        {
            if (index < row.Count)
            {
                widest = Math.Max(widest, row[index].Text.Length);
            }
        }

        return Math.Clamp(widest + 2, 8, MaximumColumnWidth).ToString("0.##", CultureInfo.InvariantCulture);
    }

    /// <summary>A, B, … Z, AA, AB — the spreadsheet's own way of numbering columns.</summary>
    public static string Column(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);

        StringBuilder name = new();
        int value = index;
        do
        {
            name.Insert(0, (char)('A' + (value % 26)));
            value = (value / 26) - 1;
        }
        while (value >= 0);

        return name.ToString();
    }

    internal static string Escape(string value)
    {
        StringBuilder escaped = new(value.Length);
        foreach (char character in value)
        {
            // Everything below a space except tab, newline and return is illegal in XML and would make the file
            // unopenable; a report's text should never carry one, and if it does it is dropped rather than shipped.
            if (character < 0x20 && character is not ('\t' or '\n' or '\r'))
            {
                continue;
            }

            escaped.Append(character switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&quot;",
                '\'' => "&apos;",
                _ => character.ToString(),
            });
        }

        return escaped.ToString();
    }
}
