using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// A delivery note from the gate to the ledger (plan/16 §7, §10): the photographs, what the paper turned out to say, the
/// estimator's card, and the estimator's decision — which is the only thing in this module that moves a delivered
/// quantity. The foreman checked his request when he sent it; since 2026-10-07 he hears «прийнято» and the result, and
/// nothing in between asks him anything. Everything about the reading itself is substituted; what is proved here is
/// what the bot does with what it read.
/// </summary>
public sealed class InvoiceFlowTests
{
    [DatabaseFact]
    public async Task APhotographIsReadAndGoesStraightToTheEstimatorAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(APhotographIsReadAndGoesStraightToTheEstimatorAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100), ("2", "Пісок річковий", "т", 50));
        Request request = await bot.OrderedAsync("1 20. 2 5");

        bot.Reader.Reads("РН-4512", new DateOnly(2026, 9, 21), "Будпостач", 1_250_00,
            ("Цемент М-500", "мішок", 20, 5_00, 100_00),
            ("Пісок річковий", "т", 3, 350_00, 1_050_00));

        await bot.DeliverNoteAsync("page-1", request.PublicId);

        // Read, matched, and with the estimator: nobody waits for the foreman.
        Delivery delivery = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
        Assert.Equal(DeliveryStatuses.AwaitingOffice, delivery.Status);
        Assert.Equal("Будпостач", delivery.Supplier);
        Assert.Equal(2, delivery.Lines.Count);
        Assert.All(delivery.Lines, static line => Assert.NotNull(line.RequestItemId));
        Assert.Equal(2, delivery.Lines.Single(static line => line.NameInDoc.StartsWith("Пісок", StringComparison.Ordinal)).ShortageQty);
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        Assert.Equal(ApprovalKinds.InvoiceReview, approval.Kind);

        // The estimator's card names the document and shows one line that agrees and one that is short, under ✅ ✏️ ❌.
        string card = bot.OfficeCardAbout("РН-4512");
        Assert.Contains(request.PublicId, card, StringComparison.Ordinal);
        Assert.Contains("✔", card, StringComparison.Ordinal);
        Assert.Contains("⚠️", card, StringComparison.Ordinal);
        Assert.Equal(3, bot.OfficeInlineAbout("РН-4512").Count);

        // The foreman heard «прийнято», and then that it is with the estimator.
        Assert.Contains(bot.Messages, message => message.Contains(bot.Text("materials.ack.invoice"), StringComparison.Ordinal));
        Assert.Contains(bot.Telegram.Edited, edit => edit.ChatId == MaterialsHarness.Account
            && System.Net.WebUtility.HtmlDecode(edit.Message.Text).Contains(bot.Text("materials.delivery.sent", delivery.PublicId), StringComparison.Ordinal));

        // Nothing has moved yet: the delivered quantities are still zero.
        Assert.Equal(0m, await bot.DeliveredAsync(request.Items[0].Id));
    }

    [DatabaseFact]
    public async Task TheOfficeApprovingPostsTheLinesAndTellsTheForemanAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheOfficeApprovingPostsTheLinesAndTellsTheForemanAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");
        bot.Reader.Reads("РН-4512", null, "Будпостач", 100_00, ("Цемент М500", "мішок", 20, 5_00, 100_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);

        Delivery delivery = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
        await bot.DeliverAsync();

        // The office's card names the document, the site and the person who sent it.
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        Assert.Equal(ApprovalKinds.InvoiceReview, approval.Kind);
        string card = Assert.Single(bot.MessagesTo(MaterialsHarness.OfficeAccount), message => message.Contains("РН-4512", StringComparison.Ordinal));
        Assert.Contains(bot.Foreman.FullName, card, StringComparison.Ordinal);

        Result<Approval> decided = await bot.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), bot.Office.Id);
        Assert.True(decided.IsSuccess, decided.Error?.ToString());
        await bot.DrainAsync();

        Assert.Equal(DeliveryStatuses.Posted, (await bot.Deliveries.FindAsync(delivery.Id, CancellationToken.None))!.Status);
        Assert.Equal(20m, await bot.DeliveredAsync(request.Items[0].Id));
        Assert.Equal(RequestStatuses.Done, (await bot.Service.FindAsync(request.Id, CancellationToken.None))!.Status);

        // The foreman hears it once the coalescing window has passed: the paper, and what it did to his request.
        bot.Clock.Advance(TimeSpan.FromMinutes(2));
        await bot.DrainAsync();
        string posted = Assert.Single(bot.Messages, message => message.Contains("✔️", StringComparison.Ordinal) && message.Contains("РН-4512", StringComparison.Ordinal));
        Assert.Contains(request.PublicId, posted, StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task TheOfficeRefusingClosesItWithTheReasonAndPostsNothingAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheOfficeRefusingClosesItWithTheReasonAndPostsNothingAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");
        bot.Reader.Reads("РН-7", null, "Будпостач", 100_00, ("Цемент М500", "мішок", 20, 5_00, 100_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);

        Delivery delivery = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));

        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        Result<Approval> decided = await bot.Approvals.DecideAsync(
            approval.Id,
            new ApprovalDecision(ItemVerdicts.Reject, "накладна не наша, це сусідній об'єкт"),
            bot.Office.Id);
        Assert.True(decided.IsSuccess, decided.Error?.ToString());
        await bot.DeliverAsync();

        Delivery closed = (await bot.Deliveries.FindAsync(delivery.Id, CancellationToken.None))!;
        Assert.Equal(DeliveryStatuses.Rejected, closed.Status);
        Assert.Contains("сусідній", closed.RejectReason!, StringComparison.Ordinal);
        Assert.Equal(0m, await bot.DeliveredAsync(request.Items[0].Id));
        Assert.Contains(bot.Messages, message => message.Contains("сусідній", StringComparison.Ordinal));
    }

    [DatabaseFact]
    public async Task AutoPostPostsACleanDocumentAtOnceAndOnlyACleanOneAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(AutoPostPostsACleanDocumentAtOnceAndOnlyACleanOneAsync));
        await bot.Platform.SettingsAdministration.SetGlobalAsync("office.auto_post", "true", actorUserId: null);
        await bot.ReloadAsync();

        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100), ("2", "Пісок річковий", "т", 50));
        Request request = await bot.OrderedAsync("1 20. 2 5");

        // Exactly what was ordered: nothing to argue about, so it goes straight onto the books.
        bot.Reader.Reads("РН-1", null, "Будпостач", 100_00, ("Цемент М500", "мішок", 20, 5_00, 100_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);
        Delivery clean = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));

        Assert.Equal(DeliveryStatuses.Posted, (await bot.Deliveries.FindAsync(clean.Id, CancellationToken.None))!.Status);
        Assert.Equal(20m, await bot.DeliveredAsync(request.Items[0].Id));
        Assert.Empty(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));

        // Three tonnes where five were ordered is an argument, so the office decides even with the setting on.
        bot.Reader.Reads("РН-2", null, "Будпостач", 1_050_00, ("Пісок річковий", "т", 3, 350_00, 1_050_00));
        await bot.DeliverNoteAsync("page-2", request.PublicId);
        Delivery short_ = (await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None))
            .Single(delivery => delivery.DocNo == "РН-2");

        Assert.Equal(DeliveryStatuses.AwaitingOffice, (await bot.Deliveries.FindAsync(short_.Id, CancellationToken.None))!.Status);
        Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
    }

    [DatabaseFact]
    public async Task ADocumentThatCannotBeReadIsClosedWithAnExplanationAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ADocumentThatCannotBeReadIsClosedWithAnExplanationAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");
        bot.Reader.Unreadable();

        await bot.DeliverNoteAsync("page-1", request.PublicId);

        Delivery delivery = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
        Assert.Equal(DeliveryStatuses.Unreadable, delivery.Status);
        Assert.Empty(delivery.Lines);
        Assert.Contains(bot.Text("materials.delivery.unreadable"), bot.CardAbout("😕"), StringComparison.Ordinal);
        Assert.Empty(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
    }

    /// <summary>
    /// A model that cannot be reached is the scheduler's retry; when the attempts are spent — or when no retry would
    /// help, the AI being switched off or the budget gone — the document goes to the estimator with its photographs and
    /// no lines, to be typed in through ✏️ (plan/16 §10; until 2026-10-07 it was closed and the foreman asked to start
    /// again, and before 2026-10-02 it stayed «🔄 розпізнаю» with nobody asked). ✅ on it is refused: nothing to post.
    /// </summary>
    [DatabaseFact]
    public async Task AnUnreachableModelSendsTheDocumentToTheEstimatorWithoutLinesAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(AnUnreachableModelSendsTheDocumentToTheEstimatorWithoutLinesAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");
        for (int attempt = 0; attempt < JobRetries.MaximumAttempts; attempt++)
        {
            bot.Reader.Unavailable();
        }

        await bot.DeliverNoteAsync("page-1", request.PublicId);
        Delivery delivery = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
        Assert.Equal(DeliveryStatuses.Recognizing, delivery.Status);

        for (int attempt = 1; attempt < JobRetries.MaximumAttempts; attempt++)
        {
            bot.Clock.Advance(JobRetries.Backoff(attempt) + TimeSpan.FromMinutes(1));
            await bot.ReadAsync();
        }

        delivery = (await bot.Deliveries.FindAsync(delivery.Id, CancellationToken.None))!;
        Assert.Equal(DeliveryStatuses.AwaitingOffice, delivery.Status);
        Assert.Empty(delivery.Lines);
        Assert.Equal(JobRetries.MaximumAttempts, bot.Reader.Calls.Count);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM core.scheduled_jobs WHERE kind = 'materials.recognize_invoice' AND status = 'scheduled'"));
        Assert.Contains(bot.Telegram.Edited, edit => edit.ChatId == MaterialsHarness.Account
            && System.Net.WebUtility.HtmlDecode(edit.Message.Text).Contains(bot.Text("materials.delivery.sent.manual", delivery.PublicId), StringComparison.Ordinal));

        // The estimator's card says there are no lines and where they go in; ✅ is refused, ❌ would not be.
        await bot.DeliverAsync();
        Assert.Contains(bot.Text("materials.review.no_lines"), bot.OfficeCardAbout(delivery.PublicId), StringComparison.Ordinal);
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        Result<Approval> refused = await bot.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), bot.Office.Id);
        Assert.Equal((ApprovalErrors.Refused, bot.Text("materials.review.no_lines.refuse")), (refused.Error!.Code, refused.Error.Detail));

        // AI switched off: with the estimator at the first attempt, no retry queued.
        bot.Reader.Unavailable("AI is switched off by configuration", AiErrors.Disabled);
        await bot.DeliverNoteAsync("page-2", request.PublicId);
        Delivery second = (await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None)).Single(candidate => candidate.Id != delivery.Id);
        Assert.Equal(DeliveryStatuses.AwaitingOffice, second.Status);
        Assert.Equal(JobRetries.MaximumAttempts + 1, bot.Reader.Calls.Count);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM core.scheduled_jobs WHERE kind = 'materials.recognize_invoice' AND status = 'scheduled'"));
    }

    [DatabaseFact]
    public async Task TheSamePhotographTwiceIsRefusedBeforeAnythingIsCreatedAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheSamePhotographTwiceIsRefusedBeforeAnythingIsCreatedAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");
        bot.Reader.Reads("РН-1", null, "Будпостач", 100_00, ("Цемент М500", "мішок", 20, 5_00, 100_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);

        Delivery first = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));

        await bot.InvoiceAsync();
        await bot.SendAsync(bot.Buttons.First(caption => caption.Contains(request.PublicId, StringComparison.Ordinal)));
        await bot.PhotoAsync("page-1");

        Assert.Contains(first.PublicId, bot.CardAbout(bot.Text("materials.invoice.photo.duplicate", first.PublicId)), StringComparison.Ordinal);
        Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
    }

    [DatabaseFact]
    public async Task WithoutADocumentTheForemanSaysWhatArrivedAndTheOfficeDecidesAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(WithoutADocumentTheForemanSaysWhatArrivedAndTheOfficeDecidesAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");

        await bot.InvoiceAsync();
        await bot.SendAsync(bot.Text("materials.invoice.request.words"));
        await bot.SendAsync(bot.Buttons.First(caption => caption.Contains("Цемент", StringComparison.Ordinal)));
        await bot.SendAsync("12");
        await bot.SendAsync(bot.Text("confirm.yes"));
        await bot.DeliverAsync();

        Delivery delivery = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
        Assert.Equal(DeliverySources.Words, delivery.Source);
        Assert.Equal(DeliveryStatuses.AwaitingOffice, delivery.Status);
        DeliveryLine line = Assert.Single(delivery.Lines);
        Assert.Equal(12m, line.Qty);
        Assert.Equal(request.Items[0].Id, line.RequestItemId);
        Assert.Null(line.PriceKop);
        Assert.Equal(8m, line.ShortageQty);

        // It is the office's, and it is the office's under its own kind so part 17 can screen it separately.
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        Assert.Equal(ApprovalKinds.DeliveryByWords, approval.Kind);
        Assert.Equal(0m, await bot.DeliveredAsync(request.Items[0].Id));

        // The line has no price, and office.allow_post_without_price is off by default: the office's ✅ is refused
        // with the sentence that says where the price goes in, and nothing is posted (plan/16 §4 — until 2026-10-02
        // the setting was read only by the manual delivery and the line was posted without a price).
        Result<Approval> refused = await bot.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), bot.Office.Id);
        Assert.False(refused.IsSuccess);
        Assert.Equal(ApprovalErrors.Refused, refused.Error!.Code);
        Assert.Equal(bot.Text("materials.review.no_price"), refused.Error.Detail);
        Assert.Equal(0m, await bot.DeliveredAsync(request.Items[0].Id));
        Assert.Equal(ApprovalStatuses.Pending, (await bot.Approvals.FindAsync(approval.Id, CancellationToken.None))!.Status);

        // With the setting on, the office may post it as it is.
        await bot.Platform.SettingsAdministration.SetGlobalAsync("office.allow_post_without_price", "true", actorUserId: null);
        Assert.True((await bot.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), bot.Office.Id)).IsSuccess);
        Assert.Equal(12m, await bot.DeliveredAsync(request.Items[0].Id));
        Assert.Equal(RequestStatuses.Partial, (await bot.Service.FindAsync(request.Id, CancellationToken.None))!.Status);
    }

    [DatabaseFact]
    public async Task ADeliveryNobodyOrderedGoesToTheOfficeUnderItsOwnKindAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ADeliveryNobodyOrderedGoesToTheOfficeUnderItsOwnKindAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        bot.Reader.Reads("РН-99", null, "Невідомий", 500_00, ("Цемент М500", "мішок", 10, 5_00, 50_00));

        await bot.DeliverNoteAsync("page-1");

        Delivery delivery = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
        Assert.True(delivery.IsUnrequested);
        Assert.Null(delivery.RequestId);

        // Nothing was ordered, so the line is a question rather than a match.
        DeliveryLine line = Assert.Single(delivery.Lines);
        Assert.True(line.NeedsAnswer);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM materials.questions WHERE status = 'open'"));

        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        Assert.Equal(ApprovalKinds.UnrequestedDelivery, approval.Kind);
    }

    /// <summary>Another foreman of the same object sees none of it: the card is the estimator's, the result the sender's.</summary>
    [DatabaseFact]
    public async Task ADocumentOfSomebodyElseReachesNobodyElseAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ADocumentOfSomebodyElseReachesNobodyElseAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");
        bot.Reader.Reads("РН-1", null, "Будпостач", 100_00, ("Цемент М500", "мішок", 20, 5_00, 100_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);
        await bot.ApproveAsync();
        await bot.DrainAsync();

        Assert.DoesNotContain(bot.MessagesTo(MaterialsHarness.OtherAccount), message => message.Contains("РН-1", StringComparison.Ordinal));
        Assert.DoesNotContain(bot.Telegram.Edited, edit => edit.ChatId == MaterialsHarness.OtherAccount);
    }

    [DatabaseFact]
    public async Task WhatISentTodayListsTheDeliveryWithTheEstimatorAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(WhatISentTodayListsTheDeliveryWithTheEstimatorAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");
        bot.Reader.Reads("РН-4512", null, "Будпостач", 100_00, ("Цемент М500", "мішок", 20, 5_00, 100_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);

        IProcessingStatusProvider provider = bot.Platform.Services
            .GetServices<IProcessingStatusProvider>()
            .Single(candidate => candidate.ModuleCode == ModuleCodes.Materials);
        IReadOnlyList<ProcessingItem> today = await provider.TodayAsync(bot.Foreman.Id, bot.Today, bot.Foreman.Language);

        // With the estimator, and nothing for the foreman to press (plan/16 §10).
        ProcessingItem item = Assert.Single(today, candidate => candidate.SubjectType == "delivery");
        Assert.Equal(ProcessingStates.AwaitingOffice, item.State);
        Assert.Contains("РН-4512", item.Summary, StringComparison.Ordinal);
        Assert.Empty(item.Actions ?? []);
    }
}
