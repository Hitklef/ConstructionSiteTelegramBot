using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Approvals;
using IBK.Bots.Core.Localization;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// The estimator approves a request by giving it a date (plan/15 §10, plan/25 §10, 2026-10-07): «📅 Дата доставки» on
/// the card opens a conversation, one date for the whole request or one per line, and the one decision it ends in
/// approves and orders every line it names. The foreman hears the dates. All of it through the real engine, Core's
/// approvals and PostgreSQL.
/// </summary>
public sealed class RequestDecisionTests
{
    [DatabaseFact]
    public async Task OneDateForTheWholeRequestApprovesAndOrdersEveryLineAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(OneDateForTheWholeRequestApprovesAndOrdersEveryLineAsync));
        (Request request, Approval approval) = await RequestAsync(bot, "цемент 20 мішок. пісок 3 т");

        // The card's ✅ is «📅 Дата доставки», and it asks rather than decides.
        await bot.DeliverAsync();
        Assert.Contains(bot.InlineTo(MaterialsHarness.OfficeAccount), button =>
            button.CallbackData == ApprovalCallbacks.Approve(approval.Id) && button.Caption == bot.Text("materials.approval.date_btn"));
        Assert.Null(await bot.TapAsAsync(ApprovalCallbacks.Approve(approval.Id), MaterialsHarness.OfficeAccount));
        Assert.True((await bot.Approvals.FindAsync(approval.Id))!.IsOpen);
        string asked = bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1];
        Assert.Contains(bot.Text("materials.decision.what", request.PublicId), asked, StringComparison.Ordinal);
        Assert.Contains("Цемент", asked, StringComparison.Ordinal);

        DateOnly inAWeek = bot.Today.AddDays(7);
        await bot.SendAsAsync(bot.Text("materials.ordered.date.in7", Formats.Day(inAWeek)), MaterialsHarness.OfficeAccount);

        Approval decided = (await bot.Approvals.FindAsync(approval.Id))!;
        Assert.Equal((ApprovalStatuses.Approved, (long?)bot.Office.Id), (decided.Status, decided.DecidedBy));
        Request ordered = (await bot.Service.FindAsync(request.Id, CancellationToken.None))!;
        Assert.Equal(RequestStatuses.Ordered, ordered.Status);
        Assert.All(ordered.Items, item =>
        {
            Assert.NotNull(item.ApprovedAt);
            Assert.NotNull(item.OrderedAt);
            Assert.Equal(inAWeek, item.ExpectedDate);
        });
        Assert.Equal(2, await bot.CountAsync("SELECT count(*) FROM materials.request_events WHERE event = 'ordered'"));
        Assert.Contains(bot.MessagesTo(MaterialsHarness.OfficeAccount), message => message.Contains(bot.Text("materials.decision.done", request.PublicId), StringComparison.Ordinal));

        // The foreman is told the dates — not who pressed what — in one message.
        await bot.DrainAsync();
        string told = Assert.Single(bot.MessagesTo(MaterialsHarness.Account), message => message.Contains(bot.Text("materials.notify.decided", request.PublicId), StringComparison.Ordinal));
        Assert.Contains(bot.Text("materials.decided.day", ordered.Items[0].Name, Formats.Day(inAWeek)), told, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.decided.day", ordered.Items[1].Name, Formats.Day(inAWeek)), told, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.notify.decided.next"), told, StringComparison.Ordinal);
        Assert.DoesNotContain(bot.MessagesTo(MaterialsHarness.Account), message => message.Contains("Провів", StringComparison.Ordinal));
    }

    [DatabaseFact]
    public async Task LineByLineGivesEachLineItsOwnDayOrAReasonAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(LineByLineGivesEachLineItsOwnDayOrAReasonAsync));
        (Request request, Approval approval) = await RequestAsync(bot, "цемент 20 мішок. пісок 3 т. цвяхи 5 кг");

        await bot.TapAsAsync(ApprovalCallbacks.Approve(approval.Id), MaterialsHarness.OfficeAccount);
        await bot.SendAsAsync(bot.Text("materials.decision.per_line"), MaterialsHarness.OfficeAccount);
        Assert.Contains(bot.Text("materials.decision.line.next", 1, 3), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1], StringComparison.Ordinal);

        // Line 1: a typed day. A day already gone is refused where it was typed.
        DateOnly typed = bot.Today.AddDays(10);
        await bot.SendAsAsync(Formats.Day(bot.Today.AddDays(-1)), MaterialsHarness.OfficeAccount);
        Assert.True((await bot.Approvals.FindAsync(approval.Id))!.IsOpen);
        await bot.SendAsAsync(Formats.Day(typed), MaterialsHarness.OfficeAccount);

        // Line 2: not ordered, with a reason — too short a reason is asked for again.
        await bot.SendAsAsync(bot.Text("materials.decision.not_ordered"), MaterialsHarness.OfficeAccount);
        Assert.Contains(bot.Text("materials.decision.reason", request.Items[1].Name), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1], StringComparison.Ordinal);
        await bot.SendAsAsync("ні", MaterialsHarness.OfficeAccount);
        await bot.SendAsAsync("є на складі", MaterialsHarness.OfficeAccount);

        // Line 3: «без дати».
        await bot.SendAsAsync(bot.Text("materials.ordered.date.skip"), MaterialsHarness.OfficeAccount);

        // The summary is what will be written; nothing is until ✅.
        string summary = bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1];
        Assert.Contains(bot.Text("materials.decision.summary", request.PublicId), summary, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.decision.choice.day", request.Items[0].Name, Formats.Day(typed)), summary, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.decision.choice.no", request.Items[1].Name, "є на складі"), summary, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.decision.choice.skip", request.Items[2].Name), summary, StringComparison.Ordinal);
        Assert.True((await bot.Approvals.FindAsync(approval.Id))!.IsOpen);
        await bot.SendAsAsync(bot.Text("materials.decision.confirm"), MaterialsHarness.OfficeAccount);

        Approval decided = (await bot.Approvals.FindAsync(approval.Id))!;
        Assert.Equal(ApprovalStatuses.Corrected, decided.Status);
        Request after = (await bot.Service.FindAsync(request.Id, CancellationToken.None))!;
        Assert.Equal((RequestStatuses.Ordered, (DateOnly?)typed), (after.Items[0].Status, after.Items[0].ExpectedDate));
        Assert.Equal((RequestStatuses.Rejected, "є на складі"), (after.Items[1].Status, after.Items[1].RejectComment));
        Assert.Equal((RequestStatuses.Ordered, (DateOnly?)null), (after.Items[2].Status, after.Items[2].ExpectedDate));

        await bot.DrainAsync();
        string told = Assert.Single(bot.MessagesTo(MaterialsHarness.Account), message => message.Contains(request.PublicId, StringComparison.Ordinal) && message.Contains("🚚", StringComparison.Ordinal));
        Assert.Contains(bot.Text("materials.decided.day", after.Items[0].Name, Formats.Day(typed)), told, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.decided.no", after.Items[1].Name, "є на складі"), told, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.decided.skip", after.Items[2].Name), told, StringComparison.Ordinal);
    }

    /// <summary>🔁 Спочатку on the summary walks the lines again; nothing chosen before survives it.</summary>
    [DatabaseFact]
    public async Task StartingOverForgetsTheFirstWalkAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(StartingOverForgetsTheFirstWalkAsync));
        (Request request, Approval approval) = await RequestAsync(bot, "цемент 20 мішок");

        await bot.TapAsAsync(ApprovalCallbacks.Approve(approval.Id), MaterialsHarness.OfficeAccount);
        await bot.SendAsAsync(bot.Text("materials.decision.per_line"), MaterialsHarness.OfficeAccount);
        await bot.SendAsAsync(bot.Text("materials.ordered.date.skip"), MaterialsHarness.OfficeAccount);
        await bot.SendAsAsync(bot.Text("materials.decision.restart"), MaterialsHarness.OfficeAccount);
        await bot.SendAsAsync(bot.Text("materials.ordered.date.in3", Formats.Day(bot.Today.AddDays(3))), MaterialsHarness.OfficeAccount);
        await bot.SendAsAsync(bot.Text("materials.decision.confirm"), MaterialsHarness.OfficeAccount);

        Request after = (await bot.Service.FindAsync(request.Id, CancellationToken.None))!;
        Assert.Equal(bot.Today.AddDays(3), Assert.Single(after.Items).ExpectedDate);
    }

    /// <summary>A request the foreman takes back while the estimator is choosing is not decided by the late tap.</summary>
    [DatabaseFact]
    public async Task ARequestTakenBackMeanwhileIsNotDecidedAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ARequestTakenBackMeanwhileIsNotDecidedAsync));
        (Request request, Approval approval) = await RequestAsync(bot, "цемент 20 мішок");

        await bot.TapAsAsync(ApprovalCallbacks.Approve(approval.Id), MaterialsHarness.OfficeAccount);
        await bot.Service.CancelAsync(request.Id, bot.Foreman, CancellationToken.None);
        await bot.SendAsAsync(bot.Text("materials.ordered.date.in3", Formats.Day(bot.Today.AddDays(3))), MaterialsHarness.OfficeAccount);

        Assert.Contains(bot.MessagesTo(MaterialsHarness.OfficeAccount), message => message.Contains(bot.Text("materials.decision.gone"), StringComparison.Ordinal));
        Request after = (await bot.Service.FindAsync(request.Id, CancellationToken.None))!;
        Assert.All(after.Items, static item => Assert.Null(item.OrderedAt));
        Assert.Equal(ApprovalStatuses.Cancelled, (await bot.Approvals.FindAsync(approval.Id))!.Status);
    }

    /// <summary>The flow is the estimator's: the foreman pressing a forwarded card's ✅ opens nothing (SECURITY §3).</summary>
    [DatabaseFact]
    public async Task TheForemanCannotOpenTheDecisionAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheForemanCannotOpenTheDecisionAsync));
        (_, Approval approval) = await RequestAsync(bot, "цемент 20 мішок");
        int before = bot.Messages.Count;

        Assert.Equal(bot.Text("approval.not_yours"), await bot.TapAsync(ApprovalCallbacks.Approve(approval.Id)));
        Assert.Equal(before, bot.Messages.Count);
        Assert.True((await bot.Approvals.FindAsync(approval.Id))!.IsOpen);
    }

    /// <summary>The card, once decided, says on every line what it got, and ends on «📅 Погодив».</summary>
    [DatabaseFact]
    public async Task TheDecidedCardIsTheRecordOfTheDatesAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheDecidedCardIsTheRecordOfTheDatesAsync));
        (_, Approval approval) = await RequestAsync(bot, "цемент 20 мішок");

        await bot.TapAsAsync(ApprovalCallbacks.Approve(approval.Id), MaterialsHarness.OfficeAccount);
        await bot.SendAsAsync(bot.Text("materials.ordered.date.in3", Formats.Day(bot.Today.AddDays(3))), MaterialsHarness.OfficeAccount);

        Approval decided = (await bot.Approvals.FindAsync(approval.Id))!;
        ApprovalNotifier notifier = bot.Platform.Services.GetService(typeof(ApprovalNotifier)) as ApprovalNotifier
            ?? throw new InvalidOperationException("no notifier");
        Assert.StartsWith("📅 ", notifier.Outcome(decided, bot.Office.Language), StringComparison.Ordinal);
        Assert.True(await notifier.ShowAsync(decided, bot.Office, MaterialsHarness.Bot, MaterialsHarness.OfficeAccount, CancellationToken.None));
        Assert.Contains(bot.Text("materials.approval.line.day", Formats.Day(bot.Today.AddDays(3))), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1], StringComparison.Ordinal);
    }

    private static async Task<(Request Request, Approval Approval)> RequestAsync(MaterialsHarness bot, string items)
    {
        await bot.RequestAsync(items);
        await bot.SendAsync(bot.Text("confirm.yes"));
        Request request = (await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None))[0];
        Approval approval = (await bot.Approvals.PendingForRoleAsync(RoleCodes.Office))[^1];
        return (request, approval);
    }
}
