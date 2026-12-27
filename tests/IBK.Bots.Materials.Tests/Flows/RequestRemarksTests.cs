using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Localization;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Infrastructure.Callbacks;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// The remarks on the request cards (plan/15 §11, 2026-10-07): the position and its price
/// on the foreman's card, the sum on the estimator's, one name for the role, the next step one tap away, ❌'s hint only
/// where there is a ❌, and «🔁 Повторити останню».
/// </summary>
public sealed class RequestRemarksTests
{
    [DatabaseFact]
    public async Task TheCardNamesThePositionAndItsPriceWhileTheSettingSaysSoAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheCardNamesThePositionAndItsPriceWhileTheSettingSaysSoAsync));
        await bot.SheetAsync(bot.Site, ("12", "Цемент ПЦ І-500", "мішок", 320m, 215_50L));

        await bot.RequestAsync("12 50. скотч армований 10 шт");

        string card = bot.Last;
        Assert.Contains(bot.Text("materials.card.position", "1", bot.Text("materials.card.pos", "12", "Цемент ПЦ І-500"), "50", "мішок" + bot.Text("materials.card.price", Formats.Money(215_50, "uk"))), card, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.card.left", "320"), card, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.card.position", "2", "Скотч армований", "10", "шт"), card, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.card.off_sheet"), card, StringComparison.Ordinal);
        await bot.SendAsync(bot.Text("confirm.yes"));

        // With the setting off the position still has its number, and no price.
        await bot.Platform.SettingsAdministration.SetGlobalAsync("materials.foreman_sees_prices", "false", actorUserId: null);
        await bot.ReloadAsync();
        await bot.RequestAsync("12 50");
        Assert.Contains(bot.Text("materials.card.pos", "12", "Цемент ПЦ І-500") + " — 50 мішок", bot.Last, StringComparison.Ordinal);
        Assert.DoesNotContain(Formats.Money(215_50, "uk"), bot.Last, StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task TheEstimatorsCardCarriesTheSumAtTheSheetsPricesAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheEstimatorsCardCarriesTheSumAtTheSheetsPricesAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100m, 215_50L), ("2", "Пісок річковий", "т", 50m, 350_00L));

        await bot.RequestAsync("1 20. 2 3. скотч 10 шт");
        await bot.SendAsync(bot.Text("confirm.yes"));
        await bot.DrainAsync();

        long sum = (20 * 215_50) + (3 * 350_00);
        string card = bot.OfficeCardAbout("SON-00001");
        Assert.Contains(
            bot.Text("materials.approval.total", Formats.Money(sum, "uk")) + bot.Text("materials.approval.total.off", "1"),
            card,
            StringComparison.Ordinal);
    }

    /// <summary>The role is «кошторисник» wherever a person reads about it (plan/15 §11 item 3).</summary>
    [DatabaseFact]
    public async Task TheForemanReadsWhoHasItByTheRolesNameAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheForemanReadsWhoHasItByTheRolesNameAsync));

        await bot.RequestAsync("цемент 20 мішок");
        await bot.SendAsync(bot.Text("confirm.yes"));

        Assert.Contains("передано кошториснику", bot.Card, StringComparison.Ordinal);
        Assert.Equal("Кошторисник", bot.Platform.Texts.Resolve("module.office.name", "uk"));
        Assert.Equal("сметчику", bot.Platform.Texts.Resolve("materials.result.created", "ru", "X").Split(' ')[^1]);
        Assert.Contains("estimator", bot.Platform.Texts.Resolve("materials.result.created", "en", "X"), StringComparison.Ordinal);
    }

    /// <summary>
    /// After «передано кошториснику» the next step is one tap (plan/15 §11 item 7): ➕ Ще заявка opens the items step on
    /// the same object, 📋 Стан заявок the list.
    /// </summary>
    [DatabaseFact]
    public async Task TheNextRequestOrTheListIsOneTapAfterTheResultAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheNextRequestOrTheListIsOneTapAfterTheResultAsync), sites: 2);
        await bot.RequestAsync("цемент 20 мішок", bot.Sites[1].Name);
        await bot.SendAsync(bot.Text("confirm.yes"));

        Assert.Contains(bot.Inline, button => button.CallbackData == MaterialsCallbacks.More(bot.Sites[1].Id) && button.Caption == bot.Text("materials.result.more"));
        Assert.Contains(bot.Inline, button => button.CallbackData == MaterialsCallbacks.Statuses(bot.Sites[1].Id));

        Assert.Null(await bot.TapAsync(MaterialsCallbacks.More(bot.Sites[1].Id)));
        Assert.Contains(bot.Text("materials.items"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Sites[1].Name, bot.Last, StringComparison.Ordinal);
        await bot.SendAsync("пісок 3 т");
        await bot.SendAsync(bot.Text("confirm.yes"));
        Assert.Equal(2, (await bot.Service.OfObjectAsync(bot.Sites[1].Id, bot.Foreman.Id, CancellationToken.None)).Count);

        Assert.Null(await bot.TapAsync(MaterialsCallbacks.Statuses(bot.Sites[1].Id)));
        Assert.Contains(bot.Text("materials.statuses.what", bot.Sites[1].Name), bot.Last, StringComparison.Ordinal);

        // An object that is not the person's is not preset: a forged button lands on his own object, never on that one.
        Assert.Null(await bot.TapAsAsync(MaterialsCallbacks.More(bot.Sites[1].Id), MaterialsHarness.OtherAccount));
        Assert.DoesNotContain(bot.Sites[1].Name, bot.MessagesTo(MaterialsHarness.OtherAccount)[^1], StringComparison.Ordinal);
    }

    /// <summary>«❌ — скасувати заявку…» only where a request on the screen still has its ❌ (plan/15 §11 item 6).</summary>
    [DatabaseFact]
    public async Task TheCancelHintIsShownOnlyWithSomethingToCancelAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheCancelHintIsShownOnlyWithSomethingToCancelAsync));
        await bot.OrderedAsync("цемент 20 мішок");

        await bot.OpenAsync();
        await bot.SendAsync(bot.Text("materials.action.statuses"));
        Assert.DoesNotContain(bot.Text("materials.statuses.next"), bot.Last, StringComparison.Ordinal);

        await bot.RequestAsync("пісок 3 т");
        await bot.SendAsync(bot.Text("confirm.yes"));
        await bot.OpenAsync();
        await bot.SendAsync(bot.Text("materials.action.statuses"));
        Assert.Contains(bot.Text("materials.statuses.next"), bot.Last, StringComparison.Ordinal);
    }

    /// <summary>
    /// «🔁 Повторити останню» (plan/15 §11 item 8): the card filled with the last request's lines — quantities as then,
    /// names, prices and balances as now; a position that has left the sheet comes back 🔴 — and ✅ makes it a request.
    /// </summary>
    [DatabaseFact]
    public async Task TheLastRequestCanBeAskedAgainAsTheSheetIsNowAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheLastRequestCanBeAskedAgainAsTheSheetIsNowAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100m, 215_50L), ("2", "Пісок річковий", "т", 50m, 350_00L));

        await bot.OpenAsync();
        Assert.DoesNotContain(bot.Text("materials.action.repeat"), bot.Buttons);

        await bot.RequestAsync("1 20. 2 3. скотч 10 шт");
        await bot.SendAsync(bot.Text("confirm.yes"));

        // A new version of the sheet: the cement is renamed, the sand is gone.
        await bot.SheetAsync(bot.Site, ("1", "Цемент ПЦ І-500", "мішок", 100m, 230_00L));

        await bot.OpenAsync();
        Assert.Contains(bot.Text("materials.action.repeat"), bot.Buttons);
        await bot.SendAsync(bot.Text("materials.action.repeat"));

        string card = bot.Last;
        Assert.Contains(bot.Text("confirm.what"), card, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.card.pos", "1", "Цемент ПЦ І-500") + " — 20 мішок" + bot.Text("materials.card.price", Formats.Money(230_00, "uk")), card, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.card.position", "2", "Пісок річковий", "3", "т") + "  " + bot.Text("materials.card.off_sheet"), card, StringComparison.Ordinal);
        Assert.Contains("Скотч", card, StringComparison.Ordinal);

        await bot.SendAsync(bot.Text("confirm.yes"));
        IReadOnlyList<Request> requests = await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None);
        Assert.Equal(2, requests.Count);
        Request again = requests[0];
        Assert.Equal(["Цемент ПЦ І-500", "Пісок річковий", "Скотч"], again.Items.Select(static item => item.Name));
        Assert.Equal([20m, 3m, 10m], again.Items.Select(static item => item.QtyOrdered));
        Assert.Equal([false, true, true], again.Items.Select(static item => item.OffSheet));
        Assert.Equal(2, (await bot.Approvals.PendingForRoleAsync(RoleCodes.Office)).Count(static approval => approval.Kind == ApprovalKinds.RequestApproval));
    }
}
