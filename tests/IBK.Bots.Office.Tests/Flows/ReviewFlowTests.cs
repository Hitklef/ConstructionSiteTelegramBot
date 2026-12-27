using System.Globalization;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Approvals;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Incidents;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Modules;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Flows;
using IBK.Bots.Office.Infrastructure;
using IBK.Bots.Office.Infrastructure.Callbacks;
using IBK.Bots.Office.Infrastructure.Flows;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Office.Tests.Flows;

/// <summary>
/// «📥 Перевірка» as the ПТО uses it (plan/17 §7): the queue with what is waiting, one decision opened from it and
/// taken, the second person told it is already settled, and the other module's operations reachable from the
/// sub-menu without this module knowing what they are.
/// </summary>
public sealed class ReviewFlowTests
{
    [DatabaseFact]
    public async Task TheQueueSaysHowManyAreWaitingAndOffersEachOfThemAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(TheQueueSaysHowManyAreWaitingAndOffersEachOfThemAsync));
        Request first = await bot.RequestAsync(("Цемент М500", "мішок", 20));
        Request second = await bot.RequestAsync(("Пісок річковий", "т", 5));

        await bot.QueueAsync();

        Assert.Contains(bot.Text("office.queue.waiting", "2"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("office.queue.autopost.off"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("office.kind.request_approval"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Site.Name, bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Foreman.FullName, bot.Last, StringComparison.Ordinal);

        // One button per waiting decision, and both of them are here.
        Assert.Equal(2, bot.Inline.Count);
        IReadOnlyList<Approval> waiting = await bot.Approvals.PendingForRoleAsync(RoleCodes.Office);
        Assert.All(waiting, approval => Assert.Contains(
            bot.Inline,
            button => button.CallbackData == OfficeCallbacks.Open(approval.Id)));

        // The numbers of the day close the screen: nothing decided yet, two open.
        Assert.Contains(bot.Text("office.tally", "0", "0", "2"), bot.Last, StringComparison.Ordinal);
        Assert.NotEqual(first.Id, second.Id);

        // Buttons under the queue and ◀️ · 🏠 on the bottom keyboard: Telegram takes one keyboard per message, and until
        // 2026-09-28 it refused this screen whenever something was waiting — only the fake transport ever showed it.
        Assert.Empty(bot.Telegram.Invalid);
        Assert.Contains(bot.Platform.Texts.Resolve(ScreenRenderer.BackKey, bot.Office.Language), bot.Buttons);
    }

    [DatabaseFact]
    public async Task AnEmptyQueueSaysSoRatherThanShowingNothingAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(AnEmptyQueueSaysSoRatherThanShowingNothingAsync));

        await bot.QueueAsync();

        Assert.Contains(bot.Text("office.queue.empty"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("office.queue.waiting", "0"), bot.Last, StringComparison.Ordinal);
        Assert.Empty(bot.Inline);
    }

    [DatabaseFact]
    public async Task OpeningAnEntryDrawsTheOtherModulesCardWithTheDecisionButtonsAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(OpeningAnEntryDrawsTheOtherModulesCardWithTheDecisionButtonsAsync));
        Request request = await bot.RequestAsync(("Цемент М500", "мішок", 20));
        await bot.QueueAsync();

        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        Assert.Null(await bot.TapAsync(OfficeCallbacks.Open(approval.Id)));

        // The card is the materials module's, drawn by its own handler — the office never formats a request.
        Assert.Contains(request.PublicId, bot.Last, StringComparison.Ordinal);
        Assert.Contains("Цемент", bot.Last, StringComparison.Ordinal);

        // And the buttons under it are Core's three, not the office's own.
        Assert.Contains(bot.Inline, button => button.CallbackData == ApprovalCallbacks.Approve(approval.Id));
        Assert.Contains(bot.Inline, button => button.CallbackData == ApprovalCallbacks.Reject(approval.Id));
    }

    [DatabaseFact]
    public async Task ADecisionTakenFromTheQueueReachesTheForemanAndRefreshesTheCardAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(ADecisionTakenFromTheQueueReachesTheForemanAndRefreshesTheCardAsync));
        Request request = await bot.RequestAsync(("Цемент М500", "мішок", 20));
        await bot.QueueAsync();

        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        await bot.TapAsync(OfficeCallbacks.Open(approval.Id));

        // Since 2026-10-07 the request card's ✅ is «📅 Дата доставки» (plan/15 §10): it opens the date, and the date
        // is the decision — the line is approved and ordered in one go.
        Assert.Null(await bot.TapAsync(ApprovalCallbacks.Approve(approval.Id)));
        await bot.SendAsync(bot.Text("materials.ordered.date.in7", "28.09"));
        await bot.DeliverAsync();

        Request approved = (await bot.Requests.FindAsync(request.Id))!;
        Assert.Equal(RequestStatuses.Ordered, approved.Status);
        Assert.All(approved.Items, static item =>
        {
            Assert.NotNull(item.ApprovedAt);
            Assert.Equal(new DateOnly(2026, 9, 28), item.ExpectedDate);
        });

        // The foreman hears which request it was and when to expect it. Until 2026-09-28 he read only
        // «✅ Провів …, 09:00» — with three requests open, about which one?
        string told = Assert.Single(bot.MessagesTo(OfficeHarness.ForemanAccount), message => message.Contains(bot.Text("materials.notify.decided", request.PublicId), StringComparison.Ordinal));
        Assert.Contains(bot.Text("materials.decided.day", "Цемент М500", "28.09"), told, StringComparison.Ordinal);
        Assert.Empty(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
    }

    /// <summary>
    /// The card that arrived by itself becomes the record of the decision on every phone it reached — not only the
    /// copy the queue drew. Until 2026-09-28 it kept offering ✅ and ❌ after the decision, and after the foreman
    /// withdrew the request.
    /// </summary>
    [DatabaseFact]
    public async Task TheCardThatArrivedByItselfBecomesTheRecordOfTheDecisionAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(TheCardThatArrivedByItselfBecomesTheRecordOfTheDecisionAsync));
        Request approved = await bot.RequestAsync(("Цемент М500", "мішок", 20));
        Request withdrawn = await bot.RequestAsync(("Пісок річковий", "т", 5));
        await bot.DrainAsync();
        Assert.Equal(2, bot.MessagesTo(OfficeHarness.SecondAccount).Count);
        IReadOnlyList<Approval> waiting = await bot.Approvals.PendingForRoleAsync(RoleCodes.Office);

        await bot.Approvals.DecideAsync(waiting.Single(approval => approval.SubjectId == approved.Id).Id, new ApprovalDecision(ItemVerdicts.Approve), bot.Office.Id);
        await bot.Materials.CancelAsync(withdrawn.Id, bot.Foreman, CancellationToken.None);

        IReadOnlyList<(string Text, bool Buttons)> edits =
        [
            .. bot.Telegram.Edited
                .Where(static edit => edit.ChatId == OfficeHarness.SecondAccount)
                .Select(static edit => (System.Net.WebUtility.HtmlDecode(edit.Message.Text), edit.Message.InlineKeyboard is { Rows.Count: > 0 })),
        ];
        Assert.Contains(edits, edit => edit.Text.Contains(approved.PublicId, StringComparison.Ordinal)
            && edit.Text.Contains(bot.Office.FullName, StringComparison.Ordinal));
        Assert.Contains(edits, edit => edit.Text.Contains(withdrawn.PublicId, StringComparison.Ordinal)
            && edit.Text.Contains(bot.Text("approval.settled.cancelled"), StringComparison.Ordinal));
        Assert.DoesNotContain(edits, static edit => edit.Buttons);
    }

    /// <summary>
    /// ❌ on a card opened from the queue asks why, and afterwards the office is back in the queue. Until 2026-09-28
    /// the press answered «Спершу завершіть те, що почали» — the queue was the thing begun — and the only way to
    /// refuse a request was to leave the queue and press ❌ again.
    /// </summary>
    [DatabaseFact]
    public async Task ARefusalFromTheQueueAsksWhyAndComesBackToTheQueueAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(ARefusalFromTheQueueAsksWhyAndComesBackToTheQueueAsync));
        Request request = await bot.RequestAsync(("Цемент М500", "мішок", 20));
        await bot.QueueAsync();
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        await bot.TapAsync(OfficeCallbacks.Open(approval.Id));

        Assert.Null(await bot.TapAsync(ApprovalCallbacks.Reject(approval.Id)));
        Assert.Contains(bot.Platform.Texts.Resolve("approval.reason.what", bot.Office.Language), bot.Last, StringComparison.Ordinal);
        int before = bot.Messages.Count;

        await bot.SendAsync("є на складі");

        Assert.Equal(ApprovalStatuses.Rejected, (await bot.Approvals.FindAsync(approval.Id))!.Status);
        Assert.Equal(RequestStatuses.Rejected, (await bot.Requests.FindAsync(request.Id))!.Status);
        IReadOnlyList<string> after = [.. bot.Messages.Skip(before)];
        Assert.Contains(after, message => message.Contains(bot.Platform.Texts.Resolve("draft.resumed", bot.Office.Language), StringComparison.Ordinal));
        Assert.Contains(bot.Text("office.queue.waiting", "0"), bot.Last, StringComparison.Ordinal);
    }

    /// <summary>
    /// A reason is a sentence, not a document: past 500 characters the step says so and asks again, and the
    /// decision waits. Until 2026-10-02 the whole 2 000-character maximum of a step went into the row and the card.
    /// </summary>
    [DatabaseFact]
    public async Task AReasonLongerThanASentenceIsAskedForAgainAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(AReasonLongerThanASentenceIsAskedForAgainAsync));
        Request request = await bot.RequestAsync(("Цемент М500", "мішок", 20));
        await bot.QueueAsync();
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        await bot.TapAsync(ApprovalCallbacks.Reject(approval.Id));

        await bot.SendAsync(new string('є', ApprovalReasonFlow.MaximumLength + 1));

        Assert.Contains(
            bot.Platform.Texts.Resolve("approval.reason.long", bot.Office.Language, ApprovalReasonFlow.MaximumLength),
            bot.Last,
            StringComparison.Ordinal);
        Assert.True((await bot.Approvals.FindAsync(approval.Id))!.IsOpen);
        Assert.Equal(RequestStatuses.New, (await bot.Requests.FindAsync(request.Id))!.Status);

        await bot.SendAsync(new string('є', ApprovalReasonFlow.MaximumLength));
        Assert.Equal(ApprovalStatuses.Rejected, (await bot.Approvals.FindAsync(approval.Id))!.Status);
    }

    /// <summary>
    /// ❌ on a second card while the first card's reason is still unwritten: the second reason is asked for, and the
    /// queue the office started from is still what it comes back to — the first reason flow is replaced, not stacked.
    /// </summary>
    [DatabaseFact]
    public async Task ASecondRefusalBeforeTheFirstReasonStillComesBackToTheQueueAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(ASecondRefusalBeforeTheFirstReasonStillComesBackToTheQueueAsync));
        await bot.RequestAsync(("Цемент М500", "мішок", 20));
        await bot.RequestAsync(("Пісок річковий", "т", 5));
        await bot.QueueAsync();
        IReadOnlyList<Approval> waiting = await bot.Approvals.PendingForRoleAsync(RoleCodes.Office);
        Assert.Equal(2, waiting.Count);

        await bot.TapAsync(ApprovalCallbacks.Reject(waiting[0].Id));
        Assert.Null(await bot.TapAsync(ApprovalCallbacks.Reject(waiting[1].Id)));
        int before = bot.Messages.Count;
        await bot.SendAsync("привеземо з іншого об'єкта");

        // The reason went to the second card, the first is still waiting, and the queue is back on screen.
        Assert.Equal(ApprovalStatuses.Rejected, (await bot.Approvals.FindAsync(waiting[1].Id))!.Status);
        Assert.True((await bot.Approvals.FindAsync(waiting[0].Id))!.IsOpen);
        Assert.Contains(bot.Messages.Skip(before), message => message.Contains(bot.Platform.Texts.Resolve("draft.resumed", bot.Office.Language), StringComparison.Ordinal));
        Assert.Contains(bot.Text("office.queue.waiting", "1"), bot.Last, StringComparison.Ordinal);
    }

    /// <summary>
    /// «📅 Дата доставки» reads a day ahead: on 28 December «05.01» is next January, and a date that has already passed
    /// is refused as a slip. Until 2026-09-28 the step read days the way a receipt does — the most recent one — and
    /// «05.01» became a delivery expected eleven months ago. Since 2026-10-13 the screen is the decision flow's
    /// (plan/15 §10), opened by ✅ on the request's card; «🚚 Позначити замовленим» is gone with the office's menu.
    /// </summary>
    [DatabaseFact]
    public async Task AnExpectedDayIsReadAheadAndAPassedOneIsRefusedAsync()
    {
        ControllableClock clock = new(new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero));
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(AnExpectedDayIsReadAheadAndAPassedOneIsRefusedAsync), clock);
        Request request = await bot.RequestAsync(("Цемент М500", "мішок", 20));
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        DateOnly today = IBK.Bots.Core.Localization.Formats.Today(bot.Clock);

        Assert.Null(await bot.TapAsync(ApprovalCallbacks.Approve(approval.Id)));
        await bot.SendAsync("20.12.2026");
        Assert.Contains(bot.Text("materials.ordered.date.past", IBK.Bots.Core.Localization.Formats.Day(today.AddDays(3))), bot.Last, StringComparison.Ordinal);

        await bot.SendAsync("05.01");
        Request ordered = (await bot.Requests.FindAsync(request.Id))!;
        Assert.Equal(new DateOnly(2027, 1, 5), ordered.Items[0].ExpectedDate);
        Assert.Equal(RequestStatuses.Ordered, ordered.Status);
    }

    /// <summary>
    /// A line something has already been posted against is not the foreman's to take back, even when nobody marked
    /// it ordered — the office may post a delivery straight after approving. Until 2026-09-28 ❌ on the request took
    /// it back with the rest, the delivered bags and all.
    /// </summary>
    [DatabaseFact]
    public async Task ALineWithADeliveryIsNotTakenBackWithItsRequestAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(ALineWithADeliveryIsNotTakenBackWithItsRequestAsync));
        Request request = await bot.RequestAsync(("Цемент М500", "мішок", 20), ("Пісок річковий", "т", 5));
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        await bot.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), bot.Office.Id);

        await bot.StartOperationAsync("materials.manual_delivery");
        await bot.SendAsync(bot.Buttons.First(caption => caption.Contains("Цемент", StringComparison.Ordinal)));
        await bot.SendAsync("12");

        // The price is compulsory unless an administrator said otherwise, and the screen says so rather than
        // offering a ⏭ that is not there (until 2026-09-28 it read «Введіть суму або пропустіть»).
        Assert.Contains(bot.Text("materials.manual.price.next_required"), bot.Last, StringComparison.Ordinal);
        Assert.DoesNotContain(bot.Text("materials.manual.price.next"), bot.Last, StringComparison.Ordinal);
        Assert.DoesNotContain(bot.Text("materials.manual.price.skip"), bot.Buttons);

        await bot.SendAsync("152,50");

        // A supplier longer than its column is refused where it is typed, not after the document was created
        // (until 2026-10-02 the write failed and a D-number was burnt).
        await bot.SendAsync(new string('Б', DeliveryLimits.SupplierLength + 1) + ", РН-4512");
        Assert.Contains(
            bot.Text("materials.manual.doc.long", DeliveryLimits.SupplierLength, DeliveryLimits.DocNoLength),
            bot.Last,
            StringComparison.Ordinal);
        Assert.Equal(RequestStatuses.Approved, (await bot.Requests.FindAsync(request.Id))!.Items[0].Status);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM materials.deliveries"));

        await bot.SendAsync("Будпостач, РН-4512");
        await bot.ArrivedAsync();
        Assert.Equal(RequestStatuses.Partial, (await bot.Requests.FindAsync(request.Id))!.Items[0].Status);

        Assert.Equal(
            bot.Platform.Texts.Resolve("materials.toast.cancelled", bot.Foreman.Language),
            await bot.Materials.CancelAsync(request.Id, bot.Foreman, CancellationToken.None));

        Request after = (await bot.Requests.FindAsync(request.Id))!;
        Assert.Equal([RequestStatuses.Partial, RequestStatuses.Cancelled], after.Items.Select(static item => item.Status));
        Assert.Null(after.Items[0].CancelledAt);
    }

    /// <summary>Money is rounded to the kopeck, halves away from zero — not cut off: 1,5 × 3,33 ₴ is 5,00 ₴, not 4,99 ₴ (as it was until 2026-10-02).</summary>
    [DatabaseFact]
    public async Task AManualDeliverysSumIsRoundedNotCutOffAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(AManualDeliverysSumIsRoundedNotCutOffAsync));
        Request request = await bot.RequestAsync(("Пісок річковий", "т", 5));
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        await bot.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), bot.Office.Id);

        await bot.StartOperationAsync("materials.manual_delivery");
        await bot.SendAsync(bot.Buttons.First(caption => caption.Contains("Пісок", StringComparison.Ordinal)));
        await bot.SendAsync("1,5");
        await bot.SendAsync("3,33");
        await bot.SendAsync("Будпостач, РН-1");
        await bot.ArrivedAsync();

        Assert.Equal(RequestStatuses.Partial, (await bot.Requests.FindAsync(request.Id))!.Items[0].Status);
        Assert.Equal(500, await bot.CountAsync("SELECT total_doc_kop FROM materials.deliveries"));
        Assert.Equal(500, await bot.CountAsync("SELECT sum_kop FROM materials.delivery_items"));
    }

    /// <summary>
    /// Two estimators open «📅 Дата доставки» on the same request (plan/25 §10): the first date wins, and the second
    /// one's date writes nothing and says who was first.
    /// </summary>
    [DatabaseFact]
    public async Task TwoEstimatorsChoosingAtOnceGetOneDecisionAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(TwoEstimatorsChoosingAtOnceGetOneDecisionAsync));
        Request request = await bot.RequestAsync(("Цемент М500", "мішок", 20));
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));

        Assert.Null(await bot.TapAsync(ApprovalCallbacks.Approve(approval.Id)));
        Assert.Null(await bot.TapAsAsync(ApprovalCallbacks.Approve(approval.Id), OfficeHarness.SecondAccount));
        await bot.SendAsync(bot.Text("materials.ordered.date.in3", "24.09"));
        await bot.SendAsAsync(bot.Text("materials.ordered.date.in7", "28.09"), OfficeHarness.SecondAccount);

        Request after = (await bot.Requests.FindAsync(request.Id))!;
        Assert.Equal(new DateOnly(2026, 9, 24), Assert.Single(after.Items).ExpectedDate);
        Assert.Equal(bot.Office.Id, (await bot.Approvals.FindAsync(approval.Id))!.DecidedBy);
        Assert.Contains(bot.MessagesTo(OfficeHarness.SecondAccount), message => message.Contains(bot.Office.FullName, StringComparison.Ordinal));
    }

    [DatabaseFact]
    public async Task TheSecondOfficeUserIsToldItIsAlreadyDecidedAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(TheSecondOfficeUserIsToldItIsAlreadyDecidedAsync));
        await bot.RequestAsync(("Цемент М500", "мішок", 20));

        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        Assert.Null(await bot.TapAsync(ApprovalCallbacks.Approve(approval.Id)));
        await bot.SendAsync(bot.Text("materials.ordered.date.in3", "24.09"));

        string? toast = await bot.TapAsAsync(ApprovalCallbacks.Approve(approval.Id), OfficeHarness.SecondAccount);
        Assert.NotNull(toast);
        Assert.Contains(bot.Office.FullName, toast, StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task ARejectionWithoutAReasonIsImpossibleAndTheReasonReachesFhtForemanAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(ARejectionWithoutAReasonIsImpossibleAndTheReasonReachesFhtForemanAsync));
        Request request = await bot.RequestAsync(("Цемент М500", "мішок", 20));
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));

        // ❌ does not decide anything: Core opens the conversation that asks why.
        await bot.TapAsync(ApprovalCallbacks.Reject(approval.Id));
        Assert.True((await bot.Approvals.FindAsync(approval.Id))!.IsOpen);

        await bot.SendAsync("є на складі");
        bot.Clock.Advance(TimeSpan.FromMinutes(2));
        await bot.DeliverAsync();

        Approval decided = (await bot.Approvals.FindAsync(approval.Id))!;
        Assert.Equal(ApprovalStatuses.Rejected, decided.Status);
        Assert.Equal(RequestStatuses.Rejected, (await bot.Requests.FindAsync(request.Id))!.Status);
        Assert.Contains(bot.MessagesTo(OfficeHarness.ForemanAccount), message => message.Contains("є на складі", StringComparison.Ordinal));
    }

    [DatabaseFact]
    public async Task TheSubMenuOffersWhatTheOtherModulesRegisteredForThisRoleAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(TheSubMenuOffersWhatTheOtherModulesRegisteredForThisRoleAsync));

        await bot.OpenAsync();

        // The office module names none of these; they arrive through the operations registry of part 09 — and only
        // the ones allowed to the office role: the estimator's menu is four buttons (owner, 2026-10-13), and what
        // an administrator alone may do is on ⚙️ Адмін.
        Assert.Equal(
            [bot.Text("office.menu.queue"), bot.Text("materials.op.import_sheet"), bot.Text("materials.op.import_act"), bot.Text("materials.op.report")],
            [.. bot.Buttons.Where(caption => caption != bot.Text(ScreenRenderer.BackKey) && caption != bot.Text(ScreenRenderer.MenuKey))]);
        Assert.DoesNotContain(bot.Text("materials.op.manual_delivery"), bot.Buttons);
        Assert.DoesNotContain(bot.Text("materials.op.close_request"), bot.Buttons);
        Assert.DoesNotContain(bot.Text("materials.op.request_limit"), bot.Buttons);
        Assert.DoesNotContain(bot.Text("report.menu"), bot.Buttons);

        // Typing an administrator's button sets nothing in motion: the person is still on the office's menu.
        await bot.SendAsync(bot.Text("materials.op.request_limit"));
        DraftState still = Assert.IsType<DraftState>(bot.Platform.Drafts.Peek(bot.Platform.Bots.Require(OfficeHarness.Bot), OfficeHarness.Account));
        Assert.Equal((ReviewFlow.FlowCode, ReviewFlow.MenuStepCode), (still.FlowCode, still.StepCode));
    }

    [DatabaseFact]
    public async Task ChoosingAnOperationHandsThePersonToItsOwnFlowAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(ChoosingAnOperationHandsThePersonToItsOwnFlowAsync));
        await bot.OpenAsync();

        await bot.SendAsync(bot.Text("materials.op.import_sheet"));

        // The materials flow's screen, not the office's: the handover is real, not a message about one. The office
        // user has one object, so the platform's picker fills it in (UI_KIT §4) and the first thing asked is the file.
        Assert.Contains(bot.Text("materials.import.what", bot.Site.Name), bot.Last, StringComparison.Ordinal);
        Assert.DoesNotContain(bot.Text("object.what"), bot.Last, StringComparison.Ordinal);
    }

    /// <summary>
    /// 📈 Звіти is Core's engine, offered by this module as an operation of the administrator's (plan/19 §7; since
    /// 2026-10-13 not of the estimator's, whose report is «📊 Звіт по матеріалах»). The registry still knows it, the
    /// office role is not on it, and the estimator's menu does not show it.
    /// </summary>
    [DatabaseFact]
    public async Task TheReportsEngineIsTheAdministratorsOperationNotTheEstimatorsAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(TheReportsEngineIsTheAdministratorsOperationNotTheEstimatorsAsync));
        ModuleOperationsRegistry operations = bot.Platform.Services.GetRequiredService<ModuleOperationsRegistry>();

        IModuleOperation engine = Assert.Single(operations.All, static operation => operation.Code == "office.reports");
        Assert.Equal([RoleCodes.Admin], engine.AllowedRoles);
        Assert.DoesNotContain(operations.For(bot.Office), static operation => operation.Code == "office.reports");

        await bot.OpenAsync();
        Assert.DoesNotContain(bot.Text("report.menu"), bot.Buttons);
    }

    [DatabaseFact]
    public async Task AForemanNeverSeesTheOfficeEntryAndItsButtonsDoNothingForHimAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(AForemanNeverSeesTheOfficeEntryAndItsButtonsDoNothingForHimAsync));
        Request request = await bot.RequestAsync(("Цемент М500", "мішок", 20));
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));

        await bot.SendAsAsync("/start", OfficeHarness.ForemanAccount);
        IReadOnlyList<string> menu = bot.MessagesTo(OfficeHarness.ForemanAccount);
        Assert.DoesNotContain(menu, message => message.Contains(bot.Text(OfficeTexts.Menu), StringComparison.Ordinal));

        // And an id he got from somewhere draws nothing and leaves a line for the monitoring group.
        string? toast = await bot.TapAsAsync(OfficeCallbacks.Open(approval.Id), OfficeHarness.ForemanAccount);
        Assert.Equal(bot.Platform.Texts.Resolve("callback.expired", bot.Foreman.Language), toast);
        Assert.DoesNotContain(bot.MessagesTo(OfficeHarness.ForemanAccount), message => message.Contains(request.PublicId, StringComparison.Ordinal));
        Assert.True((await bot.Approvals.FindAsync(approval.Id))!.IsOpen);

        // Nor do ❌ and ✏️ on a card forwarded to him: refused where ✅ is refused, before any conversation of his is put
        // aside and he is asked why (until 2026-10-02 the reason flow opened for whoever pressed).
        int messages = bot.MessagesTo(OfficeHarness.ForemanAccount).Count;
        string notYours = bot.Platform.Texts.Resolve("approval.not_yours", bot.Foreman.Language);
        Assert.Equal(notYours, await bot.TapAsAsync(ApprovalCallbacks.Reject(approval.Id), OfficeHarness.ForemanAccount));
        Assert.Equal(notYours, await bot.TapAsAsync(ApprovalCallbacks.Correct(approval.Id), OfficeHarness.ForemanAccount));
        Assert.Equal(messages, bot.MessagesTo(OfficeHarness.ForemanAccount).Count);
        Assert.Null(bot.Platform.Drafts.Peek(bot.Platform.Bots.Require(OfficeHarness.Bot), OfficeHarness.ForemanAccount));
        Assert.True((await bot.Approvals.FindAsync(approval.Id))!.IsOpen);
    }

    [DatabaseFact]
    public async Task AManualDeliveryEnteredByTheOfficeCountsAsDeliveredAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(AManualDeliveryEnteredByTheOfficeCountsAsDeliveredAsync));
        Request request = await bot.RequestAsync(("Цемент М500", "мішок", 20));

        // It has to be approved and ordered before anything can arrive against it.
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        await bot.Approvals.DecideAsync(
            approval.Id,
            new ApprovalDecision(ItemVerdicts.Approve, null, [new ItemVerdict(request.Items[0].Id, ItemVerdicts.Approve, null, new Dictionary<string, string>(StringComparer.Ordinal) { [RequestDecisionFlow.OrderedChange] = "1" })]),
            bot.Office.Id);

        await bot.StartOperationAsync("materials.manual_delivery");
        // One object: the picker skips itself, and the first screen is the line to answer.
        await bot.SendAsync(bot.Buttons.First(caption => caption.Contains("Цемент", StringComparison.Ordinal)));
        await bot.SendAsync("12");
        await bot.SendAsync("152,50");
        await bot.SendAsync("Будпостач, РН-4512");

        // «Коли привезли?» (plan/15 §11 item 4): a day still ahead is refused; yesterday is the document's date.
        Assert.Contains(bot.Text("materials.manual.date"), bot.Last, StringComparison.Ordinal);
        await bot.SendAsync(Formats.Day(bot.Today.AddDays(1)) + "." + bot.Today.AddDays(1).Year.ToString(CultureInfo.InvariantCulture));
        Assert.Contains(bot.Text("materials.manual.date.future", Formats.Day(bot.Today)), bot.Last, StringComparison.Ordinal);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM materials.deliveries"));
        await bot.ArrivedAsync(bot.Today.AddDays(-1));
        await bot.DeliverAsync();

        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM materials.deliveries WHERE status = 'posted' AND source = 'office_manual'"));
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM materials.deliveries WHERE doc_date = '" + bot.Today.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "'"));
        Assert.Equal(12m, (decimal)(await DeliveredAsync(bot, request.Items[0].Id))!);
        Assert.Equal(RequestStatuses.Partial, (await bot.Requests.FindAsync(request.Id))!.Status);

        // The foreman is told, because it is his request that moved — even though the office typed it in. A status
        // event waits `notify.coalesce_seconds` for company before it goes (NOTIFICATIONS §3.5).
        bot.Clock.Advance(TimeSpan.FromMinutes(2));
        await bot.DrainAsync();
        Assert.Contains(bot.MessagesTo(OfficeHarness.ForemanAccount), message => message.Contains("РН-4512", StringComparison.Ordinal));
    }

    /// <summary>
    /// What a delivery did to the request is told line by line, in each line's own unit. Until 2026-09-28 the lines
    /// were added up: twelve bags against a request for twenty bags and five tonnes read «поставлено 12 із 25».
    /// </summary>
    [DatabaseFact]
    public async Task ADeliveryIsToldInTheUnitsOfTheLinesItFilledAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(ADeliveryIsToldInTheUnitsOfTheLinesItFilledAsync));
        Request request = await bot.RequestAsync(("Цемент М500", "мішок", 20), ("Пісок річковий", "т", 5));
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        await bot.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), bot.Office.Id);

        await bot.StartOperationAsync("materials.manual_delivery");
        await bot.SendAsync(bot.Buttons.First(caption => caption.Contains("Цемент", StringComparison.Ordinal)));
        await bot.SendAsync("12");
        await bot.SendAsync("152,50");
        await bot.SendAsync("Будпостач, РН-4512");
        await bot.ArrivedAsync();
        bot.Clock.Advance(TimeSpan.FromMinutes(2));
        await bot.DrainAsync();

        string line = bot.Platform.Texts.Resolve("materials.delivery.posted.line", bot.Foreman.Language, "Цемент М500", "12", "20", "мішок");
        string told = Assert.Single(bot.MessagesTo(OfficeHarness.ForemanAccount), message => message.Contains("РН-4512", StringComparison.Ordinal));
        Assert.Contains(bot.Platform.Texts.Resolve("materials.delivery.posted.request", bot.Foreman.Language, request.PublicId, line), told, StringComparison.Ordinal);
        Assert.DoesNotContain("Пісок", told, StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task TheDailyTallyReachesEverybodyOfTheRoleAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(TheDailyTallyReachesEverybodyOfTheRoleAsync));
        await bot.RequestAsync(("Цемент М500", "мішок", 20));
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        await bot.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), bot.Office.Id);
        await bot.RequestAsync(("Пісок річковий", "т", 5));

        // The module declares the job; when it is due is the scheduler's business and the startup check's.
        Assert.Contains(new OfficeModule().RecurringJobs, job => job.Kind == OfficeJobs.Digest);

        bot.Clock.Advance(TimeSpan.FromHours(14));
        await bot.RunJobAsync(OfficeJobs.Digest);
        await bot.DrainAsync();

        string expected = bot.Text("office.tally", "1", "0", "1");
        Assert.Contains(bot.Messages, message => message.Contains(expected, StringComparison.Ordinal));
        Assert.Contains(bot.MessagesTo(OfficeHarness.SecondAccount), message => message.Contains(expected, StringComparison.Ordinal));
        Assert.DoesNotContain(bot.MessagesTo(OfficeHarness.ForemanAccount), message => message.Contains(expected, StringComparison.Ordinal));

        // The digest is an event of the module (plan/17 §5), recorded once for the run — not once per recipient, and
        // not at all when there was nobody to send it to (declared in the catalogue and raised by nothing until 2026-10-02).
        MonitoringMessage digest = Assert.Single(bot.Platform.Monitoring.Messages, message => message.Definition.Code == OfficeEvents.Digest);
        Assert.Contains("2 office user(s)", digest.Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// «🔒 Закрити заявку» (plan/15 §10): twelve bags of twenty arrived and the sand never will — the estimator closes
    /// the request with a reason, both lines are done, the shortfall stays on the record, and the foreman is told.
    /// </summary>
    [DatabaseFact]
    public async Task ARequestDeliveredShortIsClosedByHandAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(ARequestDeliveredShortIsClosedByHandAsync));
        Request request = await bot.RequestAsync(("Цемент М500", "мішок", 20), ("Пісок річковий", "т", 5));
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        await bot.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), bot.Office.Id);

        await bot.StartOperationAsync("materials.manual_delivery");
        await bot.SendAsync(bot.Buttons.First(caption => caption.Contains("Цемент", StringComparison.Ordinal)));
        await bot.SendAsync("12");
        await bot.SendAsync("152,50");
        await bot.SendAsync(bot.Text("materials.manual.doc.skip"));
        await bot.ArrivedAsync();
        await bot.DrainAsync();

        // 🔒 Закрити заявку (an administrator's operation since 2026-10-13) → the request → what arrived, and why → 🔒 Закрити.
        await bot.StartOperationAsync("materials.close_request");
        await bot.SendAsync(Assert.Single(bot.Buttons, caption => caption.StartsWith(request.PublicId, StringComparison.Ordinal)));
        string reasonScreen = bot.Last;
        Assert.Contains(bot.Text("materials.close.line", "Цемент М500", "12", "20", "мішок"), reasonScreen, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.close.line", "Пісок річковий", "0", "5", "т"), reasonScreen, StringComparison.Ordinal);
        await bot.SendAsync("ні");
        Assert.Contains(bot.Text("materials.close.reason.hint"), bot.Last, StringComparison.Ordinal);
        await bot.SendAsync("решту не потрібно");
        Assert.Contains(bot.Text("materials.close.confirm", request.PublicId), bot.Last, StringComparison.Ordinal);
        await bot.SendAsync(bot.Text("materials.close.btn"));

        Request closed = (await bot.Requests.FindAsync(request.Id))!;
        Assert.Equal(RequestStatuses.Done, closed.Status);
        Assert.All(closed.Items, static item =>
        {
            Assert.Equal(RequestStatuses.Done, item.Status);
            Assert.NotNull(item.ClosedAt);
            Assert.Equal("решту не потрібно", item.CloseReason);
        });
        Assert.Equal(2, await bot.CountAsync("SELECT count(*) FROM materials.request_events WHERE event = 'closed'"));
        Assert.Equal(12m, (decimal)(await DeliveredAsync(bot, request.Items[0].Id))!);
        Assert.Contains(bot.MessagesTo(OfficeHarness.Account), message => message.Contains(bot.Text("materials.close.done", request.PublicId), StringComparison.Ordinal));

        // Nothing is left to close, and the foreman reads why and what arrived.
        await bot.StartOperationAsync("materials.close_request");
        Assert.Contains(bot.Text("materials.close.empty"), bot.Last, StringComparison.Ordinal);
        bot.Clock.Advance(TimeSpan.FromMinutes(2));
        await bot.DrainAsync();
        string told = Assert.Single(bot.MessagesTo(OfficeHarness.ForemanAccount), message => message.Contains("🔒", StringComparison.Ordinal));
        Assert.Contains("решту не потрібно", told, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.close.line", "Цемент М500", "12", "20", "мішок"), told, StringComparison.Ordinal);
    }

    private static async Task<object?> DeliveredAsync(OfficeHarness bot, long requestItemId)
    {
        await using Npgsql.NpgsqlConnection connection = await bot.Platform.OpenOwnerAsync();
        await using Npgsql.NpgsqlCommand command = new(
            $"SELECT qty_delivered FROM materials.v_request_items WHERE id = {requestItemId.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            connection);
        return await command.ExecuteScalarAsync();
    }
}
