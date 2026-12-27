using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using IBK.Bots.Core.Abstractions.Reports;

namespace IBK.Bots.Reporting.Tests;

/// <summary>
/// The spreadsheet written by hand (plan/19 §1). The tests are about the package Excel expects — the parts, the
/// frozen header, the filter — and about the one decision that makes the file worth anything: a money column is a
/// column of numbers, not a column of the strings a person would have to retype before adding them up.
/// </summary>
public sealed class XlsxTableRendererTests
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    [Fact]
    public void ThePackageHasTheSixPartsASpreadsheetNeeds()
    {
        using ZipArchive package = Open(XlsxTableRenderer.Render(Tables.Sample()));

        Assert.Equal(
            ["[Content_Types].xml", "_rels/.rels", "xl/workbook.xml", "xl/_rels/workbook.xml.rels", "xl/styles.xml", "xl/worksheets/sheet1.xml"],
            package.Entries.Select(static entry => entry.FullName));
    }

    /// <summary>The title, the filters, the header, the rows and the sums — in that order, which is how it reads.</summary>
    [Fact]
    public void TheSheetReadsAsTitleFiltersHeaderRowsAndTotals()
    {
        XElement sheet = Sheet(XlsxTableRenderer.Render(Tables.Sample(rows: 3)));
        IReadOnlyList<XElement> rows = [.. sheet.Descendants(Main + "row")];

        Assert.Equal(7, rows.Count);
        Assert.Equal("Люди за об'єктами", Inline(rows[0], "A1"));
        Assert.Contains("01.09.2026–21.09.2026", Inline(rows[1], "A2"), StringComparison.Ordinal);
        Assert.Contains("3 ряд.", Inline(rows[1], "A2"), StringComparison.Ordinal);
        Assert.Equal("Об'єкт", Inline(rows[2], "A3"));
        Assert.Equal("Хто працював", Inline(rows[2], "E3"));
        Assert.Equal("Соняшник", Inline(rows[3], "A4"));
        Assert.Equal("Разом", Inline(rows[6], "A7"));

        // The header is frozen and filtered: scrolling and sorting work without anybody setting them up.
        Assert.Equal("A4", sheet.Descendants(Main + "pane").Single().Attribute("topLeftCell")!.Value);
        Assert.Equal("A3:E7", sheet.Descendants(Main + "autoFilter").Single().Attribute("ref")!.Value);
    }

    /// <summary>
    /// The decision this renderer exists for: numbers stay numbers and dates stay dates, each with the format that
    /// makes it read the way a person wrote it.
    /// </summary>
    [Fact]
    public void NumbersAndDatesAreStoredAsNumbersAndDates()
    {
        XElement sheet = Sheet(XlsxTableRenderer.Render(Tables.Sample(rows: 1)));
        XElement row = sheet.Descendants(Main + "row").Single(static element => element.Attribute("r")!.Value == "4");

        XElement money = Cell(row, "D4");
        Assert.Null(money.Attribute("t"));
        Assert.Equal("1234.56", money.Element(Main + "v")!.Value);

        XElement day = Cell(row, "B4");
        Assert.Equal("46266", day.Element(Main + "v")!.Value);

        XElement count = Cell(row, "C4");
        Assert.Equal("3", count.Element(Main + "v")!.Value);

        // And the text stays text — with its type said out loud, because a cell without one is a number.
        Assert.Equal("inlineStr", Cell(row, "A4").Attribute("t")!.Value);
    }

    /// <summary>The sheet's name is the report's, within the thirty-one characters and without what Excel refuses.</summary>
    [Theory]
    [InlineData("Люди за об'єктами", "Люди за об'єктами")]
    [InlineData("Звіт / за [вересень]", "Звіт   за  вересень")]
    [InlineData("", "Звіт")]
    [InlineData(
        "Дуже довга назва звіту яка точно не вміститься в межі",
        "Дуже довга назва звіту яка точн")]
    public void TheSheetNameIsTheReportsWithinWhatExcelAllows(string title, string expected) =>
        Assert.Equal(expected, XlsxTableRenderer.SheetName(title));

    [Theory]
    [InlineData(0, "A")]
    [InlineData(25, "Z")]
    [InlineData(26, "AA")]
    [InlineData(27, "AB")]
    [InlineData(51, "AZ")]
    [InlineData(52, "BA")]
    public void ColumnsAreNamedTheWayASpreadsheetNamesThem(int index, string expected) =>
        Assert.Equal(expected, XlsxTableRenderer.Column(index));

    /// <summary>
    /// A value with an ampersand or an angle bracket in it is a value, not markup — and a control character, which
    /// would make the file unopenable, is dropped rather than shipped.
    /// </summary>
    [Fact]
    public void TextIsEscapedAndUnopenableCharactersAreDropped()
    {
        ReportTable table = Tables.Sample(rows: 1);
        ReportTable awkward = table with
        {
            Rows = [[new ReportCell("Мет&Буд <ТОВ> \u0007\"лапки\"", "x"), .. table.Rows[0].Skip(1)]],
        };

        XElement sheet = Sheet(XlsxTableRenderer.Render(awkward));
        Assert.Equal("Мет&Буд <ТОВ> \"лапки\"", Inline(sheet.Descendants(Main + "row").Single(static row => row.Attribute("r")!.Value == "4"), "A4"));
    }

    /// <summary>The same table gives the same bytes; the zip's timestamps are fixed for exactly that reason.</summary>
    [Fact]
    public void TheSameTableGivesTheSameBytes() =>
        Assert.Equal(XlsxTableRenderer.Render(Tables.Sample(rows: 20)), XlsxTableRenderer.Render(Tables.Sample(rows: 20)));

    /// <summary>A report with nothing in it is still a file somebody can open.</summary>
    [Fact]
    public void AnEmptyReportIsStillAValidSpreadsheet()
    {
        XElement sheet = Sheet(XlsxTableRenderer.Render(Tables.Sample(rows: 0, totals: false)));

        Assert.Equal(3, sheet.Descendants(Main + "row").Count());
        Assert.Equal("A3:E3", sheet.Descendants(Main + "autoFilter").Single().Attribute("ref")!.Value);
    }

    private static ZipArchive Open(byte[] file) => new(new MemoryStream(file), ZipArchiveMode.Read);

    private static XElement Sheet(byte[] file)
    {
        using ZipArchive package = Open(file);
        using Stream content = package.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        using StreamReader reader = new(content, Encoding.UTF8);
        return XElement.Parse(reader.ReadToEnd());
    }

    private static XElement Cell(XElement row, string reference) =>
        row.Elements(Main + "c").Single(cell => cell.Attribute("r")!.Value == reference);

    private static string Inline(XElement row, string reference) =>
        Cell(row, reference).Element(Main + "is")!.Element(Main + "t")!.Value;
}
