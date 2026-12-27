using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// One submission, any number of photographs (plan/16 §10, 2026-10-07): an album or one photo after another, of one
/// delivery note or of several, gathered until «✅ Надіслати» and read in one go — one document, one card for the
/// estimator, one result for the foreman. Every page is checked against everything sent before, and there is a
/// ceiling.
/// </summary>
public sealed class SubmissionTests
{
    [DatabaseFact]
    public async Task SeveralPhotographsAreOneSubmissionReadInOneGoAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(SeveralPhotographsAreOneSubmissionReadInOneGoAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");
        bot.Reader.Reads("РН-1", null, "Будпостач", 100_00, ("Цемент М500", "мішок", 20, 5_00, 100_00));

        await bot.DeliverNoteAsync("page-1", request.PublicId, null, "page-2", "page-3");

        Delivery delivery = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
        (long deliveryId, IReadOnlyList<long> files) = Assert.Single(bot.Reader.Calls);
        Assert.Equal((delivery.Id, 3), (deliveryId, files.Count));
        Assert.Equal(3, await bot.CountAsync("SELECT count(*) FROM materials.delivery_files"));
        Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));

        // One acknowledgement, not one per photograph nor one more from the flow.
        Assert.Single(bot.Messages, message => message.Contains(bot.Text("materials.ack.invoice"), StringComparison.Ordinal));
        Assert.DoesNotContain(bot.Messages, message => message.Contains(bot.Text("materials.invoice.accepted", delivery.PublicId), StringComparison.Ordinal));
    }

    [DatabaseFact]
    public async Task TwoPapersInOneSubmissionAreOneCardPaperByPaperAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TwoPapersInOneSubmissionAreOneCardPaperByPaperAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100), ("2", "Пісок річковий", "т", 50));
        Request request = await bot.OrderedAsync("1 20. 2 3");
        bot.Reader.ReadsPapers(
            new FakeInvoiceRecognition.Paper("РН-11", null, "Будпостач", 100_00, 1, 1, [("Цемент М500", "мішок", 20, 5_00, 100_00)]),
            new FakeInvoiceRecognition.Paper("РН-12", null, "Кар'єр", 1_050_00, 2, 3, [("Пісок річковий", "т", 3, 350_00, 1_050_00)]));

        // Four photographs: two papers, the second over two pages, and one photograph that is no paper at all.
        await bot.DeliverNoteAsync("page-1", request.PublicId, null, "page-2", "page-3", "page-4");

        Delivery delivery = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
        Assert.Equal(2, delivery.Documents.Count);
        Assert.Equal(["РН-11", "РН-12"], delivery.DocumentNumbers);
        Assert.Equal((2, 3), (delivery.Documents[1].FirstPage, delivery.Documents[1].LastPage));
        Assert.Equal(delivery.Documents[0].Id, delivery.Lines.Single(static line => line.NameInDoc.StartsWith("Цемент", StringComparison.Ordinal)).DocumentId);
        Assert.Equal(delivery.Documents[1].Id, delivery.Lines.Single(static line => line.NameInDoc.StartsWith("Пісок", StringComparison.Ordinal)).DocumentId);
        Assert.Null(delivery.DocNo);

        // One card: the submission, then each paper with its own header, lines and total.
        string card = bot.OfficeCardAbout(bot.Text("materials.delivery.papers", delivery.PublicId, "2"));
        Assert.Contains("РН-11", card, StringComparison.Ordinal);
        Assert.Contains("РН-12", card, StringComparison.Ordinal);
        Assert.Contains("Кар'єр", card, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.review.not_a_paper", "4"), card, StringComparison.Ordinal);

        await bot.ApproveAsync();
        Assert.Equal(20m, await bot.DeliveredAsync(request.Items[0].Id));
        Assert.Equal(3m, await bot.DeliveredAsync(request.Items[1].Id));

        // The foreman hears «Накладні РН-11, РН-12 проведено», once.
        bot.Clock.Advance(TimeSpan.FromMinutes(2));
        await bot.DrainAsync();
        Assert.Single(bot.Messages, message => message.Contains("✔️ Накладні РН-11, РН-12 проведено.", StringComparison.Ordinal));
    }

    [DatabaseFact]
    public async Task APageSentBeforeIsRefusedWhereverItWasInTheSubmissionAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(APageSentBeforeIsRefusedWhereverItWasInTheSubmissionAsync));
        Request request = await bot.OrderedAsync("цемент 20 мішок");
        bot.Reader.Reads("РН-1", null, "Будпостач", 100_00, ("Цемент", "мішок", 20, 5_00, 100_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId, null, "page-2");
        Delivery first = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));

        // The second page of the first submission, sent again as the first page of a new one.
        await bot.InvoiceAsync();
        await bot.SendAsync(bot.Buttons.First(caption => caption.Contains(request.PublicId, StringComparison.Ordinal)));
        await bot.PhotoAsync("page-2");

        Assert.Contains(first.PublicId, bot.CardAbout(bot.Text("materials.invoice.photo.duplicate", first.PublicId)), StringComparison.Ordinal);
        Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));

        // A new page goes in; the same page twice in one submission counts once.
        await bot.PhotoAsync("page-3");
        await bot.PhotoAsync("page-3");
        Assert.Contains(bot.Text("materials.invoice.photo.send", "1"), bot.Buttons);
    }

    [DatabaseFact]
    public async Task TheCeilingOnPagesIsSaidWhereThePhotosAreSentAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheCeilingOnPagesIsSaidWhereThePhotosAreSentAsync));
        await bot.Platform.SettingsAdministration.SetGlobalAsync("materials.invoice_max_pages", "2", actorUserId: null);
        await bot.ReloadAsync();
        Request request = await bot.OrderedAsync("цемент 20 мішок");

        await bot.InvoiceAsync();
        await bot.SendAsync(bot.Buttons.First(caption => caption.Contains(request.PublicId, StringComparison.Ordinal)));
        await bot.PhotoAsync("page-1");
        await bot.PhotoAsync("page-2");
        await bot.PhotoAsync("page-3");

        Assert.NotNull(bot.CardAbout(bot.Text("materials.invoice.photo.limit", "2")));
        Assert.Contains(bot.Text("materials.invoice.photo.send", "2"), bot.Buttons);

        // 🗑 starts again from nothing; nothing was created.
        await bot.SendAsync(bot.Text("materials.invoice.photo.clear"));
        Assert.Contains(bot.Text("materials.invoice.photo.next"), bot.Messages[^1], StringComparison.Ordinal);
        Assert.DoesNotContain(bot.Text("materials.invoice.photo.more", "2"), bot.Messages[^1], StringComparison.Ordinal);
        Assert.DoesNotContain(bot.Text("materials.invoice.photo.send", "2"), bot.Buttons);
        Assert.Empty(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));

        bot.Reader.Reads("РН-1", null, "Будпостач", 100_00, ("Цемент", "мішок", 20, 5_00, 100_00));
        await bot.PhotoAsync("page-3");
        await bot.SendPhotosAsync(1);
        await bot.ReadAsync();
        Assert.Single(Assert.Single(bot.Reader.Calls).Files);
        Assert.Equal(DeliveryStatuses.AwaitingOffice, Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None)).Status);
        Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office), approval => approval.Kind == ApprovalKinds.InvoiceReview);
    }
}
