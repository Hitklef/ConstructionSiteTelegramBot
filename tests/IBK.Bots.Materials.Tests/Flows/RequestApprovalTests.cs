using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// The office deciding (plan/15 §4, plan/25 §4): the card it reads, the verdict applied inside Core's transaction,
/// the foreman told once, and a refusal that has to carry a reason. This is the first module in the solution whose
/// records wait for somebody else, so this is where that mechanism is proved against a real one.
/// </summary>
public sealed class RequestApprovalTests
{
    [DatabaseFact]
    public async Task ApprovingMovesEveryLineAndTellsTheForemanAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ApprovingMovesEveryLineAndTellsTheForemanAsync));
        await bot.RequestAsync("цемент 10 мішок. пісок 2 т");
        await bot.SendAsync(bot.Text("confirm.yes"));
        Request request = Assert.Single(await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None));
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));
        await bot.DeliverAsync();

        // The office's card names the request, its object and every line with its flags.
        string card = Assert.Single(bot.MessagesTo(MaterialsHarness.OfficeAccount), message => message.Contains(request.PublicId, StringComparison.Ordinal));
        Assert.Contains(bot.Site.Name, card, StringComparison.Ordinal);
        Assert.Contains("Цемент", card, StringComparison.Ordinal);

        Result<Approval> decided = await bot.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), bot.Office.Id);
        Assert.True(decided.IsSuccess, decided.Error?.ToString());
        Assert.Equal(ApprovalStatuses.Approved, decided.Value.Status);

        Request approved = (await bot.Service.FindAsync(request.Id, CancellationToken.None))!;
        Assert.Equal(RequestStatuses.Approved, approved.Status);
        Assert.All(approved.Items, static item => Assert.NotNull(item.ApprovedAt));
        Assert.Equal(2, await bot.CountAsync("SELECT count(*) FROM materials.request_events WHERE event = 'approved'"));
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM core.audit_log WHERE action = 'materials.request_approved'"));

        // And nobody may take it back any more: the lines that can still be cancelled are exactly the approved ones.
        Assert.DoesNotContain(approved.Cancellable, static item => item.Status != RequestStatuses.Approved);

        // The foreman is told which request it was — the card's own first line above who decided — and the module
        // writes its event. Until 2026-09-28 he read «✅ Провів …, 09:00» and nothing else, and the event was raised
        // by a method nobody called.
        await bot.DeliverAsync();
        string told = Assert.Single(bot.MessagesTo(MaterialsHarness.Account), message => message.Contains(bot.Office.FullName, StringComparison.Ordinal));
        Assert.StartsWith(bot.Text("materials.approval.what", request.PublicId, bot.Site.Name), told, StringComparison.Ordinal);
        Assert.Single(bot.Platform.Monitoring.Messages, static message => message.Definition.Code == MaterialsEvents.Approved);
    }

    [DatabaseFact]
    public async Task ARefusalCarriesItsReasonAndReachesTheForemanAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ARefusalCarriesItsReasonAndReachesTheForemanAsync));
        await bot.RequestAsync("цемент 10 мішок");
        await bot.SendAsync(bot.Text("confirm.yes"));
        Request request = Assert.Single(await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None));
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));

        // Refusing without a reason is the one thing the mechanism never allows.
        Result<Approval> silent = await bot.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Reject), bot.Office.Id);
        Assert.False(silent.IsSuccess);
        Assert.Equal(RequestStatuses.New, (await bot.Service.FindAsync(request.Id, CancellationToken.None))!.Status);

        Result<Approval> decided = await bot.Approvals.DecideAsync(
            approval.Id,
            new ApprovalDecision(ItemVerdicts.Reject, "є на складі"),
            bot.Office.Id);
        Assert.True(decided.IsSuccess, decided.Error?.ToString());

        Request rejected = (await bot.Service.FindAsync(request.Id, CancellationToken.None))!;
        Assert.Equal(RequestStatuses.Rejected, rejected.Status);
        Assert.Equal("є на складі", Assert.Single(rejected.Items).RejectComment);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM materials.request_events WHERE event = 'rejected'"));

        // Which request, who refused it, and why — in one message.
        await bot.DeliverAsync();
        string told = Assert.Single(bot.MessagesTo(MaterialsHarness.Account), message => message.Contains("є на складі", StringComparison.Ordinal));
        Assert.Contains(bot.Text("materials.approval.what", request.PublicId, bot.Site.Name), told, StringComparison.Ordinal);
        Assert.Contains(bot.Office.FullName, told, StringComparison.Ordinal);
        Assert.Single(bot.Platform.Monitoring.Messages, static message => message.Definition.Code == MaterialsEvents.Rejected);
    }

    [DatabaseFact]
    public async Task OneLineApprovedAndOneRefusedIsACorrectionAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(OneLineApprovedAndOneRefusedIsACorrectionAsync));
        await bot.RequestAsync("цемент 10 мішок. пісок 2 т");
        await bot.SendAsync(bot.Text("confirm.yes"));
        Request request = Assert.Single(await bot.Service.OfObjectAsync(bot.Site.Id, bot.Foreman.Id, CancellationToken.None));
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));

        Result<Approval> decided = await bot.Approvals.DecideAsync(
            approval.Id,
            new ApprovalDecision(
                ItemVerdicts.Approve,
                Items:
                [
                    new ItemVerdict(request.Items[0].Id, ItemVerdicts.Approve),
                    new ItemVerdict(request.Items[1].Id, ItemVerdicts.Reject, "замовимо наступного тижня"),
                ]),
            bot.Office.Id);

        Assert.True(decided.IsSuccess, decided.Error?.ToString());
        Assert.Equal(ApprovalStatuses.Corrected, decided.Value.Status);

        Request after = (await bot.Service.FindAsync(request.Id, CancellationToken.None))!;
        Assert.Equal([RequestStatuses.Approved, RequestStatuses.Rejected], after.Items.Select(static item => item.Status));

        // The request as a whole reads as the line that still needs watching.
        Assert.Equal(RequestStatuses.Approved, after.Status);
        Assert.Equal("замовимо наступного тижня", after.Items[1].RejectComment);
    }

    [DatabaseFact]
    public async Task ASecondDecisionChangesNothingAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ASecondDecisionChangesNothingAsync));
        await bot.RequestAsync("цемент 10 мішок");
        await bot.SendAsync(bot.Text("confirm.yes"));
        Approval approval = Assert.Single(await bot.Approvals.PendingForRoleAsync(RoleCodes.Office));

        Assert.True((await bot.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), bot.Office.Id)).IsSuccess);
        Result<Approval> again = await bot.Approvals.DecideAsync(
            approval.Id,
            new ApprovalDecision(ItemVerdicts.Reject, "передумали"),
            bot.Office.Id);

        Assert.False(again.IsSuccess);
        Assert.Equal(ApprovalErrors.AlreadyDecided, again.Error?.Code);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM materials.request_events WHERE event = 'rejected'"));
    }
}
