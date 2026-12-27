using IBK.Bots.Ai.DependencyInjection;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Deliveries;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// What this module learns (plan/16 §4). The promise of the whole matching design is one sentence: a question that
/// both sides have answered once is not asked again — so these tests ask it once, answer it, and then send the same
/// wording a second time and check that nobody is bothered.
/// </summary>
public sealed class MatchingTests
{
    [DatabaseFact]
    public async Task ASupplierSpellingIsAskedAboutOnceAndRememberedAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ASupplierSpellingIsAskedAboutOnceAndRememberedAsync));
        await bot.SheetAsync(bot.Site, ("1", "Суміш будівельна М150", "мішок", 200));
        Request request = await bot.OrderedAsync("1 40");

        // Nothing in the name says which mix this is, so the first document has to be asked about.
        bot.Reader.Reads("РН-1", null, "Будпостач", 200_00, ("Сух.суміш універсальна", "мішок", 40, 5_00, 200_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);

        Delivery asked = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
        Assert.True(Assert.Single(asked.Lines).NeedsAnswer);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM materials.questions WHERE status = 'open'"));

        // The office says what it is, and the module writes that down.
        await bot.AnswerAsync(asked, request.Items[0].Id);

        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM materials.match_dictionary"));
        Assert.Equal(40m, await bot.DeliveredAsync(request.Items[0].Id));

        // The same wording a month later: matched by the dictionary, with nothing asked of anybody.
        Request second = await bot.OrderedAsync("1 10");
        bot.Reader.Reads("РН-2", null, "Будпостач", 50_00, ("Сух.суміш універсальна", "мішок", 10, 5_00, 50_00));
        await bot.DeliverNoteAsync("page-2", second.PublicId);

        Delivery known = (await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None))
            .Single(delivery => delivery.DocNo == "РН-2");
        DeliveryLine line = Assert.Single(known.Lines);
        Assert.False(line.NeedsAnswer);
        Assert.Equal(MatchKinds.Dictionary, line.MatchKind);
        Assert.Equal(second.Items[0].Id, line.RequestItemId);

        // One question was ever asked about this wording, and it is answered: nothing is open.
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM materials.questions"));
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM materials.questions WHERE status = 'open'"));
    }

    [DatabaseFact]
    public async Task AnAnalogueBothSidesConfirmedIsAppliedTheSecondTimeAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(AnAnalogueBothSidesConfirmedIsAppliedTheSecondTimeAsync));
        await bot.SheetAsync(bot.Site, ("1", "Фарба червона 10 л", "шт", 50));
        Request request = await bot.OrderedAsync("1 5");

        // What arrived is not what was ordered; the office confirms it as a substitution.
        bot.Reader.Reads("РН-1", null, "Фарби України", 500_00, ("Фарба янтарна 10 л", "шт", 5, 100_00, 500_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);

        Delivery first = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
        await bot.AnswerAsync(first, request.Items[0].Id, substitution: true);

        Substitution remembered = Assert.Single(await bot.Memory.SubstitutionsAsync(bot.Site.Id));
        Assert.True(remembered.IsConfirmed);
        Assert.Equal(5m, await bot.DeliveredAsync(request.Items[0].Id));

        // The same analogue from the same supplier: matched as a substitution, and nobody is asked.
        Request second = await bot.OrderedAsync("1 3");
        bot.Reader.Reads("РН-2", null, "Фарби України", 300_00, ("Фарба янтарна 10 л", "шт", 3, 100_00, 300_00));
        await bot.DeliverNoteAsync("page-2", second.PublicId);

        Delivery known = (await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None))
            .Single(delivery => delivery.DocNo == "РН-2");
        DeliveryLine line = Assert.Single(known.Lines);
        Assert.Equal(MatchKinds.Substitution, line.MatchKind);
        Assert.True(line.IsSubstitution);
        Assert.False(line.NeedsAnswer);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM materials.substitutions WHERE times_used > 0"));
    }

    [DatabaseFact]
    public async Task TwoDeliveriesAgainstOneOrderAreCountedFifoAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TwoDeliveriesAgainstOneOrderAreCountedFifoAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");

        bot.Reader.Reads("РН-1", null, "Будпостач", 60_00, ("Цемент М500", "мішок", 12, 5_00, 60_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);
        await bot.ApproveAsync();

        Assert.Equal(12m, await bot.DeliveredAsync(request.Items[0].Id));
        Assert.Equal(RequestStatuses.Partial, (await bot.Service.FindAsync(request.Id, CancellationToken.None))!.Status);

        // The rest arrives; the second document is matched against what is still outstanding, not against the order.
        bot.Reader.Reads("РН-2", null, "Будпостач", 40_00, ("Цемент М500", "мішок", 8, 5_00, 40_00));
        await bot.DeliverNoteAsync("page-2", request.PublicId);

        Delivery second = (await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None))
            .Single(delivery => delivery.DocNo == "РН-2");
        DeliveryLine line = Assert.Single(second.Lines);
        Assert.Equal(0m, line.ShortageQty);
        Assert.Equal(0m, line.SurplusQty);

        await bot.ApproveAsync();
        Assert.Equal(20m, await bot.DeliveredAsync(request.Items[0].Id));
        Assert.Equal(RequestStatuses.Done, (await bot.Service.FindAsync(request.Id, CancellationToken.None))!.Status);
    }

    /// <summary>
    /// The people told about a posting are the ones waiting for the material: a note one foreman attached to his
    /// request may have been counted (FIFO) against another foreman's older order, and then that foreman hears about
    /// his request. Until 2026-10-02 only the attached request's author was told, and about the attached request only.
    /// </summary>
    [DatabaseFact]
    public async Task ThePostingIsAnnouncedToWhoeverWasWaitingForTheMaterialAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ThePostingIsAnnouncedToWhoeverWasWaitingForTheMaterialAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request older = await bot.OrderedByOtherAsync("1 10");
        Request later = await bot.OrderedAsync("1 20");

        // Ten bags attached to the later request: the oldest open line of the object is the other foreman's.
        bot.Reader.Reads("РН-1", null, "Будпостач", 50_00, ("Цемент М500", "мішок", 10, 5_00, 50_00));
        await bot.DeliverNoteAsync("page-1", later.PublicId);
        await bot.ApproveAsync();

        // The status event waits its coalescing minute for company before it goes out — and the outbox sends one
        // message per chat per pass, so the other foreman's «ordered» event goes first.
        bot.Clock.Advance(TimeSpan.FromMinutes(2));
        await bot.DrainAsync();

        Assert.Equal(10m, await bot.DeliveredAsync(older.Items[0].Id));
        Assert.Equal(0m, await bot.DeliveredAsync(later.Items[0].Id));
        string posted = bot.Platform.Texts.Resolve("materials.notify.posted", bot.Other.Language, "РН-1", string.Empty)[..10];
        Assert.Contains(bot.MessagesTo(MaterialsHarness.OtherAccount), message => message.Contains(posted, StringComparison.Ordinal) && message.Contains(older.PublicId, StringComparison.Ordinal));
        Assert.DoesNotContain(bot.MessagesTo(MaterialsHarness.Account), message => message.Contains(posted, StringComparison.Ordinal) && message.Contains(later.PublicId, StringComparison.Ordinal));
    }

    /// <summary>
    /// ✅ on a document with ❓ lines nobody has answered is refused with the count of open questions — the office
    /// answers them (✏️) or refuses the document; posting what the office has not read is not a shorter path. ❌ is
    /// always allowed. Until 2026-10-02 a bare ✅ posted the matched lines and silently left the ❓ ones pending.
    /// </summary>
    [DatabaseFact]
    public async Task ApprovingADocumentWithOpenQuestionsIsRefusedWhileRefusingItIsNotAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ApprovingADocumentWithOpenQuestionsIsRefusedWhileRefusingItIsNotAsync));
        await bot.SheetAsync(bot.Site, ("1", "Суміш будівельна М150", "мішок", 200), ("2", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 40. 2 10");
        bot.Reader.Reads("РН-1", null, "Будпостач", 250_00,
            ("Сух.суміш універсальна", "мішок", 40, 5_00, 200_00),
            ("Цемент М500", "мішок", 10, 5_00, 50_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);
        Delivery delivery = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
        Assert.Single(delivery.Lines, static line => line.NeedsAnswer);

        Approval approval = (await bot.Approvals.PendingForRoleAsync(RoleCodes.Office))[^1];

        Result<Approval> approved = await bot.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), bot.Office.Id);
        Assert.False(approved.IsSuccess);
        Assert.Equal(ApprovalErrors.Refused, approved.Error!.Code);
        Assert.Equal(bot.Platform.Texts.Resolve("materials.review.open_questions", bot.Office.Language, "1"), approved.Error.Detail);
        Assert.True((await bot.Approvals.FindAsync(approval.Id))!.IsOpen);
        Assert.Equal(0m, await bot.DeliveredAsync(request.Items[1].Id));

        Result<Approval> rejected = await bot.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Reject, "не наша накладна"), bot.Office.Id);
        Assert.True(rejected.IsSuccess);
        Assert.Equal(DeliveryStatuses.Rejected, (await bot.Deliveries.FindAsync(delivery.Id, CancellationToken.None))!.Status);
        Assert.Equal(0m, await bot.DeliveredAsync(request.Items[1].Id));
    }

    /// <summary>
    /// The shortlist task is one of the tasks the start sequence checks a prompt for (plan/11 §4). Until 2026-10-02
    /// the module did not register it as a descriptor, so a missing or renamed prompt file was found by the first
    /// delivery note instead of by <c>--check-startup</c>.
    /// </summary>
    [DatabaseFact]
    public async Task TheShortlistTaskIsKnownToTheStartupCheckAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheShortlistTaskIsKnownToTheStartupCheckAsync));

        Assert.Contains(
            bot.Platform.Services.GetServices<IAiTaskDescriptor>(),
            static descriptor => descriptor.Code == MatchShortlistTask.TaskCode && descriptor.ModuleCode == ModuleCodes.Materials);
        bot.Platform.Services.VerifyAiTasks();
    }

    [DatabaseFact]
    public async Task MoreThanWasOrderedIsASurplusOnTheLineNotARefusalAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(MoreThanWasOrderedIsASurplusOnTheLineNotARefusalAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");

        bot.Reader.Reads("РН-1", null, "Будпостач", 125_00, ("Цемент М500", "мішок", 25, 5_00, 125_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);

        Delivery delivery = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
        DeliveryLine line = Assert.Single(delivery.Lines);
        Assert.Equal(5m, line.SurplusQty);
        Assert.Equal(0m, line.ShortageQty);
        Assert.False(delivery.IsClean);
        Assert.Contains("⚠️", bot.OfficeCardAbout("РН-1"), StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task ADocumentWhoseTotalDisagreesWithItsLinesSaysSoOnTheCardAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ADocumentWhoseTotalDisagreesWithItsLinesSaysSoOnTheCardAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");

        // The paper says 150,00 and its own rows add up to 100,00 — somebody has to look at that.
        bot.Reader.Reads("РН-1", null, "Будпостач", 150_00, ("Цемент М500", "мішок", 20, 5_00, 100_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);

        Assert.Contains(
            bot.Text("materials.delivery.total_mismatch", "150,00 грн", "100,00 грн"),
            bot.OfficeCardAbout("РН-1"),
            StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task TheModelIsAskedOncePerDocumentAndDecidesNothingByItselfAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheModelIsAskedOncePerDocumentAndDecidesNothingByItselfAsync));
        await bot.SheetAsync(bot.Site, ("1", "Суміш будівельна М150", "мішок", 200), ("2", "Суміш будівельна М200", "мішок", 200));
        Request request = await bot.OrderedAsync("1 10. 2 10");

        // Two wordings that neither the memory nor the names settle, and a model that answers nothing useful.
        bot.Model.Respond("""{"verdicts":[]}""");
        bot.Reader.Reads("РН-1", null, "Будпостач", 100_00,
            ("Сух.суміш тип А", "мішок", 10, 5_00, 50_00),
            ("Сух.суміш тип Б", "мішок", 10, 5_00, 50_00));

        await bot.DeliverNoteAsync("page-1", request.PublicId);

        // One call for the whole document, and both lines became questions rather than guesses.
        Assert.Equal(1, bot.Model.Calls);
        Delivery delivery = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
        Assert.All(delivery.Lines, static line => Assert.True(line.NeedsAnswer));
        Assert.Equal(2, await bot.CountAsync("SELECT count(*) FROM materials.questions WHERE status = 'open'"));
    }

    [DatabaseFact]
    public async Task AModelThatIsDownCostsTheDocumentNothingButQuestionsAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(AModelThatIsDownCostsTheDocumentNothingButQuestionsAsync));
        await bot.SheetAsync(bot.Site, ("1", "Суміш будівельна М150", "мішок", 200));
        Request request = await bot.OrderedAsync("1 10");

        bot.Model.Fail("ai.unavailable");
        bot.Reader.Reads("РН-1", null, "Будпостач", 50_00, ("Сух.суміш тип А", "мішок", 10, 5_00, 50_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);

        Delivery delivery = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
        Assert.Equal(DeliveryStatuses.AwaitingOffice, delivery.Status);
        Assert.True(Assert.Single(delivery.Lines).NeedsAnswer);

        // And the estimator still gets a card he can answer — ✅, ✏️ and ❌ — the document is not lost because a model was.
        Assert.Contains("❓", bot.OfficeCardAbout("РН-1"), StringComparison.Ordinal);
        Assert.Equal(3, bot.OfficeInlineAbout("РН-1").Count);
    }

    [DatabaseFact]
    public async Task AnExactNameNeedsNeitherTheModelNorAQuestionAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(AnExactNameNeedsNeitherTheModelNorAQuestionAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");

        bot.Reader.Reads("РН-1", null, "Будпостач", 100_00, ("цемент  м-500", "мішок", 20, 5_00, 100_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);

        Delivery delivery = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
        DeliveryLine line = Assert.Single(delivery.Lines);
        Assert.NotEqual(MatchKinds.Unmatched, line.MatchKind);
        Assert.Equal(request.Items[0].Id, line.RequestItemId);
        Assert.Equal(0, bot.Model.Calls);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM materials.questions"));
    }

    [DatabaseFact]
    public async Task TheOfficeRebindingALineIsWhatGetsPostedAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheOfficeRebindingALineIsWhatGetsPostedAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100), ("2", "Цемент М400", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20. 2 20");

        bot.Reader.Reads("РН-1", null, "Будпостач", 100_00, ("Цемент М500", "мішок", 20, 5_00, 100_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);

        Delivery delivery = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
        DeliveryLine line = Assert.Single(delivery.Lines);
        Assert.Equal(request.Items[0].Id, line.RequestItemId);

        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));

        // The office says it is the М400 line after all; that is the line the posting moves.
        Result<Approval> decided = await bot.Approvals.DecideAsync(
            approval.Id,
            new ApprovalDecision(
                ItemVerdicts.Approve,
                Items:
                [
                    new ItemVerdict(
                        line.Id,
                        ItemVerdicts.Approve,
                        Changes: new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["request_item_id"] = request.Items[1].Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        }),
                ]),
            bot.Office.Id);
        Assert.True(decided.IsSuccess, decided.Error?.ToString());

        Assert.Equal(0m, await bot.DeliveredAsync(request.Items[0].Id));
        Assert.Equal(20m, await bot.DeliveredAsync(request.Items[1].Id));
    }

    [DatabaseFact]
    public async Task ALineTheOfficeStrikesOffIsNeverPostedAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ALineTheOfficeStrikesOffIsNeverPostedAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100), ("2", "Пісок річковий", "т", 50));
        Request request = await bot.OrderedAsync("1 20. 2 5");

        bot.Reader.Reads("РН-1", null, "Будпостач", 1_150_00,
            ("Цемент М500", "мішок", 20, 5_00, 100_00),
            ("Пісок річковий", "т", 5, 210_00, 1_050_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);

        Delivery delivery = Assert.Single(await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None));
        DeliveryLine sand = delivery.Lines.Single(static line => line.NameInDoc.StartsWith("Пісок", StringComparison.Ordinal));
        DeliveryLine cement = delivery.Lines.Single(static line => line.NameInDoc.StartsWith("Цемент", StringComparison.Ordinal));

        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        Result<Approval> decided = await bot.Approvals.DecideAsync(
            approval.Id,
            new ApprovalDecision(
                ItemVerdicts.Approve,
                Items:
                [
                    new ItemVerdict(cement.Id, ItemVerdicts.Approve),
                    new ItemVerdict(sand.Id, ItemVerdicts.Reject, "цього не привозили"),
                ]),
            bot.Office.Id);
        Assert.True(decided.IsSuccess, decided.Error?.ToString());
        Assert.Equal(ApprovalStatuses.Corrected, decided.Value.Status);

        Assert.Equal(20m, await bot.DeliveredAsync(request.Items[0].Id));
        Assert.Equal(0m, await bot.DeliveredAsync(request.Items[1].Id));
        Assert.Equal(
            DeliveryLineStatuses.Rejected,
            (await bot.Deliveries.FindAsync(delivery.Id, CancellationToken.None))!.Lines.Single(line => line.Id == sand.Id).Status);
    }
}
