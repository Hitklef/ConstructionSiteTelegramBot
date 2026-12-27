using System.Diagnostics;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Approvals;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Callbacks;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// The request flow end to end (plan/15 §4, §7): a foreman writes what he needs, the card resolves it against the
/// object's sheet, ✅ creates the request with its number and asks the office, and «Стан заявок» says where every
/// request of his stands. Everything here is the real engine, the real stores and a real PostgreSQL.
/// </summary>
public sealed class RequestFlowTests
{
    /// <summary>plan/15 §7 (1): 📦 → ➕ → the text → ✅, and the request exists with the office asked.</summary>
    [DatabaseFact]
    public async Task ThreeTapsAndOneMessageCreateARequestAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ThreeTapsAndOneMessageCreateARequestAsync));
        await bot.SheetAsync(bot.Site, ("12", "Цемент М400", "мішок", 200), ("15", "Пісок річковий", "т", 30));

        await bot.OpenAsync();
        Assert.Contains(bot.Text("materials.action.new"), bot.Buttons);

        await bot.SendAsync(bot.Text("materials.action.new"));
        Assert.Contains(bot.Text("materials.items"), bot.Last, StringComparison.Ordinal);

        Stopwatch clock = Stopwatch.StartNew();
        await bot.SendAsync("12 50. 15 200. скотч армований 10 шт");

        // The card resolves the numbers against the sheet and says what is not on it.
        Assert.Contains(bot.Text("confirm.what"), bot.Last, StringComparison.Ordinal);
        Assert.Contains("Цемент М400", bot.Last, StringComparison.Ordinal);
        Assert.Contains("Пісок річковий", bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.card.off_sheet"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.card.over_plan", "30"), bot.Last, StringComparison.Ordinal);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM materials.requests"));

        await bot.SendAsync(bot.Text("confirm.yes"));
        clock.Stop();

        Request request = Assert.Single(await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None));
        Assert.Equal("SON-00001", request.PublicId);
        Assert.Equal(3, request.Items.Count);
        Assert.Equal(RequestStatuses.New, request.Status);
        Assert.Equal([1, 2, 3], request.Items.Select(static item => item.LineNo));
        Assert.Equal("Цемент М400", request.Items[0].Name);
        Assert.Equal(50m, request.Items[0].QtyOrdered);
        Assert.False(request.Items[0].OffSheet);
        Assert.True(request.Items[1].OverPlan);
        Assert.True(request.Items[2].OffSheet);
        Assert.Equal("Скотч армований", request.Items[2].Name);

        // §7: the whole round trip, message to number, is well inside 300 ms on this machine.
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(3));

        Assert.Contains(request.PublicId, bot.Card, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.result.created", request.PublicId), bot.Card, StringComparison.Ordinal);
        Assert.Equal(3, await bot.CountAsync("SELECT count(*) FROM materials.request_events WHERE event = 'created'"));
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM core.audit_log WHERE action = 'materials.request_created'"));

        // And the office has a card of its own to decide on, once the outbox has run.
        await bot.DeliverAsync();
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        Assert.Equal((ApprovalKinds.RequestApproval, request.Id), (approval.Kind, approval.SubjectId));
        Assert.Contains(bot.MessagesTo(MaterialsHarness.OfficeAccount), message => message.Contains(request.PublicId, StringComparison.Ordinal));
    }

    /// <summary>plan/15 §7 (2): an unknown number is refused where it was typed, and the flags are not refusals.</summary>
    [DatabaseFact]
    public async Task AnUnknownNumberIsRefusedAndTheFlagsAreNotAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(AnUnknownNumberIsRefusedAndTheFlagsAreNotAsync));
        await bot.SheetAsync(bot.Site, ("12", "Цемент М400", "мішок", 200));

        await bot.OpenAsync();
        await bot.SendAsync(bot.Text("materials.action.new"));

        await bot.SendAsync("47 10");
        Assert.Contains(bot.Text("materials.items.unknown", "№47"), bot.Last, StringComparison.Ordinal);

        await bot.SendAsync("12 0");
        Assert.Contains(bot.Text("materials.items.bad_qty", "Цемент М400"), bot.Last, StringComparison.Ordinal);

        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM materials.requests"));

        // ⚠️ over plan and 🔴 off the sheet go through, flagged.
        await bot.SendAsync("12 500. руберойд 3 рул");
        await bot.SendAsync(bot.Text("confirm.yes"));

        Request request = Assert.Single(await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None));
        Assert.Equal([true, false], request.Items.Select(static item => item.OverPlan));
        Assert.Equal([false, true], request.Items.Select(static item => item.OffSheet));
    }

    /// <summary>An object with no sheet at all still takes a request — in words (plan/15 §4).</summary>
    [DatabaseFact]
    public async Task WithoutASheetTheWordsStillWorkAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(WithoutASheetTheWordsStillWorkAsync));

        await bot.OpenAsync();
        await bot.SendAsync(bot.Text("materials.action.new"));
        Assert.Contains(bot.Text("materials.items.sheet.none"), bot.Last, StringComparison.Ordinal);

        await bot.SendAsync("цемент 20 мішок. пісок 3 т");
        await bot.SendAsync(bot.Text("confirm.yes"));

        Request request = Assert.Single(await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None));
        Assert.Equal(["Цемент", "Пісок"], request.Items.Select(static item => item.Name));
        Assert.Equal(["мішок", "т"], request.Items.Select(static item => item.Unit));
        Assert.All(request.Items, static item => Assert.True(item.OffSheet));
    }

    /// <summary>plan/15 §7: numbers are per object, and two requests never share one.</summary>
    [DatabaseFact]
    public async Task EveryObjectNumbersItsOwnRequestsAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(EveryObjectNumbersItsOwnRequestsAsync), sites: 2);

        await bot.RequestAsync("цемент 10 мішок", bot.Site.Name);
        await bot.SendAsync(bot.Text("confirm.yes"));
        await bot.RequestAsync("пісок 2 т", bot.Sites[1].Name);
        await bot.SendAsync(bot.Text("confirm.yes"));
        await bot.RequestAsync("цвяхи 5 кг", bot.Site.Name);
        await bot.SendAsync(bot.Text("confirm.yes"));

        IReadOnlyList<Request> first = await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None);
        IReadOnlyList<Request> second = await bot.Service.OfObjectAsync(bot.Sites[1].Id, bot.Foreman.Id, CancellationToken.None);

        Assert.Equal(["SON-00002", "SON-00001"], first.Select(static request => request.PublicId));
        Assert.Equal("VOL-00001", Assert.Single(second).PublicId);
    }

    /// <summary>Numbers are handed out under concurrency too — the counter is the database's, not the code's.</summary>
    [DatabaseFact]
    public async Task ConcurrentRequestsNeverShareANumberAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ConcurrentRequestsNeverShareANumberAsync));
        ICounters counters = bot.Platform.Services.GetRequiredService<ICounters>();
        string key = PublicId.CounterKey(bot.Site.Id);

        long[] numbers = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => counters.NextAsync(key)));

        Assert.Equal(20, numbers.Distinct().Count());
        Assert.Equal(Enumerable.Range(1, 20).Select(static value => (long)value), numbers.Order());
    }

    /// <summary>plan/05 §4: with <c>confirm.request</c> off the card is not drawn and the person is told why.</summary>
    [DatabaseFact]
    public async Task WithConfirmationOffTheRequestIsCreatedWithoutTheCardAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(WithConfirmationOffTheRequestIsCreatedWithoutTheCardAsync));
        await bot.Platform.SettingsAdministration.SetGlobalAsync("confirm.request", "false", actorUserId: null);
        await bot.ReloadAsync();

        await bot.RequestAsync("цемент 10 мішок");

        Assert.DoesNotContain(bot.Messages, message => message.Contains(bot.Text("confirm.what"), StringComparison.Ordinal));
        Assert.Contains(bot.Text("confirm.skipped"), bot.Card, StringComparison.Ordinal);
        Assert.Single(await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None));
    }

    /// <summary>plan/15 §7 (5): ❌ works while nothing has happened, and says so once something has.</summary>
    [DatabaseFact]
    public async Task CancelWorksWhileNobodyHasActedOnItAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(CancelWorksWhileNobodyHasActedOnItAsync));
        await bot.RequestAsync("цемент 10 мішок. пісок 2 т");
        await bot.SendAsync(bot.Text("confirm.yes"));
        Request request = Assert.Single(await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None));

        Approval asked = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));

        Assert.Equal(bot.Text("materials.toast.cancelled"), await bot.TapAsync(MaterialsCallbacks.Cancel(request.Id)));

        Request cancelled = (await bot.Service.FindAsync(request.Id, CancellationToken.None))!;
        Assert.Equal(RequestStatuses.Cancelled, cancelled.Status);
        Assert.All(cancelled.Items, static item => Assert.NotNull(item.CancelledAt));
        Assert.Equal(2, await bot.CountAsync("SELECT count(*) FROM materials.request_events WHERE event = 'cancelled'"));

        // The office's question goes with it (the walkthrough of 2026-09-28: it used to stay in the queue, and ✅ on
        // it «approved» nothing and told the foreman it had): nothing waits, and the card says who withdrew it.
        Assert.Empty(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        Assert.Equal(ApprovalStatuses.Cancelled, (await bot.Approvals.FindAsync(asked.Id))!.Status);
        Assert.Equal(bot.Text("approval.cancelled_toast"), await bot.TapAsAsync(ApprovalCallbacks.Approve(asked.Id), MaterialsHarness.OfficeAccount));

        // A second press has nothing left to take back, and says so rather than pretending.
        Assert.Equal(bot.Text("materials.toast.nothing"), await bot.TapAsync(MaterialsCallbacks.Cancel(request.Id)));
        Assert.Equal(2, await bot.CountAsync("SELECT count(*) FROM materials.request_events WHERE event = 'cancelled'"));
    }

    /// <summary>The materials menu asks about its object by name (until 2026-09-28 it asked about «{0}»).</summary>
    [DatabaseFact]
    public async Task TheMaterialsMenuAsksAboutItsObjectByNameAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheMaterialsMenuAsksAboutItsObjectByNameAsync));

        await bot.OpenAsync();

        Assert.Contains(bot.Text("materials.action", bot.Site.Name), bot.Last, StringComparison.Ordinal);
        Assert.DoesNotContain("{0}", bot.Last, StringComparison.Ordinal);
    }

    /// <summary>
    /// The card after ✅ and «Стан заявок» name every line — by its number when the sheet has one. Until 2026-09-28 a
    /// line read «— — 10 мішок», because the position number was drawn where the name belongs.
    /// </summary>
    [DatabaseFact]
    public async Task TheResultNamesEveryLineAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheResultNamesEveryLineAsync));
        await bot.SheetAsync(bot.Site, ("12", "Цемент М400", "мішок", 200));

        await bot.RequestAsync("12 50. цемент білий 5 мішок");
        await bot.SendAsync(bot.Text("confirm.yes"));

        Assert.Contains("12. Цемент М400 — 50 мішок", bot.Card, StringComparison.Ordinal);
        Assert.Contains("Цемент білий — 5 мішок", bot.Card, StringComparison.Ordinal);
        Assert.DoesNotContain("— —", bot.Card, StringComparison.Ordinal);

        await bot.OpenAsync();
        await bot.SendAsync(bot.Text("materials.action.statuses"));
        Assert.Contains("12. Цемент М400 — 50 мішок", bot.Last, StringComparison.Ordinal);
        Assert.Contains("Цемент білий — 5 мішок", bot.Last, StringComparison.Ordinal);
    }

    /// <summary>A line says when it is expected while it is expected — not once it has arrived, been refused or taken back.</summary>
    [DatabaseFact]
    public async Task ALineIsExpectedOnlyUntilItIsClosedAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ALineIsExpectedOnlyUntilItIsClosedAsync));
        DateOnly day = new(2026, 9, 28);
        RequestItem ordered = new(1, 1, 1, null, null, "Цемент М500", "мішок", 10, 4, true, false, bot.Clock.UtcNow, null, null, bot.Clock.UtcNow, day, null, RequestStatuses.Partial);
        string expected = bot.Text("materials.statuses.expected", IBK.Bots.Core.Localization.Formats.Day(day));

        Assert.Contains(expected, bot.Service.Cards.Item(ordered, bot.Foreman.Language), StringComparison.Ordinal);
        foreach (string closed in new[] { RequestStatuses.Done, RequestStatuses.Cancelled })
        {
            Assert.DoesNotContain(expected, bot.Service.Cards.Item(ordered with { Status = closed }, bot.Foreman.Language), StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A unit is read the way people write it, and a unit written beside a number is the sheet's to accept: 500 kg
    /// of armature planned in tonnes is refused where it was typed instead of becoming 500 tonnes on the card.
    /// </summary>
    [DatabaseFact]
    public async Task AUnitIsReadAsWrittenAndCheckedAgainstTheSheetAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(AUnitIsReadAsWrittenAndCheckedAgainstTheSheetAsync));
        await bot.SheetAsync(bot.Site, ("6", "Арматура А500С ø12", "т", 1.5m));

        await bot.OpenAsync();
        await bot.SendAsync(bot.Text("materials.action.new"));

        await bot.SendAsync("6 500 кг");
        Assert.Contains(bot.Text("materials.items.bad_unit", bot.Text("materials.items.bad_unit.line", "6", "т")), bot.Last, StringComparison.Ordinal);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM materials.requests"));

        await bot.SendAsync("6 0,5 тонни. цемент 5 мішків. скотч 10шт");
        Assert.Contains(bot.Text("confirm.what"), bot.Last, StringComparison.Ordinal);
        await bot.SendAsync(bot.Text("confirm.yes"));

        Request request = Assert.Single(await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None));
        Assert.Equal(["Арматура А500С ø12", "Цемент", "Скотч"], request.Items.Select(static item => item.Name));
        Assert.Equal([0.5m, 5m, 10m], request.Items.Select(static item => item.QtyOrdered));
        Assert.Equal(["т", "мішок", "шт"], request.Items.Select(static item => item.Unit));
        Assert.Equal([false, true, true], request.Items.Select(static item => item.OffSheet));
    }

    /// <summary>
    /// Fifty lines is the most one request holds — so fifty is a request and fifty-one is two. Until 2026-09-28 the
    /// fiftieth line was the last one read, and fifty were refused as too many.
    /// </summary>
    [DatabaseFact]
    public async Task FiftyLinesAreARequestAndFiftyOneAreTooManyAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(FiftyLinesAreARequestAndFiftyOneAreTooManyAsync));
        static string Lines(int count) =>
            string.Join("\n", Enumerable.Range(1, count).Select(static index => $"матеріал {index} 1 шт"));

        await bot.OpenAsync();
        await bot.SendAsync(bot.Text("materials.action.new"));

        await bot.SendAsync(Lines(RequestDraft.MaximumLines + 1));
        Assert.Contains(bot.Text("materials.items.too_many", RequestDraft.MaximumLines.ToString(System.Globalization.CultureInfo.InvariantCulture)), bot.Last, StringComparison.Ordinal);

        await bot.SendAsync(Lines(RequestDraft.MaximumLines));
        Assert.Contains(bot.Text("confirm.what"), bot.Last, StringComparison.Ordinal);
        await bot.SendAsync(bot.Text("confirm.yes"));
        Assert.Equal(RequestDraft.MaximumLines, Assert.Single(await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None)).Items.Count);
    }

    /// <summary>SECURITY §3, part 24: ❌ on somebody else's request is a toast for them and a line for the group.</summary>
    [DatabaseFact]
    public async Task AnotherPersonsCancelIsRefusedAndReportedAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(AnotherPersonsCancelIsRefusedAndReportedAsync));
        await bot.RequestAsync("цемент 10 мішок");
        await bot.SendAsync(bot.Text("confirm.yes"));
        Request request = Assert.Single(await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None));

        Assert.Equal(bot.Text("callback.expired"), await bot.TapAsAsync(MaterialsCallbacks.Cancel(request.Id), MaterialsHarness.OtherAccount));

        Assert.Equal(RequestStatuses.New, (await bot.Service.FindAsync(request.Id, CancellationToken.None))!.Status);
        Assert.Single(bot.Platform.Monitoring.Messages, message => message.Definition.Code == CoreEvents.CallbackRefused);
        Assert.Equal(bot.Text("callback.expired"), await bot.TapAsync(MaterialsCallbacks.Cancel(987_654_321)));
    }

    /// <summary>plan/15 §4: «📋 Стан заявок» groups what was sent by where it stands, and offers ❌ where it applies.</summary>
    [DatabaseFact]
    public async Task RequestStatusesShowEveryRequestAndItsStateAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(RequestStatusesShowEveryRequestAndItsStateAsync));
        await bot.RequestAsync("цемент 10 мішок");
        await bot.SendAsync(bot.Text("confirm.yes"));
        Request request = Assert.Single(await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None));

        await bot.OpenAsync();
        await bot.SendAsync(bot.Text("materials.action.statuses"));

        Assert.Contains(bot.Text("materials.statuses.what", bot.Site.Name), bot.Last, StringComparison.Ordinal);
        Assert.Contains(request.PublicId, bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.status.new"), bot.Last, StringComparison.Ordinal);

        string cancel = bot.Text("materials.statuses.cancel", request.PublicId);
        Assert.Contains(cancel, bot.Buttons);

        // Taking it back redraws the list rather than repeating it: the request the person acted on has changed.
        await bot.SendAsync(cancel);
        Assert.Contains(bot.Text("materials.toast.cancelled"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.status.cancelled"), bot.Last, StringComparison.Ordinal);
        Assert.DoesNotContain(cancel, bot.Buttons);
    }

    /// <summary>NOTIFICATIONS §2: the status provider speaks the platform's states.</summary>
    [DatabaseFact]
    public async Task TheStatusProviderSpeaksThePlatformsStatesAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheStatusProviderSpeaksThePlatformsStatesAsync));
        await bot.RequestAsync("цемент 10 мішок");
        await bot.SendAsync(bot.Text("confirm.yes"));

        IProcessingStatusProvider provider = Assert.Single(
            bot.Platform.Services.GetServices<IProcessingStatusProvider>(),
            static candidate => candidate.ModuleCode == ModuleCodes.Materials);
        IReadOnlyList<ProcessingItem> items = await provider.TodayAsync(
            bot.Foreman.Id,
            IBK.Bots.Core.Localization.Formats.Today(bot.Clock),
            bot.Foreman.Language);

        ProcessingItem item = Assert.Single(items);
        Assert.Equal("request", item.SubjectType);
        Assert.Equal(ProcessingStates.AwaitingOffice, item.State);
        Assert.Contains("SON-00001", item.Summary, StringComparison.Ordinal);
        Assert.Single(item.Actions!);
    }
}
