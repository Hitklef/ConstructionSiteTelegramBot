using System.Globalization;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.MiniApp;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Callbacks;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// The delivery told on a form (plan/16 §11, owner 2026-10-27): «Як передати?» offers the page where the app is
/// published; the page shows the request's lines with what arrived so far; its answer is posted on its own when
/// every line is the request's, priced and within what is owed — the office told, with ↩️ to take it back — and
/// handed to the estimator otherwise, with every line filled in. Without the app the chat goes straight to the
/// photographs as it always did.
/// </summary>
public sealed class DeliveryFormTests
{
    private const string Form = "mt_delivery_pick";

    [DatabaseFact]
    public async Task ARequestsLinesWithinWhatIsOwedArePostedOnTheirOwnAndCanBeTakenBackAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(
            nameof(ARequestsLinesWithinWhatIsOwedArePostedOnTheirOwnAndCanBeTakenBackAsync),
            configure: static services => services.Configure<MiniAppOptions>(static options => options.BaseUrl = "https://bot.test"));
        await bot.SheetAsync(bot.Site, ("12", "Цемент М400", "мішок", 200, 180_00), ("15", "Пісок річковий", "т", 30, 900_00));
        Request request = await bot.OrderedAsync("12 10. 15 3");
        RequestItem cement = request.Items.Single(static item => item.PosNo == "12");
        RequestItem sand = request.Items.Single(static item => item.PosNo == "15");

        // «Як передати?»: the photo, or the page of this request; «✍️ Без документа» is not offered with the app.
        await bot.InvoiceAsync();
        Assert.DoesNotContain(bot.Text("materials.invoice.request.words"), bot.Buttons);
        await bot.SendAsync(bot.Buttons.First(caption => caption.Contains(request.PublicId, StringComparison.Ordinal)));
        Assert.Contains(bot.Text("materials.invoice.way", request.PublicId), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.invoice.way.photo"), bot.Buttons);
        string form = bot.Text("materials.invoice.way.form");
        Assert.StartsWith(
            $"https://bot.test/app/materials/delivery/new?object={Id(bot.Site.Id)}&request={Id(request.Id)}&",
            bot.Telegram.Sent.Last(static message => message.ChatId == MaterialsHarness.Account && message.Message.ReplyKeyboard is not null).Message.ReplyKeyboard!.WebApps.GetValueOrDefault(form),
            StringComparison.Ordinal);

        // The page: the request's lines with what arrived so far, the units, the money and the «замість» choice.
        MiniAppPage page = await RenderAsync(bot, ("object", Id(bot.Site.Id)), ("request", Id(request.Id)));
        MiniAppPicker picker = page.Picker!;
        Assert.Equal(Form, picker.Id);
        Assert.Equal([Id(cement.Id), Id(sand.Id)], picker.Items.Select(static item => item.Key));
        Assert.Equal([("12", "Цемент М400", 10m, 0m), ("15", "Пісок річковий", 3m, 0m)], picker.Items.Select(static item => (item.Number, item.Name, item.Ordered, item.Delivered ?? -1)));
        Assert.True(picker.TakesMoney);
        Assert.True(picker.TakesInstead);
        Assert.Equal(RequestText.PickerUnits, picker.Units);
        Assert.Contains(request.PublicId, page.Lead, StringComparison.Ordinal);
        Assert.Equal([RoleCodes.Foreman], Provider(bot).AllowedRoles);
        Assert.False(MiniAppCatalog.Allows(Provider(bot), bot.Office));
        Assert.Equal(bot.Text("materials.app.deliver.request_gone"), (await RenderAsync(bot, ("object", Id(bot.Site.Id)), ("request", "999999"))).Empty);

        // The answer: both lines, within what is owed → posted at once at the plan prices; nobody asked.
        int heard = bot.Messages.Count;
        await bot.SendFormAsAsync(MaterialsHarness.Account, Form, new { sheet = $"{Id(cement.Id)}:10;{Id(sand.Id)}:1.5", off = "" });
        await bot.DrainAsync();
        Delivery delivery = Assert.Single(await bot.DeliveryStore.OfObjectAsync(bot.Site.Id, null, 10));
        Assert.Equal(DeliveryStatuses.Posted, delivery.Status);
        Assert.Equal(DeliverySources.Form, delivery.Source);
        Assert.Equal(request.Id, delivery.RequestId);
        Assert.Equal([("Цемент М400", 10m, 180_00L, PriceSources.Plan, DeliveryLineStatuses.Posted), ("Пісок річковий", 1.5m, 900_00L, PriceSources.Plan, DeliveryLineStatuses.Posted)], delivery.Lines.Select(static line => (line.NameInDoc, line.Qty, line.PriceKop ?? 0, line.PriceSource, line.Status)));
        Assert.Equal([cement.Id, sand.Id], delivery.Lines.Select(static line => line.RequestItemId));
        Assert.Equal(1800_00L + 1350_00L, delivery.RowsTotalKop);
        Assert.Equal(10m, await bot.DeliveredAsync(cement.Id));
        Assert.Equal(1.5m, await bot.DeliveredAsync(sand.Id));
        Assert.Empty(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));

        // The foreman hears it once the coalescing window has passed: the posting, and that the prices are the plan's.
        bot.Clock.Advance(TimeSpan.FromMinutes(2));
        await bot.DrainAsync();
        string posted = Assert.Single(bot.Messages.Skip(heard), message => message.Contains("✔️", StringComparison.Ordinal) && message.Contains(delivery.PublicId, StringComparison.Ordinal));
        Assert.Contains(bot.Text("materials.form.plan_prices"), posted, StringComparison.Ordinal);
        Assert.Contains("10 із 10", posted, StringComparison.Ordinal);

        // The estimator's card: posted automatically, the lines at plan prices, who sent it — and ↩️ under it.
        string card = bot.OfficeCardAbout(delivery.PublicId);
        Assert.Contains(bot.Text("materials.form.office.what", delivery.PublicId, request.PublicId, bot.Site.Name), card, StringComparison.Ordinal);
        Assert.Contains("Цемент М400", card, StringComparison.Ordinal);
        Assert.Contains(bot.Foreman.FullName, card, StringComparison.Ordinal);
        InlineButton reverse = Assert.Single(bot.OfficeInlineAbout(delivery.PublicId));
        Assert.Equal(MaterialsCallbacks.Reverse(delivery.Id), reverse.CallbackData);

        // ↩️: the foreman may not; the estimator may — the lines count for nothing, the request lines open again.
        Assert.Equal(bot.Text("callback.expired"), await bot.TapAsync(reverse.CallbackData));
        Assert.Equal(bot.Text("materials.form.reverse.done", delivery.PublicId), await bot.TapAsAsync(reverse.CallbackData, MaterialsHarness.OfficeAccount));
        await bot.DrainAsync();
        Delivery reversed = (await bot.Deliveries.FindAsync(delivery.Id, CancellationToken.None))!;
        Assert.Equal(DeliveryStatuses.Reversed, reversed.Status);
        Assert.NotNull(reversed.ReversedAt);
        Assert.All(reversed.Lines, static line => Assert.Equal(DeliveryLineStatuses.Reversed, line.Status));
        Assert.Equal(0m, await bot.DeliveredAsync(cement.Id));
        Assert.Equal(RequestStatuses.Ordered, (await bot.Service.FindAsync(request.Id, CancellationToken.None))!.Status);
        bot.Clock.Advance(TimeSpan.FromMinutes(2));
        await bot.DrainAsync();
        Assert.Contains(bot.Messages, message => message.Contains(bot.Text("materials.notify.reversed", delivery.PublicId, bot.Office.FullName), StringComparison.Ordinal));
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM materials.deliveries WHERE status = 'reversed' AND reversed_by IS NOT NULL AND reverse_reason IS NOT NULL"));
        Assert.Equal(bot.Text("materials.form.reverse.not_posted", bot.Text("materials.delivery.at.reversed")), await bot.TapAsAsync(reverse.CallbackData, MaterialsHarness.OfficeAccount));

        // The receipts report keeps the reversed lines, says so, and names the price's source.
        Assert.Equal(2, await bot.CountAsync("SELECT count(*) FROM reports.materials_receipts(NULL) WHERE line_status = 'Сторновано' AND price_source = 'планова'"));
    }

    [DatabaseFact]
    public async Task AnythingElseGoesToTheEstimatorWithEveryLineFilledInAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(
            nameof(AnythingElseGoesToTheEstimatorWithEveryLineFilledInAsync),
            configure: static services => services.Configure<MiniAppOptions>(static options => options.BaseUrl = "https://bot.test"));
        bot.Model.Enabled = false;
        await bot.SheetAsync(bot.Site, ("12", "Цемент М400", "мішок", 200, 180_00), ("15", "Пісок річковий", "т", 30, 900_00), ("20", "Дошка 50", "м³", 10, 0));
        Request request = await bot.OrderedAsync("12 10. 20 2. 15 1");
        RequestItem cement = request.Items.Single(static item => item.PosNo == "12");
        RequestItem board = request.Items.Single(static item => item.PosNo == "20");
        RequestItem sand = request.Items.Single(static item => item.PosNo == "15");

        // More than is owed, a replacement, something nobody ordered, and a line without a plan price: the estimator's.
        await bot.InvoiceAsync();
        await bot.SendAsync(bot.Buttons.First(caption => caption.Contains(request.PublicId, StringComparison.Ordinal)));
        await bot.SendFormAsAsync(
            MaterialsHarness.Account,
            Form,
            new { sheet = $"{Id(cement.Id)}:12;{Id(board.Id)}:2", off = $"Пісок карʼєрний 1 т\t95000\t{Id(sand.Id)}\nПлівка поліетиленова 2 рул\t124000\t\nСкотч 3 шт\t\t" });
        await bot.DrainAsync();
        Delivery delivery = Assert.Single(await bot.DeliveryStore.OfObjectAsync(bot.Site.Id, null, 10));
        Assert.Equal(DeliveryStatuses.AwaitingOffice, delivery.Status);
        Approval review = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        Assert.Equal(ApprovalKinds.InvoiceReview, review.Kind);
        Assert.Equal(delivery.Id, review.SubjectId);

        DeliveryLine over = delivery.Lines.Single(static line => line.NameInDoc == "Цемент М400");
        Assert.Equal((2m, cement.Id, MatchKinds.Manual, DeliveryLineStatuses.Pending, PriceSources.Plan), (over.SurplusQty ?? 0, over.RequestItemId, over.MatchKind, over.Status, over.PriceSource));
        DeliveryLine unpriced = delivery.Lines.Single(static line => line.NameInDoc == "Дошка 50");
        Assert.Null(unpriced.PriceKop);
        Assert.Null(unpriced.PriceSource);
        DeliveryLine instead = delivery.Lines.Single(static line => line.NameInDoc == "Пісок карʼєрний");
        Assert.Equal((sand.Id, MatchKinds.Substitution, true, 950_00L, 950_00L, PriceSources.Foreman, 0m), (instead.RequestItemId, instead.MatchKind, instead.IsSubstitution, instead.PriceKop ?? 0, instead.SumKop ?? 0, instead.PriceSource, instead.SurplusQty ?? 0));
        Assert.Contains(bot.Text("materials.match.form_instead", "Пісок річковий"), instead.Note, StringComparison.Ordinal);
        DeliveryLine film = delivery.Lines.Single(static line => line.NameInDoc == "Плівка поліетиленова");
        Assert.Equal((DeliveryLineStatuses.Question, 1240_00L), (film.Status, film.SumKop ?? 0));
        DeliveryLine tape = delivery.Lines.Single(static line => line.NameInDoc == "Скотч");
        Assert.Equal((DeliveryLineStatuses.Question, "шт"), (tape.Status, tape.Unit));
        Assert.Null(tape.PriceKop);
        Assert.Equal(0m, await bot.DeliveredAsync(cement.Id));

        // The foreman's acknowledgement says it is with the estimator; the estimator's card shows the replacement for what it is.
        Assert.Contains(bot.Text("materials.delivery.sent.form", delivery.PublicId), bot.Last, StringComparison.Ordinal);
        string card = bot.OfficeCardAbout(delivery.PublicId);
        Assert.Contains(bot.Text("materials.line.substitution", "Пісок карʼєрний", "1 т", "Пісок річковий"), card, StringComparison.Ordinal);

        // What the step refuses on its own: an answer of some other form; a line nobody's; nothing at all.
        await bot.InvoiceAsync();
        await bot.SendAsync(bot.Buttons.First(caption => caption.Contains(request.PublicId, StringComparison.Ordinal)));
        await bot.SendFormAsAsync(MaterialsHarness.Account, "mt_request_pick", new { sheet = $"{Id(cement.Id)}:1", off = "" });
        Assert.Contains(bot.Text("materials.invoice.way.unreadable"), bot.Last, StringComparison.Ordinal);
        await bot.SendFormAsAsync(MaterialsHarness.Account, Form, new { sheet = "999999:1", off = "" });
        Assert.Contains(bot.Text("materials.form.line_gone"), bot.Last, StringComparison.Ordinal);
        await bot.SendFormAsAsync(MaterialsHarness.Account, Form, new { sheet = "", off = "" });
        Assert.Contains(bot.Text("materials.form.empty"), bot.Last, StringComparison.Ordinal);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM materials.deliveries"));
    }

    [DatabaseFact]
    public async Task WithoutTheAppTheChatGoesStraightToThePhotographsAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(WithoutTheAppTheChatGoesStraightToThePhotographsAsync));
        await bot.SheetAsync(bot.Site, ("12", "Цемент М400", "мішок", 200));
        Request request = await bot.OrderedAsync("12 10");

        await bot.InvoiceAsync();
        Assert.Contains(bot.Text("materials.invoice.request.words"), bot.Buttons);
        await bot.SendAsync(bot.Buttons.First(caption => caption.Contains(request.PublicId, StringComparison.Ordinal)));
        Assert.Contains(bot.Text("materials.invoice.photo"), bot.Last, StringComparison.Ordinal);
        Assert.DoesNotContain(bot.Text("materials.invoice.way.photo"), bot.Buttons);
    }

    private static string Id(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static IMiniAppPageProvider Provider(MaterialsHarness bot) =>
        bot.Platform.Services.GetServices<IMiniAppPageProvider>().Single(static page => page.Route == "materials/delivery/new");

    private static async Task<MiniAppPage> RenderAsync(MaterialsHarness bot, params (string Name, string Value)[] query)
    {
        MiniAppContext context = new(
            bot.Foreman,
            bot.Foreman.Language,
            new MiniAppQuery(query.ToDictionary(static item => item.Name, static item => item.Value, StringComparer.Ordinal)))
        {
            Bot = MaterialsHarness.Bot,
        };
        return await Provider(bot).RenderAsync(context, CancellationToken.None);
    }
}
