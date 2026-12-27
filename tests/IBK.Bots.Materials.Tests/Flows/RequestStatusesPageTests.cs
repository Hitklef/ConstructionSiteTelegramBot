using System.Globalization;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.MiniApp;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// «📋 Стан заявок» as a page (plan/15 §17, owner 2026-10-22): the requests page in its «mine» dress shows this
/// foreman's requests of the object with the day each was made and when each line is expected, a request nobody has
/// acted on opens the ❌ form, and the form's answer cancels it through the sub-menu step — the same check, the
/// same toast as the chat list. Without the app the chat list is still there.
/// </summary>
public sealed class RequestStatusesPageTests
{
    private const string CancelForm = "mt_request_cancel";

    [DatabaseFact]
    public async Task ThePageShowsThisForemansRequestsWithDatesAndOffersToCancelTheNewOnesAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ThePageShowsThisForemansRequestsWithDatesAndOffersToCancelTheNewOnesAsync));
        await bot.SheetAsync(bot.Site, ("12", "Цемент М400", "мішок", 200), ("15", "Пісок річковий", "т", 30));

        // One ordered (the office has acted: nothing to take back), one new, and one that is another foreman's.
        Request ordered = await bot.OrderedAsync("12 10");
        Request other = await bot.OrderedByOtherAsync("12 500");
        await bot.RequestAsync("15 3. 12 5");
        await bot.SendAsync(bot.Text("confirm.yes"));
        Request fresh = (await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None))[0];
        Assert.Equal(RequestStatuses.New, fresh.Status);

        // Only this foreman's, newest first, every line with its date; the new one is the only row that leads anywhere.
        MiniAppPage page = await RenderAsync(bot, "requests", ("object", Id(bot.Site.Id)), ("mine", "1"), ("cancel", "1"));
        Assert.Equal(bot.Text("materials.app.requests.mine.title"), page.Title);
        Assert.Equal(bot.Text("materials.app.requests.mine.lead", bot.Site.Name, "2", "3"), page.Lead);
        MiniAppTable table = page.Table!;
        Assert.Equal(["object", "request", "date", "name", "ordered", "delivered", "left", "expected", "status"], table.Columns.Select(static column => column.Name));
        Assert.Equal([fresh.PublicId, fresh.PublicId, ordered.PublicId], table.Rows.Select(static row => row[1].Text));
        Assert.DoesNotContain(other.PublicId, table.Rows.Select(static row => row[1].Text));
        string today = Formats.Day(bot.Today);
        Assert.All(table.Rows, row => Assert.Equal(today, row[2].Text));
        Assert.Equal(["Пісок річковий", "Цемент М400", "Цемент М400"], table.Rows.Select(static row => row[3].Text));
        Assert.Equal([bot.Text("materials.status.new"), bot.Text("materials.status.new"), bot.Text("materials.status.ordered")], table.Rows.Select(static row => row[8].Text));
        string cancelRoute = "materials/request/cancel?request=" + Id(fresh.Id);
        Assert.Equal([cancelRoute, cancelRoute, null], table.RowRoutes);
        Assert.Equal([bot.Text("materials.app.requests.cancel.note")], page.Notes);

        // Opened from the card's inline button there is no ❌ to answer with, so no row leads anywhere.
        MiniAppPage readOnly = await RenderAsync(bot, "requests", ("object", Id(bot.Site.Id)), ("mine", "1"));
        Assert.Empty(readOnly.Table!.RowRoutes);
        Assert.Empty(readOnly.Notes);

        // The ❌ page of the new request: what it asked for, the switch, the button. The ordered one, and another
        // foreman's, are answered as gone — and the estimator is not let in at all.
        MiniAppPage cancel = await RenderAsync(bot, "materials/request/cancel", ("request", Id(fresh.Id)));
        Assert.Equal(bot.Text("materials.app.cancel.lead", fresh.PublicId, today), cancel.Lead);
        Assert.Equal(CancelForm, cancel.Form!.Id);
        Assert.Equal(Id(fresh.Id), cancel.Form.Fields.Single(static field => field.Key == "request").Value);
        Assert.Equal(MiniAppFieldKind.Toggle, cancel.Form.Fields.Single(static field => field.Key == "confirm").Kind);
        Assert.Equal(["15. Пісок річковий", "12. Цемент М400"], Assert.Single(cancel.Sections).Lines.Select(static line => line.Label));
        Assert.Equal("requests?object=" + Id(bot.Site.Id) + "&mine=1&cancel=1", Assert.Single(cancel.Links).Route);
        Assert.Equal(bot.Text("materials.app.cancel.gone"), (await RenderAsync(bot, "materials/request/cancel", ("request", Id(ordered.Id)))).Empty);
        Assert.Equal(bot.Text("materials.app.cancel.gone"), (await RenderAsync(bot, "materials/request/cancel", ("request", Id(other.Id)))).Empty);
        Assert.Equal(bot.Text("materials.app.cancel.gone"), (await RenderAsync(bot, "materials/request/cancel")).Empty);
        IMiniAppPageProvider provider = Provider(bot, "materials/request/cancel");
        Assert.Equal([RoleCodes.Foreman], provider.AllowedRoles);
        Assert.False(MiniAppCatalog.Allows(provider, bot.Office));

        // Without the app the sub-menu's «📋 Стан заявок» is an ordinary button and the chat list still answers it.
        await bot.OpenAsync();
        Assert.Contains(bot.Text("materials.action.statuses"), bot.Buttons);
        Assert.Null(bot.Telegram.Sent.Last(static message => message.ChatId == MaterialsHarness.Account && message.Message.ReplyKeyboard is not null).Message.ReplyKeyboard!.WebApps.GetValueOrDefault(bot.Text("materials.action.statuses")));
        await bot.SendAsync(bot.Text("materials.action.statuses"));
        Assert.Contains(bot.Text("materials.statuses.what", bot.Site.Name), bot.Last, StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task WithTheAppTheButtonOpensThePageAndItsFormCancelsTheRequestAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(
            nameof(WithTheAppTheButtonOpensThePageAndItsFormCancelsTheRequestAsync),
            configure: static services => services.Configure<MiniAppOptions>(static options => options.BaseUrl = "https://bot.test"));
        await bot.SheetAsync(bot.Site, ("12", "Цемент М400", "мішок", 200));

        // The sub-menu: «📋 Стан заявок» opens the page of this object with the ❌ on (the engine stamps its ticket after).
        await bot.OpenAsync();
        string statuses = bot.Text("materials.action.statuses");
        Assert.Contains(statuses, bot.Buttons);
        Assert.StartsWith(
            "https://bot.test/app/requests?object=" + Id(bot.Site.Id) + "&mine=1&cancel=1&",
            bot.Telegram.Sent.Last(static message => message.ChatId == MaterialsHarness.Account && message.Message.ReplyKeyboard is not null).Message.ReplyKeyboard!.WebApps.GetValueOrDefault(statuses),
            StringComparison.Ordinal);

        // The card of a new request: its «📋 Стан заявок» is the page too, without the ❌.
        await bot.RequestAsync("12 5");
        await bot.SendAsync(bot.Text("confirm.yes"));
        Request request = Assert.Single(await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None));
        InlineButton button = Assert.Single(bot.InlineAbout(request.PublicId), inline => inline.Caption == statuses);
        Assert.Equal("https://bot.test/app/requests?object=" + Id(bot.Site.Id) + "&mine=1", button.WebAppUrl);

        // The ❌ form's answer, on the sub-menu: the switch off is not a cancellation; on, the request is taken back
        // with the toast of the chat; a second time there is nothing left to take back; a page of some other form is refused.
        await bot.OpenAsync();
        await bot.SendFormAsAsync(MaterialsHarness.Account, CancelForm, new { request = Id(request.Id), confirm = false });
        Assert.Contains(bot.Text("materials.action.cancel.unconfirmed"), bot.Last, StringComparison.Ordinal);
        Assert.Equal(RequestStatuses.New, (await bot.Service.FindAsync(request.Id, CancellationToken.None))!.Status);

        await bot.SendFormAsAsync(MaterialsHarness.Account, CancelForm, new { request = Id(request.Id), confirm = true });
        Assert.Contains(bot.Text("materials.toast.cancelled"), bot.Last, StringComparison.Ordinal);
        Assert.Equal(RequestStatuses.Cancelled, (await bot.Service.FindAsync(request.Id, CancellationToken.None))!.Status);
        Assert.Contains(statuses, bot.Buttons);

        await bot.SendFormAsAsync(MaterialsHarness.Account, CancelForm, new { request = Id(request.Id), confirm = true });
        Assert.Contains(bot.Text("materials.toast.nothing"), bot.Last, StringComparison.Ordinal);
        await bot.SendFormAsAsync(MaterialsHarness.Account, "mt_sheet_pos", new { request = Id(request.Id), confirm = true });
        Assert.Contains(bot.Text("materials.action.cancel.unreadable"), bot.Last, StringComparison.Ordinal);

        // Somebody else's request, answered through this person's chat: refused as the chat's ❌ refuses it.
        Request other = await OtherRequestAsync(bot);
        await bot.SendFormAsAsync(MaterialsHarness.Account, CancelForm, new { request = Id(other.Id), confirm = true });
        Assert.Contains(bot.Text("callback.expired"), bot.Last, StringComparison.Ordinal);
        Assert.Equal(RequestStatuses.New, (await bot.Service.FindAsync(other.Id, CancellationToken.None))!.Status);
    }

    /// <summary>A new request of the other foreman's, through the list the app offers.</summary>
    private static async Task<Request> OtherRequestAsync(MaterialsHarness bot)
    {
        IReadOnlyDictionary<string, ResourceItem> positions = await bot.Resources.FindAsync(bot.Site.Id, ["12"]);
        await bot.SendAsAsync("/start", MaterialsHarness.OtherAccount);
        await bot.SendAsAsync(bot.Platform.Texts.Resolve(MaterialsTexts.Menu, bot.Other.Language), MaterialsHarness.OtherAccount);
        await bot.SendAsAsync(bot.Platform.Texts.Resolve("materials.action.new", bot.Other.Language), MaterialsHarness.OtherAccount);
        await bot.SendFormAsAsync(MaterialsHarness.OtherAccount, "mt_request_pick", new { sheet = positions["12"].Id + ":7", off = "" });
        await bot.SendAsAsync(bot.Platform.Texts.Resolve("confirm.yes", bot.Other.Language), MaterialsHarness.OtherAccount);
        return Assert.Single(await bot.Service.OfObjectAsync(bot.Site.Id, bot.Other.Id, CancellationToken.None));
    }

    private static string Id(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static IMiniAppPageProvider Provider(MaterialsHarness bot, string route) =>
        bot.Platform.Services.GetServices<IMiniAppPageProvider>().Single(page => page.Route == route);

    private static async Task<MiniAppPage> RenderAsync(MaterialsHarness bot, string route, params (string Name, string Value)[] query)
    {
        MiniAppContext context = new(
            bot.Foreman,
            bot.Foreman.Language,
            new MiniAppQuery(query.ToDictionary(static item => item.Name, static item => item.Value, StringComparer.Ordinal)))
        {
            Bot = MaterialsHarness.Bot,
        };
        return await Provider(bot, route).RenderAsync(context, CancellationToken.None);
    }
}
