using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// «📖 Відомість обʼєкта» on the phone (owner, 2026-10-16): the positions of the current sheet — number, name, unit —
/// with the version and its date above them; an object with no sheet says so; the page is one of the reports.
/// </summary>
public sealed class MaterialsSheetPageTests
{
    [DatabaseFact]
    public async Task ThePageListsThePositionsOfTheCurrentSheetAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ThePageListsThePositionsOfTheCurrentSheetAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100), ("2", "Пісок", "т", 12));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100), ("2", "Пісок", "т", 12), ("3", "Арматура 12", "м", 400));
        string Office(string key, params object?[] arguments) => bot.Platform.Texts.Resolve(key, bot.Office.Language, arguments);

        IMiniAppPageProvider provider = Provider(bot);
        Assert.True(provider.OnReports);
        Assert.False(provider.OnHome);
        Assert.Equal([RoleCodes.Office, RoleCodes.Admin], provider.AllowedRoles);

        // One object: the page skips the choice. The second upload is version 2, and the table is its three rows in order.
        MiniAppPage page = await RenderAsync(bot, provider);
        Assert.Equal(Office("materials.app.sheet.title"), page.Title);
        Assert.Contains(bot.Site.Name, page.Lead, StringComparison.Ordinal);
        Assert.Contains("2", page.Lead, StringComparison.Ordinal);
        Assert.Contains("3", page.Lead, StringComparison.Ordinal);
        Assert.Equal(
            [Office("materials.app.sheet.pos"), Office("materials.app.sheet.name"), Office("materials.app.sheet.unit"), Office("materials.app.sheet.state")],
            page.Table!.Columns.Select(static column => column.Label));
        Assert.Equal(
            [("1", "Цемент М500", "мішок"), ("2", "Пісок", "т"), ("3", "Арматура 12", "м")],
            page.Table.Rows.Select(static row => (row[0].Text, row[1].Text, row[2].Text)));
        Assert.Empty(page.Sections);
        Assert.DoesNotContain(page.Links, static link => link.IsDownload);
        Assert.Contains(page.Links, static link => link.Route == MiniAppRoutes.ReportsList);

        // From the reports the table is read-only: no row leads anywhere, nothing is offered to add (plan/15 §14).
        Assert.Empty(page.Table.RowRoutes);
        Assert.DoesNotContain(page.Links, static link => link.Route.StartsWith("materials/sheet/add", StringComparison.Ordinal));

        // The same page by the object's id, and an object the estimator is not on is not theirs to read.
        MiniAppPage named = await RenderAsync(bot, provider, ("object", bot.Site.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal(page.Table.Rows.Count, named.Table!.Rows.Count);
        MiniAppPage elsewhere = await RenderAsync(bot, provider, ("object", "999999"));
        Assert.Equal(page.Lead, elsewhere.Lead);
    }

    [DatabaseFact]
    public async Task AnObjectWithoutASheetSaysSoAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(AnObjectWithoutASheetSaysSoAsync));
        string Office(string key, params object?[] arguments) => bot.Platform.Texts.Resolve(key, bot.Office.Language, arguments);

        MiniAppPage page = await RenderAsync(bot, Provider(bot));
        Assert.Equal(Office("materials.app.sheet.empty", bot.Site.Name), page.Empty);
        Assert.Null(page.Table);
    }

    private static IMiniAppPageProvider Provider(MaterialsHarness bot) =>
        bot.Platform.Services.GetServices<IMiniAppPageProvider>().Single(static page => page.Route == "materials/sheet");

    private static async Task<MiniAppPage> RenderAsync(MaterialsHarness bot, IMiniAppPageProvider provider, params (string Name, string Value)[] query)
    {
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
