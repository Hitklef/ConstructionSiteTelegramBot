using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Materials.Tests.Resources;

/// <summary>
/// The AVK estimate as it actually arrives (plan/15 §4): a header above the header, sections, «Разом», a numbering
/// column that may or may not be there. The reader is tolerant on purpose — the only columns it insists on are the
/// name and the quantity — and everything it skipped is counted, so the uploader is told rather than left guessing.
/// </summary>
public sealed class ResourceSheetTests
{
    private static readonly string[][] Estimate =
    [
        ["ТОВ «Будівельник»", "", "", "", ""],
        ["Кошторис на об'єкт «Соняшник»", "", "", "", ""],
        ["", "", "", "", ""],
        ["№ поз.", "Найменування", "Од. вим.", "К-сть", "Ціна за одиницю"],
        ["Розділ 1. Оздоблення", "", "", "", ""],
        ["1", "Цемент М400", "мішок", "120", "215,50"],
        ["2", "Пісок річковий", "т", "8,5", "1 200"],
        ["3", "Профіль CD 60х27", "шт", "300", "89"],
        ["", "Разом по розділу", "", "", ""],
        ["Підпис: ____", "", "", "", ""],
    ];

    [Fact]
    public void TheHeaderIsFoundUnderWhateverIsAboveIt()
    {
        SheetRead read = ResourceSheet.Read([.. Estimate.Select(static row => (IReadOnlyList<string>)row)]);

        Assert.Null(read.Failure);
        Assert.Equal(3, read.HeaderRow);
        Assert.Equal(3, read.Positions.Count);
        Assert.Equal(["1", "2", "3"], read.Positions.Select(static position => position.PosNo));
        Assert.Equal("Цемент М400", read.Positions[0].Name);
        Assert.Equal(21550, read.Positions[0].PricePlanKop);
        Assert.Equal(8.5m, read.Positions[1].QtyPlan);
        Assert.Equal(120000, read.Positions[1].PricePlanKop);

        // The section row, «Разом» and the signature are not positions, and the report says how many there were.
        Assert.Equal(3, read.Skipped);
        Assert.Equal(0, read.Duplicates);
    }

    /// <summary>
    /// A «Код»/«Шифр» column is a classifier, not the position number, and a header that merely contains the letters
    /// of a word («Коди», «Одиниця») is not that word. Until 2026-10-02 «Код» was read as the number column and every
    /// position was numbered by its classifier code.
    /// </summary>
    [Fact]
    public void ACodeColumnIsNeitherTheNumberNorTheName()
    {
        SheetRead read = ResourceSheet.Read(
        [
            ["№", "Код", "Найменування", "Од. вим.", "Кількість"],
            ["1", "С111-23", "Цемент", "т", "10"],
            ["2", "С111-24", "Пісок", "т", "2"],
        ]);

        Assert.Null(read.Failure);
        Assert.Equal(["1", "2"], read.Positions.Select(static position => position.PosNo));
        Assert.Equal(["Цемент", "Пісок"], read.Positions.Select(static position => position.Name));
        Assert.Equal("т", read.Positions[0].Unit);
        Assert.Equal(10m, read.Positions[0].QtyPlan);
    }

    [Fact]
    public void WithoutANumberColumnThePositionsAreNumberedInOrder()
    {
        SheetRead read = ResourceSheet.Read(
        [
            ["Найменування", "К-сть"],
            ["Цемент", "10"],
            ["Пісок", "2"],
        ]);

        Assert.Equal(["1", "2"], read.Positions.Select(static position => position.PosNo));
        Assert.Equal("шт", read.Positions[0].Unit);
    }

    [Fact]
    public void TwoRowsWithOneNumberKeepTheFirst()
    {
        SheetRead read = ResourceSheet.Read(
        [
            ["№", "Найменування", "К-сть"],
            ["1", "Цемент", "10"],
            ["1", "Цемент інший", "5"],
        ]);

        Assert.Equal("Цемент", Assert.Single(read.Positions).Name);
        Assert.Equal(1, read.Duplicates);
    }

    [Fact]
    public void AFileThatIsNotAnEstimateSaysWhyAsACode()
    {
        Assert.Equal(SheetFailures.NoHeader, ResourceSheet.Read([["Дата", "Сума"], ["01.09", "100"]]).Failure);
        Assert.Equal(SheetFailures.NoPositions, ResourceSheet.Read([["Найменування", "К-сть"], ["Цемент", "0"]]).Failure);
    }

    /// <summary>
    /// The reasons are codes, and the person reads them from the module's texts — in every language, because the
    /// key is built from the code at run time and no scan of the source can see it.
    /// </summary>
    [DatabaseFact]
    public async Task EveryReasonASheetIsRefusedForHasItsSentenceInEveryLanguageAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(EveryReasonASheetIsRefusedForHasItsSentenceInEveryLanguageAsync));

        foreach (string failure in new[] { SheetFailures.NoHeader, SheetFailures.NoPositions, SheetFailures.NotAWorkbook })
        {
            foreach (string language in IBK.Bots.Core.Abstractions.MasterData.Languages.All)
            {
                Assert.True(bot.Platform.Texts.Has("materials.import." + failure, language), $"materials.import.{failure} ({language})");
            }
        }
    }

    /// <summary>
    /// A workbook as openpyxl or EPPlus writes it — the package's own relationships, absolute targets, the strings in
    /// a shared-strings part — is read exactly like the one Excel writes. Until 2026-09-28 every such file was
    /// refused: «The workbook has no sheet at xl/xl/worksheets/sheet1.xml».
    /// </summary>
    [Fact]
    public void AWorkbookALibraryWroteReadsLikeTheOneExcelWrote()
    {
        IReadOnlyList<IReadOnlyList<string>> rows = [.. Estimate.Select(static row => (IReadOnlyList<string>)row)];

        using MemoryStream excel = new(TestWorkbook.Build(rows));
        using MemoryStream library = new(TestWorkbook.Build(rows, WorkbookLayout.Library));
        XlsxSheet written = XlsxRows.ReadFirstSheet(excel);
        XlsxSheet exported = XlsxRows.ReadFirstSheet(library);

        Assert.Equal(written.Name, exported.Name);
        Assert.Equal(written.Rows.Select(static row => string.Join("|", row)), exported.Rows.Select(static row => string.Join("|", row)));
        Assert.Equal(3, ResourceSheet.Read(exported.Rows).Positions.Count);
    }

    [Theory]
    [InlineData("xl/workbook.xml", "worksheets/sheet1.xml", "xl/worksheets/sheet1.xml")]
    [InlineData("xl/workbook.xml", "/xl/worksheets/sheet1.xml", "xl/worksheets/sheet1.xml")]
    [InlineData("xl/workbook.xml", "../xl/worksheets/sheet2.xml", "xl/worksheets/sheet2.xml")]
    [InlineData("xl/workbook.xml", "./worksheets/./sheet1.xml", "xl/worksheets/sheet1.xml")]
    [InlineData("xl/workbook.xml", "worksheets\\sheet1.xml", "xl/worksheets/sheet1.xml")]
    [InlineData("", "xl/workbook.xml", "xl/workbook.xml")]
    [InlineData("", "/xl/workbook.xml", "xl/workbook.xml")]
    public void ATargetIsReadTheWayOpcReadsIt(string source, string target, string expected) =>
        Assert.Equal(expected, XlsxRows.ResolveTarget(source, target));

    /// <summary>A zip that is not a workbook, and bytes that are not a zip, are refused as what they are.</summary>
    [Fact]
    public void AFileThatIsNotAWorkbookIsRefusedAsOne()
    {
        using MemoryStream text = new("це не таблиця"u8.ToArray());
        Assert.Throws<InvalidDataException>(() => XlsxRows.ReadFirstSheet(text));

        using MemoryStream zip = new();
        using (System.IO.Compression.ZipArchive archive = new(zip, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using StreamWriter writer = new(archive.CreateEntry("readme.txt").Open());
            writer.Write("hello");
        }

        zip.Position = 0;
        Assert.Throws<InvalidDataException>(() => XlsxRows.ReadFirstSheet(zip));
    }

    [Theory]
    [InlineData("215,50", 215.50d)]
    [InlineData("1 200", 1200d)]
    [InlineData("1200.5", 1200.5d)]
    [InlineData("", null)]
    [InlineData("—", null)]
    public void ASpreadsheetNumberIsReadHoweverItIsWritten(string cell, double? expected) =>
        Assert.Equal((decimal?)expected, ResourceSheet.Number(cell));

    [Theory]
    [InlineData("1.0", "1")]
    [InlineData(" 12 ", "12")]
    [InlineData("1.1", "1.1")]
    public void ANumberIsALabelNotArithmetic(string raw, string expected) =>
        Assert.Equal(expected, ResourceSheet.NormalizePosition(raw));

    /// <summary>
    /// plan/05 §4 <c>limits.xlsx_max_rows</c>: a sheet longer than the ceiling is refused whole. Until part 21's review
    /// the reader cut it at twenty thousand rows and said nothing, and the setting was read by nobody — an estimate
    /// imported without its tail would have been a version somebody trusted and nobody checked.
    /// </summary>
    [Fact]
    public void ASheetLongerThanTheCeilingIsRefusedNotCut()
    {
        byte[] workbook = MaterialsHarness.Workbook([.. Enumerable.Range(1, 5).Select(static row => (IReadOnlyList<string>)[row.ToString(System.Globalization.CultureInfo.InvariantCulture), "Цемент"])]);

        using (MemoryStream exact = new(workbook))
        {
            Assert.Equal(5, XlsxRows.ReadFirstSheet(exact, maximumRows: 5).Rows.Count);
        }

        using MemoryStream over = new(workbook);
        SheetTooLongException refused = Assert.Throws<SheetTooLongException>(() => XlsxRows.ReadFirstSheet(over, maximumRows: 4));
        Assert.Equal(4, refused.MaximumRows);
    }

    /// <summary>The whole of it: a real workbook in, a stored version out, and a second one with its differences.</summary>
    [DatabaseFact]
    public async Task ImportingTwiceKeepsTheOldVersionAndReportsWhatChangedAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ImportingTwiceKeepsTheOldVersionAndReportsWhatChangedAsync));

        using (MemoryStream workbook = new(MaterialsHarness.Workbook([.. Estimate.Select(static row => (IReadOnlyList<string>)row)])))
        {
            SheetRead read = ResourceSheet.Read(XlsxRows.ReadFirstSheet(workbook).Rows);
            Assert.Equal(3, read.Positions.Count);

            SheetImport first = await bot.Service.ImportAsync(bot.Site.Id, read, bot.Office.Id, null, CancellationToken.None);
            Assert.Equal(1, first.Version.VersionNo);
            Assert.True(first.Version.IsCurrent);
            Assert.True(first.Diff.IsFirst);
        }

        string[][] corrected =
        [
            ["№ поз.", "Найменування", "Од. вим.", "К-сть", "Ціна за одиницю"],
            ["1", "Цемент М500", "мішок", "120", "230"],
            ["2", "Пісок річковий", "т", "12", "1 200"],
            ["4", "Гіпсокартон 12,5", "лист", "60", "310"],
        ];

        using (MemoryStream workbook = new(MaterialsHarness.Workbook([.. corrected.Select(static row => (IReadOnlyList<string>)row)])))
        {
            SheetRead read = ResourceSheet.Read(XlsxRows.ReadFirstSheet(workbook).Rows);
            SheetImport second = await bot.Service.ImportAsync(bot.Site.Id, read, bot.Office.Id, null, CancellationToken.None);

            Assert.Equal(2, second.Version.VersionNo);
            Assert.Equal("4. Гіпсокартон 12,5", Assert.Single(second.Diff.Added));
            Assert.Equal("3. Профіль CD 60х27", Assert.Single(second.Diff.Vanished));
            Assert.Equal(2, second.Diff.Changed.Count);
            Assert.Contains(second.Diff.Changed, change => change.Contains("Цемент М400 → Цемент М500", StringComparison.Ordinal));
            Assert.Contains(second.Diff.Changed, change => change.Contains("8.5 → 12", StringComparison.Ordinal));
        }

        // A line renamed, re-measured and re-counted at once reports all three, not the first difference found.
        string[][] reworked =
        [
            ["№ поз.", "Найменування", "Од. вим.", "К-сть"],
            ["1", "Цемент М500", "мішок", "120"],
            ["2", "Пісок кар'єрний", "м³", "9"],
            ["4", "Гіпсокартон 12,5", "лист", "60"],
        ];

        using (MemoryStream workbook = new(MaterialsHarness.Workbook([.. reworked.Select(static row => (IReadOnlyList<string>)row)])))
        {
            SheetRead read = ResourceSheet.Read(XlsxRows.ReadFirstSheet(workbook).Rows);
            SheetImport third = await bot.Service.ImportAsync(bot.Site.Id, read, bot.Office.Id, null, CancellationToken.None);

            Assert.Equal(3, third.Version.VersionNo);
            Assert.Equal("2. Пісок річковий → Пісок кар'єрний, т → м³, 12 → 9", Assert.Single(third.Diff.Changed));
            Assert.Empty(third.Diff.Added);
            Assert.Empty(third.Diff.Vanished);
        }

        // The old versions are kept, and exactly one is current.
        Assert.Equal(3, await bot.CountAsync("SELECT count(*) FROM materials.resource_versions"));
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM materials.resource_versions WHERE is_current"));
        Assert.Equal(9, await bot.CountAsync("SELECT count(*) FROM materials.resource_items"));

        IReadOnlyList<ResourceItem> current = await bot.Resources.PositionsAsync(bot.Site.Id, CancellationToken.None);
        Assert.Equal(["1", "2", "4"], current.Select(static position => position.PosNo));
    }

    /// <summary>
    /// The same file uploaded twice is a new version that changed nothing — and says so, rather than calling itself
    /// the first sheet of the object, which is what an empty difference read as until 2026-09-28.
    /// </summary>
    [DatabaseFact]
    public async Task ASecondUploadOfTheSameSheetSaysNothingChangedAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ASecondUploadOfTheSameSheetSaysNothingChangedAsync));

        SheetImport first = await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 120m));
        SheetImport again = await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 120m));

        Assert.True(first.Diff.IsFirst);
        Assert.False(first.Diff.IsSame);
        Assert.False(again.Diff.IsFirst);
        Assert.True(again.Diff.IsSame);

        IReadOnlyList<string> report = bot.Service.Cards.Imported(bot.Site.Name, again, bot.Foreman.Language);
        Assert.Contains(bot.Text("materials.import.same"), report);
        Assert.DoesNotContain(bot.Text("materials.import.first"), report);
    }

    /// <summary>
    /// A corrected estimate does not give back what was already asked for (D11 of the 2026-09-28 walkthrough): the
    /// fifty bags requested against version 1 still count once version 2 raises the plan, because a position is its
    /// number. A number whose unit changed is another quantity, and is not added up.
    /// </summary>
    [DatabaseFact]
    public async Task ANewVersionOfTheSheetStillCountsWhatWasRequestedAgainstTheOldOneAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ANewVersionOfTheSheetStillCountsWhatWasRequestedAgainstTheOldOneAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 120m), ("2", "Пісок річковий", "т", 12m));
        await bot.RequestAsync("1 50. 2 5");
        await bot.SendAsync(bot.Text("confirm.yes"));

        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 150m), ("2", "Пісок річковий", "м3", 9m));

        IReadOnlyList<ResourceItem> current = await bot.Resources.PositionsAsync(bot.Site.Id, CancellationToken.None);
        IReadOnlyDictionary<long, ResourceBalance> balances = await bot.Resources.BalancesAsync(bot.Site.Id, CancellationToken.None);
        ResourceBalance cement = balances[current.Single(static position => position.PosNo == "1").Id];
        ResourceBalance sand = balances[current.Single(static position => position.PosNo == "2").Id];

        Assert.Equal((50m, 100m), (cement.QtyRequested, cement.QtyLeft));
        Assert.Equal((0m, 9m), (sand.QtyRequested, sand.QtyLeft));

        // And the next request's card says what is really left.
        await bot.RequestAsync("1 120");
        Assert.Contains(bot.Text("materials.card.over_plan", "100"), bot.Card, StringComparison.Ordinal);
    }
}
