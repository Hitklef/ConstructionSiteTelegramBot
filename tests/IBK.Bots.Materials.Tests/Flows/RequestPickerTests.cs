using System.Globalization;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.MiniApp;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// «Нова заявка» as a list (plan/15 §16, owner 2026-10-22): the page carries every position with what this foreman
/// already asked for and the estimator's «закінчився», offers what he picks most often, and its answer becomes the
/// card; where the app is published the step takes the list and not a message, and where it is not, the message
/// still works as it always did.
/// </summary>
public sealed class RequestPickerTests
{
    private const string PickForm = "mt_request_pick";

    [DatabaseFact]
    public async Task ThePageShowsThePositionsWithWhatTheForemanOrderedAndHisFrequentOnesAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ThePageShowsThePositionsWithWhatTheForemanOrderedAndHisFrequentOnesAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 200), ("2", "Пісок річковий", "т", 30), ("3", "Арматура 12", "м", 400), ("4", "Цвяхи", "кг", 50));
        IReadOnlyDictionary<string, ResourceItem> positions = await bot.Resources.FindAsync(bot.Site.Id, ["1", "2", "3", "4"]);
        Assert.True((await bot.Resources.ExhaustAsync(bot.Site.Id, positions["4"].Id, bot.Office.Id, bot.Clock.UtcNow)).IsDone);

        // Three requests of this foreman: sand every time, cement twice; another foreman's cement is not his.
        await bot.OrderedAsync("1 40. 2 5");
        await bot.OrderedAsync("2 3. 3 100");
        await bot.OrderedAsync("1 10. 2 2");
        await bot.OrderedByOtherAsync("1 500");

        // The foreman's page: the estimator and the administrator are not let in by the shell at all.
        IMiniAppPageProvider provider = Provider(bot);
        Assert.Equal([RoleCodes.Foreman], provider.AllowedRoles);
        Assert.True(MiniAppCatalog.Allows(provider, bot.Foreman));
        Assert.False(MiniAppCatalog.Allows(provider, bot.Office));

        MiniAppPage page = await RenderAsync(bot, ("object", bot.Site.Id.ToString(CultureInfo.InvariantCulture)));
        MiniAppPicker picker = page.Picker!;
        Assert.Equal(PickForm, picker.Id);
        Assert.Equal(RequestDraft.MaximumLines, picker.MaximumLines);
        Assert.Equal(["1", "2", "3", "4"], picker.Items.Select(static item => item.Number));
        Assert.Equal(["Цемент М500", "Пісок річковий", "Арматура 12", "Цвяхи"], picker.Items.Select(static item => item.Name));

        // Pieces step by one, measured things by a tenth; the foreman's own totals; the one that ran out is marked, not hidden.
        Assert.Equal([1m, 0.1m, 0.1m, 0.1m], picker.Items.Select(static item => item.Step));
        Assert.Equal([50m, 10m, 100m, 0m], picker.Items.Select(static item => item.Ordered));
        Assert.Equal([false, false, false, true], picker.Items.Select(static item => item.Exhausted));

        // The chips: sand (three times) before cement (twice) before armature (once); nails never.
        string Key(string number) => positions[number].Id.ToString(CultureInfo.InvariantCulture);
        Assert.Equal([Key("2"), Key("1"), Key("3")], picker.Frequent);
        Assert.Contains(bot.Site.Name, page.Lead, StringComparison.Ordinal);

        // Nothing picked yet: every counter at zero, no written lines. An object the foreman is not on, or none at all: nothing to pick from.
        Assert.All(picker.Items, static item => Assert.Equal(0m, item.Quantity));
        Assert.Empty(picker.OffLines);
        Assert.Null((await RenderAsync(bot, ("object", "999999"))).Picker);
        Assert.Null((await RenderAsync(bot)).Picker);
    }

    [DatabaseFact]
    public async Task WithTheAppTheStepTakesTheListAndNotAMessageAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(
            nameof(WithTheAppTheStepTakesTheListAndNotAMessageAsync),
            configure: static services => services.Configure<MiniAppOptions>(static options => options.BaseUrl = "https://bot.test"));
        await bot.SheetAsync(bot.Site, ("12", "Цемент М400", "мішок", 200), ("15", "Пісок річковий", "т", 30));
        IReadOnlyDictionary<string, ResourceItem> positions = await bot.Resources.FindAsync(bot.Site.Id, ["12", "15"]);
        Assert.True((await bot.Resources.ExhaustAsync(bot.Site.Id, positions["15"].Id, bot.Office.Id, bot.Clock.UtcNow)).IsDone);

        await bot.OpenAsync();
        await bot.SendAsync(bot.Text("materials.action.new"));

        // The step offers the list and nothing else; a message typed by hand is answered with the button.
        Assert.Equal([bot.Text("materials.items.pick_button")], bot.Buttons.Where(caption => !caption.StartsWith("◀️", StringComparison.Ordinal) && !caption.StartsWith("🏠", StringComparison.Ordinal)));
        Assert.StartsWith("https://bot.test/app/materials/request/new?object=", bot.Telegram.Sent.Last(static message => message.ChatId == MaterialsHarness.Account && message.Message.ReplyKeyboard is not null).Message.ReplyKeyboard!.WebApps.GetValueOrDefault(bot.Text("materials.items.pick_button")), StringComparison.Ordinal);
        await bot.SendAsync("12 50. 15 200");
        Assert.Contains(bot.Text("materials.items.use_list"), bot.Last, StringComparison.Ordinal);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM materials.requests"));

        // The list's answer: two positions of the sheet, one the sheet does not have, and an id that is nobody's.
        await bot.SendFormAsAsync(
            MaterialsHarness.Account,
            PickForm,
            new { sheet = $"{positions["12"].Id}:50;{positions["15"].Id}:1.5;999999:4", off = "скотч армований 10 шт\nфарба фасадна 1,5 л" });
        Assert.Contains(bot.Text("confirm.what"), bot.Last, StringComparison.Ordinal);
        Assert.Contains("Цемент М400", bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.card.exhausted"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.card.off_sheet"), bot.Last, StringComparison.Ordinal);

        // Back to the list from the card (✏️): it opens with what was picked — the counters and the written lines.
        MiniAppPicker again = (await RenderAsync(bot, ("object", bot.Site.Id.ToString(CultureInfo.InvariantCulture)))).Picker!;
        Assert.Equal([50m, 1.5m], again.Items.Select(static item => item.Quantity));
        Assert.Equal([("Скотч армований", 10m, "шт"), ("Фарба фасадна", 1.5m, "л")], again.OffLines.Select(static line => (line.Name, line.Quantity, line.Unit)));

        await bot.SendAsync(bot.Text("confirm.yes"));
        Request request = Assert.Single(await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None));
        Assert.Equal(4, request.Items.Count);
        Assert.Equal([("12", 50m, "мішок"), ("15", 1.5m, "т"), (null, 10m, "шт"), (null, 1.5m, "л")], request.Items.Select(static item => (item.PosNo, item.QtyOrdered, item.Unit)));
        Assert.Equal(["Цемент М400", "Пісок річковий", "Скотч армований", "Фарба фасадна"], request.Items.Select(static item => item.Name));
        Assert.Equal([false, true, false, false], request.Items.Select(static item => item.Exhausted));
        Assert.Equal("12 50. 15 1,5. скотч армований 10 шт. фарба фасадна 1,5 л", request.RawText);

        // A quantity that is not one, said on the step; an answer from some other page, refused.
        await bot.OpenAsync();
        await bot.SendAsync(bot.Text("materials.action.new"));
        await bot.SendFormAsAsync(MaterialsHarness.Account, PickForm, new { sheet = $"{positions["12"].Id}:abc", off = "" });
        Assert.Contains(bot.Text("materials.items.bad_qty", "Цемент М400"), bot.Last, StringComparison.Ordinal);
        await bot.SendFormAsAsync(MaterialsHarness.Account, "mt_sheet_add", new { sheet = "1:1", off = "" });
        Assert.Contains(bot.Text("materials.items.pick.unreadable"), bot.Last, StringComparison.Ordinal);
    }

    private static IMiniAppPageProvider Provider(MaterialsHarness bot) =>
        bot.Platform.Services.GetServices<IMiniAppPageProvider>().Single(static page => page.Route == "materials/request/new");

    private static async Task<MiniAppPage> RenderAsync(MaterialsHarness bot, params (string Name, string Value)[] query)
    {
        IMiniAppPageProvider provider = Provider(bot);
        MiniAppContext context = new(
            bot.Foreman,
            bot.Foreman.Language,
            new MiniAppQuery(query.ToDictionary(static item => item.Name, static item => item.Value, StringComparer.Ordinal)))
        {
            Bot = MaterialsHarness.Bot,
        };
        return await provider.RenderAsync(context, CancellationToken.None);
    }
}
