using System.Globalization;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Reports;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// The estimator's hand on the sheet (plan/15 §14, owner 2026-10-19): a position struck off, a material that ran out,
/// a new material under the freed number — through the forms of the Mini App answered into the «📖 Відомість» step.
/// What matters is identity: the struck-off material keeps what was asked for under it, in the balance and in the
/// report, and the new one under the same number starts with nothing.
/// </summary>
public sealed class SheetEditingTests
{
    private const string ImportSheetFlow = "materials.import_sheet";

    private const string PositionForm = "mt_sheet_pos";

    private const string AddForm = "mt_sheet_add";

    [DatabaseFact]
    public async Task AStruckOffMaterialKeepsItsRequestsAndFreesItsNumberAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(AStruckOffMaterialKeepsItsRequestsAndFreesItsNumberAsync));
        await bot.SheetAsync(bot.Site, ("12", "Цемент М400", "мішок", 200, 230_00), ("15", "Пісок річковий", "т", 30, 0));
        Request request = await bot.OrderedAsync("12 50");
        long cement = (await bot.Resources.FindAsync(bot.Site.Id, ["12"]))["12"].Id;
        string site = bot.Site.Id.ToString(CultureInfo.InvariantCulture);
        string Office(string key, params object?[] arguments) => bot.Platform.Texts.Resolve(key, bot.Office.Language, arguments);

        await bot.StartOperationAsync(ImportSheetFlow);
        Assert.Contains(Office("materials.import.what", bot.Site.Name), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1], StringComparison.Ordinal);

        // 🗑: the foreman no longer finds №12, the balance forgets it, the page still shows it — struck off.
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, PositionForm, new { @object = site, item = cement.ToString(CultureInfo.InvariantCulture), pos = "12", action = "remove" });
        bot.OfficeCardAbout(Office("materials.sheet.removed", "12", "Цемент М400"));
        Assert.Empty(await bot.Resources.FindAsync(bot.Site.Id, ["12"]));
        Assert.DoesNotContain(await bot.Resources.PositionsAsync(bot.Site.Id), item => item.Id == cement);
        Assert.Contains(await bot.Resources.PositionsAsync(bot.Site.Id, includeRemoved: true), item => item.Id == cement && item.IsRemoved);
        Assert.False((await bot.Resources.BalancesAsync(bot.Site.Id)).ContainsKey(cement));
        Assert.Equal(RequestStatuses.Ordered, (await bot.Requests.FindAsync(request.Id, CancellationToken.None))!.Items[0].Status);

        // The same, twice: nothing to do.
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, PositionForm, new { @object = site, item = cement.ToString(CultureInfo.InvariantCulture), pos = "12", action = "remove" });
        bot.OfficeCardAbout(Office("materials.sheet.unchanged"));

        // ➕ under the freed number: a new material with the whole of its plan free — the fifty bags of the old one are not its.
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, AddForm, new { @object = site, pos = "12", name = "Цемент М500", unit = "мішок", qty = "120", price = "250" });
        bot.OfficeCardAbout(Office("materials.sheet.added", "12", "Цемент М500", "120", "мішок"));
        ResourceItem added = (await bot.Resources.FindAsync(bot.Site.Id, ["12"]))["12"];
        Assert.Equal(("Цемент М500", "мішок", 120m, 250_00L), (added.Name, added.Unit, added.QtyPlan, added.PricePlanKop));
        Assert.NotNull(added.AddedAt);
        ResourceBalance balance = (await bot.Resources.BalancesAsync(bot.Site.Id))[added.Id];
        Assert.Equal((120m, 0m, 120m), (balance.QtyPlan, balance.QtyRequested, balance.QtyLeft));

        // A number a live position holds is nobody else's; and the struck-off one cannot come back while №12 is taken.
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, AddForm, new { @object = site, pos = "15", name = "Щебінь", unit = "т", qty = "5", price = "" });
        bot.OfficeCardAbout(Office("materials.sheet.number_taken", "15"));
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, PositionForm, new { @object = site, item = cement.ToString(CultureInfo.InvariantCulture), pos = "12", action = "restore" });
        bot.OfficeCardAbout(Office("materials.sheet.number_taken", "12"));

        // A form about another object, or a quantity that is not one, changes nothing.
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, AddForm, new { @object = "999999", pos = "40", name = "Щебінь", unit = "т", qty = "5", price = "" });
        bot.OfficeCardAbout(Office("materials.sheet.form.unreadable"));
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, AddForm, new { @object = site, pos = "40", name = "Щебінь", unit = "т", qty = "0", price = "" });
        bot.OfficeCardAbout(Office("materials.sheet.add.invalid"));
        Assert.Equal(3, (await bot.Resources.PositionsAsync(bot.Site.Id, includeRemoved: true)).Count);

        // The report: two rows under №12 — the struck-off material with its fifty bags, the new one with none.
        IReadOnlyList<IReadOnlyList<object?>> rows = await ReadAsync(bot, $"SELECT * FROM {MaterialsReportFunctions.Positions}(@objects)", bot.Site.Id);
        IReadOnlyList<IReadOnlyList<object?>> twelve = [.. rows.Where(static row => (string)row[1]! == "12")];
        Assert.Equal(2, twelve.Count);
        IReadOnlyList<object?> struck = Assert.Single(twelve, static row => (string)row[18]! == "вилучено");
        IReadOnlyList<object?> fresh = Assert.Single(twelve, static row => (string)row[18]! == string.Empty);
        Assert.Equal(("Цемент М400", 50m), ((string)struck[2]!, (decimal)struck[6]!));
        Assert.Null(struck[11]);
        Assert.Equal(("Цемент М500", 0m, 120m), ((string)fresh[2]!, (decimal)fresh[6]!, (decimal)fresh[11]!));
    }

    [DatabaseFact]
    public async Task AMaterialThatRanOutIsFlaggedOnTheForemansLineAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(AMaterialThatRanOutIsFlaggedOnTheForemansLineAsync));
        await bot.SheetAsync(bot.Site, ("12", "Цемент М400", "мішок", 200), ("15", "Пісок річковий", "т", 30));
        long cement = (await bot.Resources.FindAsync(bot.Site.Id, ["12"]))["12"].Id;
        string site = bot.Site.Id.ToString(CultureInfo.InvariantCulture);
        string Office(string key, params object?[] arguments) => bot.Platform.Texts.Resolve(key, bot.Office.Language, arguments);

        await bot.StartOperationAsync(ImportSheetFlow);
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, PositionForm, new { @object = site, item = cement.ToString(CultureInfo.InvariantCulture), pos = "12", action = "exhaust" });
        bot.OfficeCardAbout(Office("materials.sheet.exhausted", "12", "Цемент М400"));
        Assert.True((await bot.Resources.FindAsync(bot.Site.Id, ["12"]))["12"].IsExhausted);

        // The foreman still finds it; his line goes through, flagged ⛔ — on his card, in the row, on the estimator's card.
        await bot.OpenAsync();
        await bot.SendAsync(bot.Text("materials.action.new"));
        await bot.SendAsync("12 10. 15 2");
        Assert.Contains(bot.Text("materials.card.exhausted"), bot.Last, StringComparison.Ordinal);
        await bot.SendAsync(bot.Text("confirm.yes"));
        Request request = Assert.Single(await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None));
        Assert.Equal([true, false], request.Items.Select(static item => item.Exhausted));

        // The estimator's card comes through the outbox.
        await bot.DrainAsync();
        Assert.Contains(Office("materials.card.exhausted"), bot.OfficeCardAbout(request.PublicId), StringComparison.Ordinal);

        // ↩️ and it is an ordinary position again.
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, PositionForm, new { @object = site, item = cement.ToString(CultureInfo.InvariantCulture), pos = "12", action = "restore" });
        bot.OfficeCardAbout(Office("materials.sheet.restored", "12", "Цемент М400"));
        Assert.False((await bot.Resources.FindAsync(bot.Site.Id, ["12"]))["12"].IsExhausted);
    }

    [DatabaseFact]
    public async Task ThePagesOfferWhatTheStateAllowsAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ThePagesOfferWhatTheStateAllowsAsync));
        await bot.SheetAsync(bot.Site, ("12", "Цемент М400", "мішок", 200), ("15", "Пісок річковий", "т", 30));
        IReadOnlyDictionary<string, ResourceItem> positions = await bot.Resources.FindAsync(bot.Site.Id, ["12", "15"]);
        Assert.True((await bot.Resources.RemoveAsync(bot.Site.Id, positions["12"].Id, bot.Office.Id, bot.Clock.UtcNow)).IsDone);
        Assert.True((await bot.Resources.ExhaustAsync(bot.Site.Id, positions["15"].Id, bot.Office.Id, bot.Clock.UtcNow)).IsDone);
        string site = bot.Site.Id.ToString(CultureInfo.InvariantCulture);
        string Office(string key, params object?[] arguments) => bot.Platform.Texts.Resolve(key, bot.Office.Language, arguments);

        // The sheet, open for editing: both rows with their state, each leading to its form, and a way to add.
        MiniAppPage sheet = await RenderAsync(bot, "materials/sheet", ("object", site), ("edit", "1"));
        Assert.Equal(
            [("12", Office("materials.app.sheet.state.removed")), ("15", Office("materials.app.sheet.state.exhausted"))],
            sheet.Table!.Rows.Select(static row => (row[0].Text, row[3].Text)));
        Assert.Equal(2, sheet.Table.RowRoutes.Count);
        Assert.All(sheet.Table.RowRoutes, static route => Assert.StartsWith("materials/sheet/position?", route, StringComparison.Ordinal));
        Assert.Contains(sheet.Links, static link => link.Route.StartsWith("materials/sheet/add?", StringComparison.Ordinal));
        Assert.Contains("1.", sheet.Lead, StringComparison.Ordinal);

        // A struck-off position can only come back; one that ran out can come back or be struck off.
        MiniAppPage struck = await RenderAsync(bot, "materials/sheet/position", ("object", site), ("item", positions["12"].Id.ToString(CultureInfo.InvariantCulture)));
        MiniAppField action = Assert.Single(struck.Form!.Fields, static field => field.Kind == MiniAppFieldKind.Choice);
        Assert.Equal(["restore"], action.Options.Select(static option => option.Value));
        Assert.Contains(struck.Form.Fields, static field => field.Key == "item" && field.Kind == MiniAppFieldKind.Hidden);
        MiniAppPage exhausted = await RenderAsync(bot, "materials/sheet/position", ("object", site), ("item", positions["15"].Id.ToString(CultureInfo.InvariantCulture)));
        Assert.Equal(["restore", "remove"], Assert.Single(exhausted.Form!.Fields, static field => field.Kind == MiniAppFieldKind.Choice).Options.Select(static option => option.Value));

        // A position that is not this object's, and the new position's form.
        MiniAppPage gone = await RenderAsync(bot, "materials/sheet/position", ("object", site), ("item", "999999"));
        Assert.Null(gone.Form);
        MiniAppPage add = await RenderAsync(bot, "materials/sheet/add", ("object", site));
        Assert.Equal(["object", "pos", "name", "unit", "qty", "price"], add.Form!.Fields.Select(static field => field.Key));
        Assert.Equal(AddForm, add.Form.Id);
    }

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

    private static async Task<IReadOnlyList<IReadOnlyList<object?>>> ReadAsync(MaterialsHarness bot, string sql, long objectId)
    {
        await using NpgsqlConnection connection = await bot.Platform.OpenReportsAsync();
        await using NpgsqlCommand command = new(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("objects", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = new[] { objectId } });
        List<IReadOnlyList<object?>> rows = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            object?[] row = new object?[reader.FieldCount];
            for (int index = 0; index < row.Length; index++)
            {
                row[index] = reader.IsDBNull(index) ? null : reader.GetValue(index);
            }

            rows.Add(row);
        }

        return rows;
    }
}
