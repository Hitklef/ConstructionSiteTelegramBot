using System.Globalization;
using System.IO.Compression;
using System.Text;
using IBK.Bots.Core.Abstractions.Reports;

namespace IBK.Bots.Reporting;

/// <summary>
/// A multi-sheet report as a spreadsheet (plan/22 §4, 2026-10-13). It is <see cref="XlsxTableRenderer"/> with more
/// than one tab: the same package, the same styles, the same rule that a number stays a number — and a sheet that
/// is a summary block followed by tables under headings, which is what a report a person reads top to bottom looks
/// like, as opposed to a journal they sort.
/// <para>
/// The first sheet carries the workbook's title and subtitle; every sheet ends with the moment it was made. A
/// sheet with exactly one table and no summary is frozen and filtered like the engine's own; a sheet with several
/// is not, because a filter spans one table and a frozen pane one header.
/// </para>
/// </summary>
public sealed class XlsxWorkbookRenderer : IWorkbookRenderer
{
    public string Kind => ReportFileKinds.Xlsx;

    public Task<byte[]> RenderAsync(ReportWorkbook workbook, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        return Task.FromResult(Render(workbook));
    }

    public static byte[] Render(ReportWorkbook workbook)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        if (workbook.Sheets.Count == 0)
        {
            throw new ArgumentException("A workbook needs at least one sheet.", nameof(workbook));
        }

        using MemoryStream file = new();
        using (ZipArchive package = new(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            XlsxTableRenderer.Add(package, "[Content_Types].xml", ContentTypes(workbook.Sheets.Count));
            XlsxTableRenderer.Add(package, "_rels/.rels", XlsxTableRenderer.Relationships);
            XlsxTableRenderer.Add(package, "xl/workbook.xml", Workbook(workbook));
            XlsxTableRenderer.Add(package, "xl/_rels/workbook.xml.rels", WorkbookRelationships(workbook.Sheets.Count));
            XlsxTableRenderer.Add(package, "xl/styles.xml", XlsxTableRenderer.Styles);
            for (int index = 0; index < workbook.Sheets.Count; index++)
            {
                XlsxTableRenderer.Add(
                    package,
                    string.Create(CultureInfo.InvariantCulture, $"xl/worksheets/sheet{index + 1}.xml"),
                    Sheet(workbook, workbook.Sheets[index], index == 0));
            }
        }

        return file.ToArray();
    }

    /// <summary>The tab names, made distinct the way Excel insists: a second «Звіт» becomes «Звіт (2)».</summary>
    public static IReadOnlyList<string> SheetNames(IReadOnlyList<WorkbookSheet> sheets)
    {
        ArgumentNullException.ThrowIfNull(sheets);

        List<string> names = [];
        foreach (WorkbookSheet sheet in sheets)
        {
            string name = XlsxTableRenderer.SheetName(sheet.Name);
            string candidate = name;
            for (int suffix = 2; names.Contains(candidate, StringComparer.OrdinalIgnoreCase); suffix++)
            {
                string tail = string.Create(CultureInfo.InvariantCulture, $" ({suffix})");
                candidate = name.Length + tail.Length <= XlsxTableRenderer.MaximumSheetName ? name + tail : name[..(XlsxTableRenderer.MaximumSheetName - tail.Length)] + tail;
            }

            names.Add(candidate);
        }

        return names;
    }

    private static string ContentTypes(int sheets)
    {
        StringBuilder types = new();
        types.Append(
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>

            """);
        for (int index = 1; index <= sheets; index++)
        {
            types.Append(CultureInfo.InvariantCulture, $"  <Override PartName=\"/xl/worksheets/sheet{index}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>\n");
        }

        types.Append(
            """
              <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
            </Types>
            """);
        return types.ToString();
    }

    private static string WorkbookRelationships(int sheets)
    {
        StringBuilder rels = new();
        rels.Append(
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">

            """);
        for (int index = 1; index <= sheets; index++)
        {
            rels.Append(CultureInfo.InvariantCulture, $"  <Relationship Id=\"rId{index}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{index}.xml\"/>\n");
        }

        rels.Append(CultureInfo.InvariantCulture, $"  <Relationship Id=\"rId{sheets + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>\n");
        rels.Append("</Relationships>\n");
        return rels.ToString();
    }

    private static string Workbook(ReportWorkbook workbook)
    {
        IReadOnlyList<string> names = SheetNames(workbook.Sheets);
        StringBuilder xml = new();
        xml.Append(
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets>

            """);
        for (int index = 0; index < names.Count; index++)
        {
            xml.Append(CultureInfo.InvariantCulture, $"    <sheet name=\"{XlsxTableRenderer.Escape(names[index])}\" sheetId=\"{index + 1}\" r:id=\"rId{index + 1}\"/>\n");
        }

        xml.Append("  </sheets>\n</workbook>\n");
        return xml.ToString();
    }

    /// <summary>
    /// One sheet, top to bottom: the workbook's title and subtitle on the first, the summary lines, then each table
    /// as a heading, a header row, its rows and its sums, with an empty row between tables; the footer last.
    /// </summary>
    private static string Sheet(ReportWorkbook workbook, WorkbookSheet sheet, bool first)
    {
        int columns = Math.Max(2, sheet.Tables.Count == 0 ? 2 : sheet.Tables.Max(static table => table.Columns.Count));
        bool plain = sheet.Summary.Count == 0 && sheet.Tables.Count == 1;

        StringBuilder xml = new();
        xml.Append(
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">

            """);

        int row = 1;
        List<string> rows = [];
        if (first)
        {
            rows.Add(Text(row++, 0, workbook.Title, XlsxTableRenderer.TitleStyle));
            rows.Add(Text(row++, 0, workbook.Subtitle, XlsxTableRenderer.Plain));
        }
        else
        {
            rows.Add(Text(row++, 0, sheet.Name, XlsxTableRenderer.TitleStyle));
        }

        foreach (SummaryLine line in sheet.Summary)
        {
            string label = $"<c r=\"A{row.ToString(CultureInfo.InvariantCulture)}\" s=\"{XlsxTableRenderer.Bold}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{XlsxTableRenderer.Escape(line.Label)}</t></is></c>";
            string value = line.Raw is decimal money
                ? XlsxTableRenderer.Cell("B" + row.ToString(CultureInfo.InvariantCulture), new ReportCell(line.Value, money), ReportColumnFormats.Money, false)
                : line.Raw is long or int
                    ? XlsxTableRenderer.Cell("B" + row.ToString(CultureInfo.InvariantCulture), new ReportCell(line.Value, line.Raw), ReportColumnFormats.Number, false)
                    : XlsxTableRenderer.Cell("B" + row.ToString(CultureInfo.InvariantCulture), new ReportCell(line.Value, null), ReportColumnFormats.Text, false);
            rows.Add($"    <row r=\"{row.ToString(CultureInfo.InvariantCulture)}\">{label}{value}</row>\n");
            row++;
        }

        if (sheet.Summary.Count > 0)
        {
            row++;
        }

        int headerRow = 0;
        int lastTableRow = 0;
        foreach (ReportTable table in sheet.Tables)
        {
            if (!plain && table.Title.Length > 0)
            {
                rows.Add(Text(row++, 0, table.Title, XlsxTableRenderer.Bold));
            }

            headerRow = row;
            StringBuilder header = new();
            header.Append(CultureInfo.InvariantCulture, $"    <row r=\"{row}\">");
            for (int index = 0; index < table.Columns.Count; index++)
            {
                header.Append(CultureInfo.InvariantCulture, $"<c r=\"{XlsxTableRenderer.Column(index)}{row}\" s=\"{XlsxTableRenderer.Bold}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{XlsxTableRenderer.Escape(table.Columns[index].Label)}</t></is></c>");
            }

            header.Append("</row>\n");
            rows.Add(header.ToString());
            row++;

            foreach (IReadOnlyList<ReportCell> line in table.Rows)
            {
                StringBuilder cells = new();
                cells.Append(CultureInfo.InvariantCulture, $"    <row r=\"{row}\">");
                for (int index = 0; index < table.Columns.Count; index++)
                {
                    cells.Append(XlsxTableRenderer.Cell(
                        XlsxTableRenderer.Column(index) + row.ToString(CultureInfo.InvariantCulture),
                        index < line.Count ? line[index] : ReportCell.Empty,
                        table.Columns[index].Format,
                        false));
                }

                cells.Append("</row>\n");
                rows.Add(cells.ToString());
                row++;
            }

            if (table.Totals.Count > 0)
            {
                StringBuilder sums = new();
                sums.Append(CultureInfo.InvariantCulture, $"    <row r=\"{row}\">");
                for (int index = 0; index < table.Columns.Count; index++)
                {
                    ReportTotal? total = table.Totals.FirstOrDefault(candidate => candidate.Column.Name == table.Columns[index].Name);
                    string reference = XlsxTableRenderer.Column(index) + row.ToString(CultureInfo.InvariantCulture);
                    sums.Append(total is null
                        ? index == 0
                            ? $"<c r=\"{reference}\" s=\"{XlsxTableRenderer.Bold}\" t=\"inlineStr\"><is><t>Разом</t></is></c>"
                            : $"<c r=\"{reference}\" s=\"{XlsxTableRenderer.Bold}\"/>"
                        : $"<c r=\"{reference}\" s=\"{XlsxTableRenderer.Bold}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{XlsxTableRenderer.Escape(total.Total)}</t></is></c>");
                }

                sums.Append("</row>\n");
                rows.Add(sums.ToString());
                row++;
            }

            lastTableRow = row - 1;
            row++;
        }

        rows.Add(Text(row, 0, Footer(workbook), XlsxTableRenderer.Plain));

        if (plain && headerRow > 0)
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"{headerRow}\" topLeftCell=\"A{headerRow + 1}\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>\n");
        }

        xml.Append("  <cols>\n");
        for (int index = 0; index < columns; index++)
        {
            xml.Append(CultureInfo.InvariantCulture, $"    <col min=\"{index + 1}\" max=\"{index + 1}\" width=\"{Width(sheet, index)}\" customWidth=\"1\"/>\n");
        }

        xml.Append("  </cols>\n  <sheetData>\n");
        foreach (string line in rows)
        {
            xml.Append(line);
        }

        xml.Append("  </sheetData>\n");
        if (plain && headerRow > 0 && sheet.Tables[0].Columns.Count > 0)
        {
            xml.Append(CultureInfo.InvariantCulture, $"  <autoFilter ref=\"A{headerRow}:{XlsxTableRenderer.Column(sheet.Tables[0].Columns.Count - 1)}{Math.Max(headerRow, lastTableRow)}\"/>\n");
        }

        xml.Append("</worksheet>\n");
        return xml.ToString();
    }

    private static string Text(int row, int column, string text, int style) =>
        $"    <row r=\"{row.ToString(CultureInfo.InvariantCulture)}\"><c r=\"{XlsxTableRenderer.Column(column)}{row.ToString(CultureInfo.InvariantCulture)}\" s=\"{style.ToString(CultureInfo.InvariantCulture)}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{XlsxTableRenderer.Escape(text)}</t></is></c></row>\n";

    private static string Footer(ReportWorkbook workbook) =>
        workbook.RunAt.ToOffset(TimeSpan.FromHours(3)).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Wide enough for the widest label or value in that column, over every table and the summary.</summary>
    private static string Width(WorkbookSheet sheet, int index)
    {
        int widest = 8;
        if (index == 0)
        {
            foreach (SummaryLine line in sheet.Summary)
            {
                widest = Math.Max(widest, Math.Min(line.Label.Length, 48));
            }
        }

        if (index == 1)
        {
            foreach (SummaryLine line in sheet.Summary)
            {
                widest = Math.Max(widest, line.Value.Length);
            }
        }

        foreach (ReportTable table in sheet.Tables)
        {
            if (index < table.Columns.Count)
            {
                widest = Math.Max(widest, Math.Min(table.Columns[index].Label.Length, 24));
                foreach (IReadOnlyList<ReportCell> row in table.Rows)
                {
                    if (index < row.Count)
                    {
                        widest = Math.Max(widest, row[index].Text.Length);
                    }
                }
            }
        }

        return Math.Clamp(widest + 2, 8, XlsxTableRenderer.MaximumColumnWidth).ToString("0.##", CultureInfo.InvariantCulture);
    }
}
