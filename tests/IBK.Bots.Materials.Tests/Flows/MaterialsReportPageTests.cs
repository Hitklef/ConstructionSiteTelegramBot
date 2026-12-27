using System.IO.Compression;
using System.Xml.Linq;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// The report on the phone (owner, 2026-10-15): the Mini App page draws the same workbook the chat sends — the
/// summary's figures, the two blocks, the journals — and its file page is that workbook's bytes. The pages are
/// rendered as the shell renders them, from their providers, for the estimator.
/// </summary>
public sealed class MaterialsReportPageTests
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    [DatabaseFact]
    public async Task ThePageDrawsTheSummaryTheBlocksAndTheJournalsAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ThePageDrawsTheSummaryTheBlocksAndTheJournalsAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100, 230_00));
        Request request = await bot.OrderedAsync("1 40. скотч армований 10 шт");
        bot.Reader.Reads("РН-1", bot.Today, "Будпостач", 9_500_00,
            ("Цемент М500", "мішок", 30, 250_00, 7_500_00),
            ("Скотч армований", "шт", 10, 200_00, 2_000_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);
        await bot.ApproveAsync();
        string Office(string key, params object?[] arguments) => bot.Platform.Texts.Resolve(key, bot.Office.Language, arguments);

        MiniAppPage page = await RenderAsync(bot, "materials/report", ("object", bot.Site.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        Assert.Equal(Office("materials.report.workbook.title"), page.Title);
        Assert.Contains(bot.Site.Name, page.Lead, StringComparison.Ordinal);
        Assert.Equal(
            [Office("materials.report.sheet.summary"), Office("materials.report.block.sheet"), Office("materials.report.block.off_sheet"), Office("materials.report.sheet.requests"), Office("materials.report.sheet.receipts"), Office("materials.report.sheet.estimate")],
            page.Sections.Select(static section => section.Title));

        // No act yet, so no «Акти» section: an empty journal is not drawn. The summary's figures are the layout's: 30 × 250 on the sheet, 10 × 200 beside it, 9 500 in all.
        MiniAppSection summary = page.Sections[0];
        Assert.Equal(Office("materials.report.summary.left_sheet"), summary.Lines[0].Label);
        Assert.Equal(["750000", "200000", "950000"], summary.Lines.Take(3).Select(static line => Digits(line.Value)));

        Assert.Contains(page.Sections[1].Table!.Rows, row => row.Any(static cell => cell.Text == "Цемент М500"));
        Assert.Contains(page.Sections[2].Table!.Rows, row => row.Any(static cell => cell.Text == "Скотч армований"));
        Assert.Contains(page.Sections[4].Table!.Rows, row => row.Any(static cell => cell.Text == "РН-1"));

        MiniAppLink download = Assert.Single(page.Links, static link => link.IsDownload);
        Assert.Equal("materials/report/xlsx?object=" + bot.Site.Id, download.Route);
        Assert.EndsWith(".xlsx", download.FileName, StringComparison.Ordinal);
        Assert.Contains(bot.Site.Code, download.FileName, StringComparison.Ordinal);

        // The file page: the workbook, with the layout's sheets.
        MiniAppPage file = await RenderAsync(bot, "materials/report/xlsx", ("object", bot.Site.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.NotNull(file.File);
        Assert.Equal(download.FileName, file.File.Name);
        using ZipArchive package = new(new MemoryStream(file.File.Content.ToArray()), ZipArchiveMode.Read);
        using Stream workbook = package.GetEntry("xl/workbook.xml")!.Open();
        Assert.Equal(
            [Office("materials.report.sheet.summary"), Office("materials.report.sheet.requests"), Office("materials.report.sheet.receipts"), Office("materials.report.sheet.acts"), Office("materials.report.sheet.estimate")],
            XElement.Load(workbook).Descendants(Main + "sheet").Select(static sheet => sheet.Attribute("name")!.Value));
    }

    /// <summary>With one object the page goes straight to it; an object the person is not on is answered as none at all.</summary>
    [DatabaseFact]
    public async Task OneObjectIsNotAChoiceAndAStrangersObjectIsNotOfferedAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(OneObjectIsNotAChoiceAndAStrangersObjectIsNotOfferedAsync));
        string Office(string key, params object?[] arguments) => bot.Platform.Texts.Resolve(key, bot.Office.Language, arguments);

        MiniAppPage page = await RenderAsync(bot, "materials/report");
        Assert.Equal(Office("materials.report.empty", bot.Site.Name), page.Empty);
        Assert.DoesNotContain(page.Links, static link => link.IsDownload);

        MiniAppPage elsewhere = await RenderAsync(bot, "materials/report", ("object", "999999"));
        Assert.Equal(page.Empty, elsewhere.Empty);

        MiniAppPage file = await RenderAsync(bot, "materials/report/xlsx", ("object", "999999"));
        Assert.Null(file.File);
    }

    /// <summary>Money as the page writes it carries a currency sign and grouping spaces; the figure is its digits.</summary>
    private static string Digits(string value) => new([.. value.Where(char.IsAsciiDigit)]);

    private static async Task<MiniAppPage> RenderAsync(MaterialsHarness bot, string route, params (string Name, string Value)[] query)
    {
        IMiniAppPageProvider provider = bot.Platform.Services.GetServices<IMiniAppPageProvider>().Single(page => page.Route == route);
        MiniAppContext context = new(
            bot.Office,
            bot.Office.Language,
            new MiniAppQuery(query.ToDictionary(static item => item.Name, static item => item.Value, StringComparer.Ordinal)))
        {
            Bot = MaterialsHarness.Bot,
        };
        return await provider.RenderAsync(context, CancellationToken.None);
    }
}
