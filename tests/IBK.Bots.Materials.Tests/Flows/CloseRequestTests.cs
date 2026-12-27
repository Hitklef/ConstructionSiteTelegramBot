using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// A request closed by hand (plan/15 §10, 2026-10-07): done, with what did not come given back to the resource sheet,
/// told on «Стан заявок», and no longer offered for a delivery note.
/// </summary>
public sealed class CloseRequestTests
{
    [DatabaseFact]
    public async Task AClosedLineGivesWhatDidNotComeBackToTheSheetAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(AClosedLineGivesWhatDidNotComeBackToTheSheetAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");
        Assert.Equal(80m, await LeftAsync(bot));

        Assert.Equal(1, await bot.Service.CloseAsync(request.Id, "не потрібно", bot.Office, CancellationToken.None));

        Assert.Equal(100m, await LeftAsync(bot));
        Request closed = (await bot.Service.FindAsync(request.Id, CancellationToken.None))!;
        RequestItem line = Assert.Single(closed.Items);
        Assert.Equal((RequestStatuses.Done, "не потрібно"), (line.Status, line.CloseReason));
        Assert.Contains(bot.Text("materials.statuses.closed", "0", "20", "мішок"), bot.Service.Cards.Item(line, bot.Foreman.Language), StringComparison.Ordinal);

        // A second close has nothing to do, and says so by closing nothing.
        Assert.Equal(0, await bot.Service.CloseAsync(request.Id, "ще раз", bot.Office, CancellationToken.None));
    }

    [DatabaseFact]
    public async Task AClosedRequestIsNotOfferedForADeliveryNoteAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(AClosedRequestIsNotOfferedForADeliveryNoteAsync));
        Request kept = await bot.OrderedAsync("цемент 20 мішок");
        Request closed = await bot.OrderedAsync("пісок 3 т");
        await bot.Service.CloseAsync(closed.Id, "не приїде", bot.Office, CancellationToken.None);

        await bot.InvoiceAsync();

        Assert.Contains(bot.Buttons, caption => caption.StartsWith(kept.PublicId, StringComparison.Ordinal));
        Assert.DoesNotContain(bot.Buttons, caption => caption.StartsWith(closed.PublicId, StringComparison.Ordinal));
    }

    /// <summary>Only what was approved can be closed: a request still waiting for its date is decided, not closed.</summary>
    [DatabaseFact]
    public async Task ARequestWaitingForItsDateCannotBeClosedAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ARequestWaitingForItsDateCannotBeClosedAsync));
        await bot.RequestAsync("цемент 20 мішок");
        await bot.SendAsync(bot.Text("confirm.yes"));
        Request waiting = Assert.Single(await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None));

        Assert.Empty(await bot.Service.ClosableAsync(bot.Site.Id, CancellationToken.None));
        Assert.Equal(0, await bot.Service.CloseAsync(waiting.Id, "не потрібно", bot.Office, CancellationToken.None));
    }

    private static async Task<decimal> LeftAsync(MaterialsHarness bot) =>
        (decimal)(await bot.ScalarAsync("SELECT qty_left FROM materials.v_resource_balance WHERE pos_no = '1'"))!;
}
