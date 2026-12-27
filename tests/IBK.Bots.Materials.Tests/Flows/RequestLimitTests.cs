using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Localization;
using IBK.Bots.Materials.Infrastructure.Flows;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// The limit of one request per object (plan/15 §12, decided by the owner 2026-10-07): a request whose sum at the
/// sheet's prices is over the object's limit reaches the estimator with «⚠️ Перевищено ліміт заявки…» as the card's
/// first line; the foreman is not told, and nothing is blocked.
/// </summary>
public sealed class RequestLimitTests
{
    [DatabaseFact]
    public async Task ARequestOverTheObjectsLimitIsMarkedForTheEstimatorOnlyAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ARequestOverTheObjectsLimitIsMarkedForTheEstimatorOnlyAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100m, 215_50L), ("2", "Пісок річковий", "т", 50m, 350_00L));
        await LimitAsync(bot, bot.Site.Id, 5_000_00);

        // 20 × 215,50 + 3 × 350,00 = 5 360,00 over a limit of 5 000,00; the tape has no price and does not count.
        await bot.RequestAsync("1 20. 2 3. скотч 10 шт");
        Assert.DoesNotContain(Over(bot), bot.Last, StringComparison.Ordinal);
        await bot.SendAsync(bot.Text("confirm.yes"));
        await bot.DrainAsync();

        string card = bot.OfficeCardAbout("SON-00001");
        string mark = bot.Text("materials.approval.over_limit", Formats.Money(5_360_00, "uk"), Formats.Money(5_000_00, "uk"));
        Assert.Contains(mark, card, StringComparison.Ordinal);
        Assert.True(card.IndexOf(mark, StringComparison.Ordinal) < card.IndexOf("Цемент М500", StringComparison.Ordinal), card);

        // The foreman reads nothing about it, now or later.
        bot.Clock.Advance(TimeSpan.FromMinutes(2));
        await bot.DrainAsync();
        Assert.DoesNotContain(bot.Messages, message => message.Contains(Formats.Money(5_000_00, "uk"), StringComparison.Ordinal));
        Assert.DoesNotContain(bot.Messages, message => message.Contains("ліміт", StringComparison.OrdinalIgnoreCase));
    }

    [DatabaseFact]
    public async Task TheLimitItselfNoLimitAndUnpricedLinesLeaveTheCardUnmarkedAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheLimitItselfNoLimitAndUnpricedLinesLeaveTheCardUnmarkedAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100m, 215_50L));
        string over = Over(bot);

        // Exactly the limit is not over it.
        await LimitAsync(bot, bot.Site.Id, 20 * 215_50);
        await RequestedAsync(bot, "1 20");
        Assert.DoesNotContain(over, bot.OfficeCardAbout("SON-00001"), StringComparison.Ordinal);

        // A kopeck less, and the same request is over it.
        await LimitAsync(bot, bot.Site.Id, (20 * 215_50) - 1);
        await RequestedAsync(bot, "1 20");
        Assert.Contains(over, bot.OfficeCardAbout("SON-00002"), StringComparison.Ordinal);

        // No limit.
        await LimitAsync(bot, bot.Site.Id, 0);
        await RequestedAsync(bot, "1 90");
        Assert.DoesNotContain(over, bot.OfficeCardAbout("SON-00003"), StringComparison.Ordinal);

        // Lines off the sheet have no price: a limit of one hryvnia is not over a request of tape alone.
        await LimitAsync(bot, bot.Site.Id, 1_00);
        await RequestedAsync(bot, "скотч 10 шт");
        Assert.DoesNotContain(over, bot.OfficeCardAbout("SON-00004"), StringComparison.Ordinal);
    }

    /// <summary>The mark without its sums: «⚠️ Перевищено ліміт заявки».</summary>
    private static string Over(MaterialsHarness bot) => bot.Text("materials.approval.over_limit", "{0}", "{1}").Split(':')[0];

    private static async Task RequestedAsync(MaterialsHarness bot, string text)
    {
        await bot.RequestAsync(text);
        await bot.SendAsync(bot.Text("confirm.yes"));
        await bot.DrainAsync();
    }

    private static async Task LimitAsync(MaterialsHarness bot, long objectId, long kopecks)
    {
        Assert.True((await bot.Platform.SettingsAdministration.SetOverrideAsync(
            RequestService.LimitSetting,
            SettingScopes.ObjectScope,
            objectId,
            kopecks.ToString(System.Globalization.CultureInfo.InvariantCulture),
            actorUserId: null)).IsSuccess);
        await bot.ReloadAsync();
    }
}
