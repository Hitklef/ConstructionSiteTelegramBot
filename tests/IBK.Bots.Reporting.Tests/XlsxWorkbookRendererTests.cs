using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using IBK.Bots.Core.Abstractions.Reports;

namespace IBK.Bots.Reporting.Tests;

/// <summary>
/// The multi-sheet workbook (plan/22 §4, 2026-10-13): one package, one tab per sheet, a summary block and tables
/// under headings on the first, and the same rule as the one-table renderer — a number stays a number.
/// </summary>
public sealed class XlsxWorkbookRendererTests
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    private static ReportWorkbook Sample() =>
        new(
            "ЗВІТ ПО МАТЕРІАЛАХ",
            "Обʼєкт: Соняшник · 13.10.2026",
            [
                new WorkbookSheet(
                    "Звіт",
                    [new SummaryLine("Незаактовано, грн", "4 500,00 ₴", 4500m), new SummaryLine("Позицій очікує", "1", 1L), new SummaryLine("Правило", "як у видаткових")],
                    [Tables.Sample(rows: 2) with { Title = "1. ЗА ПВР" }, Tables.Sample(rows: 1, totals: false) with { Title = "2. ПОЗА ПВР" }]),
                new WorkbookSheet("Заявки", [], [Tables.Sample(rows: 3)]),
                new WorkbookSheet("Звіт", [], [Tables.Sample(rows: 1)]),
            ],
            Tables.RunAt);

    [Fact]
    public void ThePackageHasOnePartPerSheetAndNamesEveryTab()
    {
        byte[] file = XlsxWorkbookRenderer.Render(Sample());
        using ZipArchive package = Open(file);

        Assert.Equal(
            ["[Content_Types].xml", "_rels/.rels", "xl/workbook.xml", "xl/_rels/workbook.xml.rels", "xl/styles.xml", "xl/worksheets/sheet1.xml", "xl/worksheets/sheet2.xml", "xl/worksheets/sheet3.xml"],
            package.Entries.Select(static entry => entry.FullName));

        // The two tabs called «Звіт» cannot both be: the second is «Звіт (2)», which is what Excel would insist on.
        XElement workbook = Read(package, "xl/workbook.xml");
        Assert.Equal(["Звіт", "Заявки", "Звіт (2)"], workbook.Descendants(Main + "sheet").Select(static sheet => sheet.Attribute("name")!.Value));
        Assert.Contains("worksheets/sheet3.xml", Read(package, "xl/_rels/workbook.xml.rels").Descendants().Select(static rel => rel.Attribute("Target")?.Value ?? string.Empty));
    }

    /// <summary>Title, subtitle, the summary lines, then each table as a heading, a header and its rows, and the footer.</summary>
    [Fact]
    public void TheFirstSheetReadsTopToBottom()
    {
        using ZipArchive package = Open(XlsxWorkbookRenderer.Render(Sample()));
        XElement sheet = Read(package, "xl/worksheets/sheet1.xml");
        IReadOnlyList<XElement> rows = [.. sheet.Descendants(Main + "row")];

        Assert.Equal("ЗВІТ ПО МАТЕРІАЛАХ", Inline(rows[0], "A1"));
        Assert.Equal("Обʼєкт: Соняшник · 13.10.2026", Inline(rows[1], "A2"));
        Assert.Equal("Незаактовано, грн", Inline(rows[2], "A3"));

        // A money summary is a number in the cell, with the money style; a count is a number; a sentence is text.
        XElement money = Cell(rows[2], "B3");
        Assert.Null(money.Attribute("t"));
        Assert.Equal("4500", money.Element(Main + "v")!.Value);
        Assert.Equal("1", Cell(rows[3], "B4").Element(Main + "v")!.Value);
        Assert.Equal("inlineStr", Cell(rows[4], "B5").Attribute("t")!.Value);

        // Row 6 is the gap; then the first block: its heading, its header, two rows, its sums; a gap; the second block.
        Assert.Equal("1. ЗА ПВР", Inline(rows[5], "A7"));
        Assert.Equal("Об'єкт", Inline(rows[6], "A8"));
        Assert.Equal("Соняшник", Inline(rows[7], "A9"));
        Assert.Equal("Разом", Inline(rows[9], "A11"));
        Assert.Equal("2. ПОЗА ПВР", Inline(rows[10], "A13"));
        Assert.Equal("Об'єкт", Inline(rows[11], "A14"));

        // No filter and no frozen pane on a sheet with more than one table; the footer is the moment it was made.
        Assert.Empty(sheet.Descendants(Main + "autoFilter"));
        Assert.Empty(sheet.Descendants(Main + "pane"));
        Assert.Equal("21.09.2026 10:30", Inline(rows[^1], "A" + rows[^1].Attribute("r")!.Value));
    }

    /// <summary>A journal sheet — one table, no summary — is frozen and filtered like the engine's own report.</summary>
    [Fact]
    public void AOneTableSheetIsFrozenAndFiltered()
    {
        using ZipArchive package = Open(XlsxWorkbookRenderer.Render(Sample()));
        XElement sheet = Read(package, "xl/worksheets/sheet2.xml");
        IReadOnlyList<XElement> rows = [.. sheet.Descendants(Main + "row")];

        // The tab's name on top, the header under it, three rows, the sums, the footer.
        Assert.Equal("Заявки", Inline(rows[0], "A1"));
        Assert.Equal("Об'єкт", Inline(rows[1], "A2"));
        Assert.Equal(7, rows.Count);
        Assert.Equal("A3", sheet.Descendants(Main + "pane").Single().Attribute("topLeftCell")!.Value);
        Assert.Equal("A2:E6", sheet.Descendants(Main + "autoFilter").Single().Attribute("ref")!.Value);
    }

    [Fact]
    public void TheSameWorkbookGivesTheSameBytes() =>
        Assert.Equal(XlsxWorkbookRenderer.Render(Sample()), XlsxWorkbookRenderer.Render(Sample()));

    [Fact]
    public void AWorkbookWithoutSheetsIsRefused() =>
        Assert.Throws<ArgumentException>(() => XlsxWorkbookRenderer.Render(new ReportWorkbook("x", "y", [], Tables.RunAt)));

    private static ZipArchive Open(byte[] file) => new(new MemoryStream(file), ZipArchiveMode.Read);

    private static XElement Read(ZipArchive package, string entry)
    {
        using Stream content = package.GetEntry(entry)!.Open();
        using StreamReader reader = new(content, Encoding.UTF8);
        return XElement.Parse(reader.ReadToEnd());
    }

    private static XElement Cell(XElement row, string reference) =>
        row.Elements(Main + "c").Single(cell => cell.Attribute("r")!.Value == reference);

    private static string Inline(XElement row, string reference) =>
        Cell(row, reference).Element(Main + "is")!.Element(Main + "t")!.Value;
}
