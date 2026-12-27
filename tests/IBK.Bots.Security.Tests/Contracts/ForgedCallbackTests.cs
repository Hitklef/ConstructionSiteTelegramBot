using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Approvals;
using IBK.Bots.Core.Incidents;
using IBK.Bots.Core.Reminders;
using IBK.Bots.Core.Reports;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Security.Tests.Contracts;

/// <summary>
/// SECURITY §3, the sentence about callback data: a press on a record that exists but is not the caller's is a toast
/// for the person and a Warning line for the monitoring group — and nothing else. The platform's own record with an
/// owner is the approval (part 25); a module's records get the same treatment in its own handler, and its subclass of
/// <see cref="SecurityContractTests{TModule}"/> supplies the payloads.
/// </summary>
public sealed class ForgedCallbackTests
{
    [DatabaseFact]
    public async Task AForemanPressingApproveOnTheOfficesApprovalGetsAToastAndTheGroupGetsALineAsync()
    {
        TestApprovalHandler handler = new();
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AForemanPressingApproveOnTheOfficesApprovalGetsAToastAndTheGroupGetsALineAsync),
            clock: new ControllableClock(),
            bot: "main",
            modules: [new DemoModule(approval: handler)]);
        UserInfo foreman = (await harness.Users.CreateAsync(new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, TelegramUserId: 100), actorUserId: null)).Value;
        await harness.Users.CreateAsync(new NewUser("Офіс", "+380500001000", RoleCodes.Office, TelegramUserId: 200), actorUserId: null);
        await harness.ReloadAsync();
        Approval approval = (await harness.Approvals.RequestAsync(
            new ApprovalRequest(ModuleCodes.Expenses, TestApprovalHandler.DefaultKind, "invoice", 1, foreman.Id, RoleCodes.Office))).Value;

        // The foreman has the card's payload — a forwarded keyboard, or a payload typed by hand — and presses ✅ on it.
        IncomingUpdate press = TestUpdates.Callback(ApprovalCallbacks.Approve(approval.Id), 100, 100);
        Assert.True(await harness.Dispatcher.AcceptAsync(press, CancellationToken.None));
        await WaitForAsync(() => harness.Transport!.Answered.Any(answer => answer.StartsWith(press.Callback!.Id, StringComparison.Ordinal)), TimeSpan.FromSeconds(30));

        string answer = Assert.Single(harness.Transport!.Answered, answer => answer.StartsWith(press.Callback!.Id, StringComparison.Ordinal));
        Assert.Equal(press.Callback!.Id + ":" + harness.Texts.Resolve("approval.not_yours", Languages.Default), answer);
        Assert.Equal(ApprovalStatuses.Pending, (await harness.Approvals.FindAsync(approval.Id))!.Status);
        Assert.Empty(handler.Applied);

        MonitoringMessage line = Assert.Single(harness.Monitoring.Messages, message => message.Definition.Code == CoreEvents.CallbackRefused);
        Assert.Equal(ErrorLevel.Notice, line.Definition.Level);
        Assert.Contains(approval.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), line.Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// The review pass before part 21 (plan/24 §4): Core owns four callback prefixes and only <c>ap</c> had a forged
    /// press against it. A report run is the sharper of the two that were missing — it is the one record in this
    /// system that answers with *every* object's data, and it is gated by the role of whoever asked for it, so a
    /// press carrying somebody else's run id must fetch nothing. The handler has always checked; nothing proved it.
    /// </summary>
    [DatabaseFact]
    public async Task AForemanPressingTheOfficesReportButtonsGetsNothingAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AForemanPressingTheOfficesReportButtonsGetsNothingAsync),
            clock: new ControllableClock(),
            bot: "main",
            modules: [new DemoModule()]);
        await harness.Users.CreateAsync(new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, TelegramUserId: 100), actorUserId: null);
        UserInfo office = (await harness.Users.CreateAsync(new NewUser("Офіс", "+380500001000", RoleCodes.Office, TelegramUserId: 200), actorUserId: null)).Value;
        await harness.ReloadAsync();

        IReports reports = harness.Services.GetRequiredService<IReports>();
        ReportInfo report = (await reports.ActiveAsync(CancellationToken.None))[0];
        long othersRun = await reports.StartAsync(report.Id, office.Id, "{}", CancellationToken.None);
        await reports.FinishAsync(othersRun, ReportRunStatuses.Done, 12, 3, false, null, CancellationToken.None);

        int runsBefore = await CountRunsAsync(harness);
        foreach (string forged in new[]
        {
            ReportCallbacks.File(othersRun, ReportFileKinds.Pdf),
            ReportCallbacks.File(othersRun, ReportFileKinds.Xlsx),
            ReportCallbacks.Again(othersRun),
        })
        {
            IncomingUpdate press = TestUpdates.Callback(forged, 100, 100);
            Assert.True(await harness.Dispatcher.AcceptAsync(press, CancellationToken.None));
            await WaitForAsync(
                () => harness.Transport!.Answered.Any(answer => answer.StartsWith(press.Callback!.Id, StringComparison.Ordinal)),
                TimeSpan.FromSeconds(30));

            string answer = Assert.Single(harness.Transport!.Answered, answer => answer.StartsWith(press.Callback!.Id, StringComparison.Ordinal));
            Assert.Equal(press.Callback!.Id + ":" + harness.Texts.Resolve("report.gone", Languages.Default), answer);
        }

        // Nothing was fetched, nothing was queued, and 🔁 did not start a run in the office's name.
        Assert.Empty(harness.Transport!.Documents);
        Assert.Equal(runsBefore, await CountRunsAsync(harness));
    }

    /// <summary>
    /// The other one that was missing: a reminder delivery belongs to one person, and <c>rm:start</c> opens a flow on
    /// the object that delivery names. A press from somebody else's phone must open nothing — otherwise a forged id
    /// is a way into an object the presser was never assigned.
    /// </summary>
    [DatabaseFact]
    public async Task AForemanPressingSomebodyElsesReminderOpensNothingAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AForemanPressingSomebodyElsesReminderOpensNothingAsync),
            clock: new ControllableClock(),
            bot: "main",
            modules: [new DemoModule(reminder: new TestReminderKind("demo.flow"))]);
        ObjectInfo site = (await harness.Objects.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: null)).Value!;
        await harness.Users.CreateAsync(new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, TelegramUserId: 100), actorUserId: null);
        UserInfo other = (await harness.Users.CreateAsync(
            new NewUser("Інший Прораб", "+380500002000", RoleCodes.Foreman, [site.Id], TelegramUserId: 200),
            actorUserId: null)).Value;
        await harness.ReloadAsync();

        Result<ReminderRule> rule = await harness.Reminders.CreateAsync(
            new NewReminderRule(
                ModuleCodes.Expenses,
                TestReminderKind.DefaultCode,
                ReminderScopes.ObjectScope,
                site.Id,
                new TimeOnly(16, 0)),
            actorUserId: null);
        Assert.True(rule.IsSuccess);

        long delivery = (await harness.ReminderStore.ClaimDeliveryAsync(
            rule.Value!.Id,
            DateOnly.FromDateTime(harness.Clock!.UtcNow.UtcDateTime),
            other.Id,
            site.Id,
            ReminderOutcomes.Sent,
            harness.Clock.UtcNow,
            CancellationToken.None))!.Value;

        int before = harness.Transport!.Sent.Count;
        IncomingUpdate press = TestUpdates.Callback(ReminderCallbacks.Start(delivery), 100, 100);
        Assert.True(await harness.Dispatcher.AcceptAsync(press, CancellationToken.None));
        await WaitForAsync(
            () => harness.Transport!.Answered.Any(answer => answer.StartsWith(press.Callback!.Id, StringComparison.Ordinal)),
            TimeSpan.FromSeconds(30));

        string answer = Assert.Single(harness.Transport!.Answered, answer => answer.StartsWith(press.Callback!.Id, StringComparison.Ordinal));
        Assert.Equal(press.Callback!.Id + ":" + harness.Texts.Resolve("callback.expired", Languages.Default), answer);
        Assert.Equal(before, harness.Transport!.Sent.Count);
    }

    /// <summary>How many runs the whole installation has, so "🔁 started one" cannot hide behind a status change.</summary>
    private static async Task<int> CountRunsAsync(MasterDataHarness harness)
    {
        await using Npgsql.NpgsqlConnection connection = await harness.OpenOwnerAsync();
        await using Npgsql.NpgsqlCommand command = new("SELECT count(*)::int FROM core.report_runs", connection);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    private static async Task WaitForAsync(Func<bool> condition, TimeSpan budget)
    {
        DateTime deadline = DateTime.UtcNow + budget;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        Assert.True(condition(), "the press was not answered in time");
    }
}
