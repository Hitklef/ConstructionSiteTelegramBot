using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Approvals;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Core.Tests.Approvals;

/// <summary>
/// One person submits, another confirms (plan/25 §7). What is proved here is the part a module must never have to
/// get right: who may decide, who was first, that a refusal comes with a reason, and that a decision announced is a
/// decision applied.
/// </summary>
public sealed class ApprovalTests
{
    /// <summary>A01: both office users get the card, the first ✅ wins, the second is told who decided.</summary>
    [DatabaseFact]
    public async Task TheFirstDecisionWinsAndTheSecondIsToldWhoTookItAsync()
    {
        TestApprovalHandler handler = new();
        await using ApprovalHarness office = await ApprovalHarness.StartAsync(
            nameof(TheFirstDecisionWinsAndTheSecondIsToldWhoTookItAsync), handler, deciders: 2);

        Approval approval = await office.RequestAsync();

        // Both of them were asked — a decision nobody can see is a decision nobody takes.
        Assert.Equal([office.Deciders[0].Id, office.Deciders[1].Id], [.. handler.Rendered]);
        Assert.Equal(2, await office.QueuedCardsAsync(approval.Id));

        Result<Approval> first = await office.Platform.Approvals.DecideAsync(
            approval.Id, new ApprovalDecision(ItemVerdicts.Approve), office.Deciders[0].Id);
        Assert.True(first.IsSuccess, first.Error?.ToString());
        Assert.Equal(ApprovalStatuses.Approved, first.Value.Status);

        Result<Approval> second = await office.Platform.Approvals.DecideAsync(
            approval.Id, new ApprovalDecision(ItemVerdicts.Approve), office.Deciders[1].Id);
        Assert.False(second.IsSuccess);
        Assert.Equal(ApprovalErrors.AlreadyDecided, second.Error!.Code);
        Assert.Equal(office.Deciders[0].FullName, second.Error.Detail);

        // The module applied it once, not twice.
        Assert.Single(handler.Applied);

        // And the trail says what happened, in order.
        IReadOnlyList<ApprovalEvent> trail = await office.Platform.Approvals.TrailAsync(approval.Id);
        Assert.Equal(
            [ApprovalActions.Requested, ApprovalActions.Decided],
            trail.Select(static entry => entry.Action).Where(static action => action != ApprovalActions.Refreshed));
        Assert.Equal(office.Deciders[0].Id, trail.Single(static entry => entry.Action == ApprovalActions.Decided).ActorUserId);
    }

    /// <summary>A01: the person who submitted it hears what became of it.</summary>
    [DatabaseFact]
    public async Task TheRequesterIsToldWhatBecameOfItAsync()
    {
        await using ApprovalHarness office = await ApprovalHarness.StartAsync(
            nameof(TheRequesterIsToldWhatBecameOfItAsync), new TestApprovalHandler());

        Approval approval = await office.RequestAsync();
        await office.Platform.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), office.Deciders[0].Id);

        Assert.Equal(1, await office.QueuedForAsync(office.Requester.Id, NotificationKindsOutcome));
    }

    /// <summary>
    /// A kind that tells the requester itself (a posted delivery, 2026-10-07) says so with an empty message, and Core
    /// then sends none; its own words replace Core's when it has some.
    /// </summary>
    [DatabaseFact]
    public async Task AKindThatTellsTheRequesterItselfGetsNoSecondMessageAsync()
    {
        await using ApprovalHarness silent = await ApprovalHarness.StartAsync(
            nameof(AKindThatTellsTheRequesterItselfGetsNoSecondMessageAsync), new TestApprovalHandler(requesterMessage: string.Empty));

        Approval approval = await silent.RequestAsync();
        await silent.Platform.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), silent.Deciders[0].Id);

        Assert.Equal(0, await silent.QueuedForAsync(silent.Requester.Id, NotificationKindsOutcome));
    }

    /// <summary>A02: one item rejected with a reason, the rest approved, is <c>corrected</c> — and the module is told exactly that.</summary>
    [DatabaseFact]
    public async Task APartlyRejectedSubmissionIsCorrectedAsync()
    {
        TestApprovalHandler handler = new();
        await using ApprovalHarness office = await ApprovalHarness.StartAsync(
            nameof(APartlyRejectedSubmissionIsCorrectedAsync), handler);

        Approval approval = await office.RequestAsync();
        ApprovalDecision decision = new(
            ItemVerdicts.Approve,
            Items:
            [
                new ItemVerdict(1, ItemVerdicts.Approve),
                new ItemVerdict(2, ItemVerdicts.Reject, "цього не привозили"),
                new ItemVerdict(3, ItemVerdicts.Change, "не 10 мішків, а 8"),
            ]);

        Result<Approval> decided = await office.Platform.Approvals.DecideAsync(approval.Id, decision, office.Deciders[0].Id);

        Assert.True(decided.IsSuccess, decided.Error?.ToString());
        Assert.Equal(ApprovalStatuses.Corrected, decided.Value.Status);
        Assert.Equal([2, 3], Assert.Single(handler.Applied).Objections.Select(static item => item.ItemId));

        // Everything rejected is a rejection, and nothing objected to is an approval — the same list, read honestly.
        Assert.Equal(ApprovalStatuses.Rejected, new ApprovalDecision(ItemVerdicts.Reject, "ні", [new ItemVerdict(1, ItemVerdicts.Reject, "ні")]).Status());
        Assert.Equal(ApprovalStatuses.Approved, new ApprovalDecision(ItemVerdicts.Approve, Items: [new ItemVerdict(1, ItemVerdicts.Approve)]).Status());
    }

    /// <summary>A03: nothing is written until a reason exists — as a whole, and per item.</summary>
    [DatabaseFact]
    public async Task ARefusalWithoutAReasonIsImpossibleAsync()
    {
        TestApprovalHandler handler = new();
        await using ApprovalHarness office = await ApprovalHarness.StartAsync(
            nameof(ARefusalWithoutAReasonIsImpossibleAsync), handler);

        Approval approval = await office.RequestAsync();

        Result<Approval> bare = await office.Platform.Approvals.DecideAsync(
            approval.Id, new ApprovalDecision(ItemVerdicts.Reject), office.Deciders[0].Id);
        Assert.Equal(ApprovalErrors.CommentRequired, bare.Error!.Code);

        Result<Approval> item = await office.Platform.Approvals.DecideAsync(
            approval.Id,
            new ApprovalDecision(ItemVerdicts.Approve, Items: [new ItemVerdict(1, ItemVerdicts.Reject)]),
            office.Deciders[0].Id);
        Assert.Equal(ApprovalErrors.CommentRequired, item.Error!.Code);

        // Still waiting, and the module has not been asked to do anything.
        Assert.Empty(handler.Applied);
        Assert.True((await office.Platform.Approvals.FindAsync(approval.Id))!.IsOpen);

        // With a reason it goes through.
        Result<Approval> withReason = await office.Platform.Approvals.DecideAsync(
            approval.Id, new ApprovalDecision(ItemVerdicts.Reject, "накладна не та"), office.Deciders[0].Id);
        Assert.True(withReason.IsSuccess, withReason.Error?.ToString());
        Assert.Equal(ApprovalStatuses.Rejected, withReason.Value.Status);
        Assert.Equal("накладна не та", withReason.Value.Comment);
    }

    /// <summary>Somebody without the role decides nothing, however well-formed the call is (SECURITY §3).</summary>
    [DatabaseFact]
    public async Task SomebodyWithoutTheRoleDecidesNothingAsync()
    {
        TestApprovalHandler handler = new();
        await using ApprovalHarness office = await ApprovalHarness.StartAsync(
            nameof(SomebodyWithoutTheRoleDecidesNothingAsync), handler);

        Approval approval = await office.RequestAsync();

        Result<Approval> foreman = await office.Platform.Approvals.DecideAsync(
            approval.Id, new ApprovalDecision(ItemVerdicts.Approve), office.Requester.Id);

        Assert.Equal(ApprovalErrors.NotYours, foreman.Error!.Code);
        Assert.Empty(handler.Applied);
        Assert.True((await office.Platform.Approvals.FindAsync(approval.Id))!.IsOpen);
    }

    /// <summary>A04: beyond ten assignees nobody is written to privately; the role's chat gets one line.</summary>
    [DatabaseFact]
    public async Task ManyAssigneesBecomeOneLineInTheRoleChatAsync()
    {
        TestApprovalHandler handler = new();
        await using ApprovalHarness office = await ApprovalHarness.StartAsync(
            nameof(ManyAssigneesBecomeOneLineInTheRoleChatAsync),
            handler,
            deciders: ApprovalNotifier.FanOutCap + 1,
            roleChatId: -100500);

        Approval approval = await office.RequestAsync();

        Assert.Empty(handler.Rendered);
        Assert.Equal(1, await office.QueuedForChatAsync(-100500));
        Assert.Equal(0, await office.QueuedCardsAsync(approval.Id));
    }

    /// <summary>A05: the submitter withdrew it; nobody can decide it afterwards.</summary>
    [DatabaseFact]
    public async Task AWithdrawnSubmissionCannotBeDecidedAsync()
    {
        TestApprovalHandler handler = new();
        await using ApprovalHarness office = await ApprovalHarness.StartAsync(
            nameof(AWithdrawnSubmissionCannotBeDecidedAsync), handler);

        Approval approval = await office.RequestAsync();
        Result<Approval> cancelled = await office.Platform.Approvals.CancelAsync(approval.Id, office.Requester.Id);

        Assert.True(cancelled.IsSuccess, cancelled.Error?.ToString());
        Assert.Equal(ApprovalStatuses.Cancelled, cancelled.Value.Status);

        Result<Approval> late = await office.Platform.Approvals.DecideAsync(
            approval.Id, new ApprovalDecision(ItemVerdicts.Approve), office.Deciders[0].Id);
        Assert.Equal(ApprovalErrors.AlreadyDecided, late.Error!.Code);
        Assert.Empty(handler.Applied);

        // The row is still there — "delete" is a status here as everywhere (SECURITY §2).
        Assert.NotNull(await office.Platform.Approvals.FindAsync(approval.Id));
        Assert.Contains(
            ApprovalActions.Cancelled,
            (await office.Platform.Approvals.TrailAsync(approval.Id)).Select(static entry => entry.Action));
    }

    /// <summary>A06: the module's write and Core's status are one transaction — a failure halfway leaves neither.</summary>
    [DatabaseFact]
    public async Task AFailureInsideApplyLeavesNothingBehindAsync()
    {
        const string counter = "test.applied";
        TestApprovalHandler failing = TestApprovalHandler.ThatWritesThenFails(counter);
        await using ApprovalHarness office = await ApprovalHarness.StartAsync(
            nameof(AFailureInsideApplyLeavesNothingBehindAsync), failing);

        Approval approval = await office.RequestAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            office.Platform.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), office.Deciders[0].Id));

        // Neither half survived: the module's row is gone with the status that was never committed.
        Assert.Equal(0, await office.CounterAsync(counter));
        Assert.True((await office.Platform.Approvals.FindAsync(approval.Id))!.IsOpen);

        // And it can still be decided, by a handler that works — which is what "nothing changed" has to mean.
        await using ApprovalHarness working = await ApprovalHarness.StartAsync(
            nameof(AFailureInsideApplyLeavesNothingBehindAsync) + "-ok", TestApprovalHandler.ThatWrites(counter));
        Approval second = await working.RequestAsync();
        Result<Approval> decided = await working.Platform.Approvals.DecideAsync(
            second.Id, new ApprovalDecision(ItemVerdicts.Approve), working.Deciders[0].Id);

        Assert.True(decided.IsSuccess, decided.Error?.ToString());
        Assert.Equal(1, await working.CounterAsync(counter));
    }

    /// <summary>A07: the stale job lists what nobody decided, once, and expires nothing.</summary>
    [DatabaseFact]
    public async Task TheStaleJobListsWhatNobodyDecidedAsync()
    {
        ControllableClock clock = new();
        TestApprovalHandler handler = new();
        await using ApprovalHarness office = await ApprovalHarness.StartAsync(
            nameof(TheStaleJobListsWhatNobodyDecidedAsync), handler, clock: clock);

        Approval approval = await office.RequestAsync();

        // Not yet: the default patience is a day, and it has been an hour.
        clock.Advance(TimeSpan.FromHours(1));
        await office.Platform.StaleApprovals.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Empty(office.Platform.Monitoring.Lines);

        clock.Advance(TimeSpan.FromHours(StaleApprovalsJob.DefaultPatienceHours));
        await office.Platform.StaleApprovals.RunAsync(JobContext.None, CancellationToken.None);

        string posted = Assert.Single(office.Platform.Monitoring.Lines);
        Assert.Contains(approval.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), posted, StringComparison.Ordinal);
        Assert.Contains(office.Requester.FullName, posted, StringComparison.Ordinal);

        // Listed, not expired: it is still pending and still decidable.
        Assert.True((await office.Platform.Approvals.FindAsync(approval.Id))!.IsOpen);
    }

    /// <summary>A kind no module in this binary handles is refused when it is asked for, not when it is decided.</summary>
    [DatabaseFact]
    public async Task AnApprovalNobodyCanHandleIsRefusedAtTheAskAsync()
    {
        await using ApprovalHarness office = await ApprovalHarness.StartAsync(
            nameof(AnApprovalNobodyCanHandleIsRefusedAtTheAskAsync), new TestApprovalHandler());

        Result<Approval> unknown = await office.Platform.Approvals.RequestAsync(
            new ApprovalRequest(ModuleCodes.Expenses, "no.such.kind", "invoice", 1, office.Requester.Id, RoleCodes.Office));
        Assert.Equal(ApprovalErrors.KindUnknown, unknown.Error!.Code);

        Result<Approval> noRole = await office.Platform.Approvals.RequestAsync(
            new ApprovalRequest(ModuleCodes.Expenses, TestApprovalHandler.DefaultKind, "invoice", 1, office.Requester.Id, "no_such_role"));
        Assert.Equal(ApprovalErrors.RoleUnknown, noRole.Error!.Code);

        Assert.Empty(await office.Platform.Approvals.PendingForRoleAsync(RoleCodes.Office));
    }

    /// <summary>The queue a screen reads: what is waiting for this role, oldest first.</summary>
    [DatabaseFact]
    public async Task TheQueueListsWhatIsWaitingForTheRoleAsync()
    {
        await using ApprovalHarness office = await ApprovalHarness.StartAsync(
            nameof(TheQueueListsWhatIsWaitingForTheRoleAsync), new TestApprovalHandler());

        Approval first = await office.RequestAsync(subjectId: 1);
        Approval second = await office.RequestAsync(subjectId: 2);

        Assert.Equal([first.Id, second.Id], (await office.Platform.Approvals.PendingForRoleAsync(RoleCodes.Office)).Select(static a => a.Id));

        await office.Platform.Approvals.DecideAsync(first.Id, new ApprovalDecision(ItemVerdicts.Approve), office.Deciders[0].Id);
        Assert.Equal([second.Id], (await office.Platform.Approvals.PendingForRoleAsync(RoleCodes.Office)).Select(static a => a.Id));
    }

    /// <summary>The outbox kind a settled approval reaches the requester as.</summary>
    private const string NotificationKindsOutcome = "status_event";
}

/// <summary>
/// One requester, some deciders, a module that handles one kind of approval, and the platform behind them. It exists
/// so that each test reads as the situation it is about rather than as six lines of arrangement.
/// </summary>
public sealed class ApprovalHarness : IAsyncDisposable
{
    private const string BotName = "main";

    private ApprovalHarness(MasterDataHarness platform, UserInfo requester, IReadOnlyList<UserInfo> deciders)
    {
        Platform = platform;
        Requester = requester;
        Deciders = deciders;
    }

    public MasterDataHarness Platform { get; }

    /// <summary>The foreman who submitted the thing and is waiting to hear about it.</summary>
    public UserInfo Requester { get; }

    /// <summary>Everybody holding the office role, in the order they were created.</summary>
    public IReadOnlyList<UserInfo> Deciders { get; }

    public static async Task<ApprovalHarness> StartAsync(
        string purpose,
        TestApprovalHandler handler,
        int deciders = 1,
        long? roleChatId = null,
        ControllableClock? clock = null)
    {
        MasterDataHarness platform = await MasterDataHarness.CreateAsync(
            purpose,
            clock: clock ?? new ControllableClock(),
            bot: BotName,
            modules: [new DemoModule(approval: handler)]);

        UserInfo requester = (await platform.Users.CreateAsync(
            new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, TelegramUserId: 100),
            actorUserId: null)).Value;

        List<UserInfo> office = [];
        for (int index = 0; index < deciders; index++)
        {
            office.Add((await platform.Users.CreateAsync(
                new NewUser(
                    $"Офіс {(index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)}",
                    $"+38050000{(1000 + index).ToString(System.Globalization.CultureInfo.InvariantCulture)}",
                    RoleCodes.Office,
                    TelegramUserId: 200 + index),
                actorUserId: null)).Value);
        }

        if (roleChatId is { } chat)
        {
            await platform.SettingsAdministration.SetGlobalAsync(
                ApprovalNotifier.RoleChatSetting(RoleCodes.Office),
                chat.ToString(System.Globalization.CultureInfo.InvariantCulture),
                actorUserId: null);
        }

        await platform.ReloadAsync();
        return new ApprovalHarness(platform, platform.UserDirectory.FindById(requester.Id)!, office);
    }

    /// <summary>The module asks for a decision, the way a module will in part 16.</summary>
    public async Task<Approval> RequestAsync(long subjectId = 1)
    {
        Result<Approval> requested = await Platform.Approvals.RequestAsync(
            new ApprovalRequest(
                ModuleCodes.Expenses,
                TestApprovalHandler.DefaultKind,
                "invoice",
                subjectId,
                Requester.Id,
                RoleCodes.Office));

        Assert.True(requested.IsSuccess, requested.Error?.ToString());
        return requested.Value;
    }

    /// <summary>How many cards for this approval are in the outbox — the fan-out, counted where it actually happened.</summary>
    public Task<int> QueuedCardsAsync(long approvalId) =>
        CountAsync(
            "SELECT count(*) FROM core.notifications WHERE dedupe_key LIKE @pattern",
            ("pattern", $"%:approval:{approvalId.ToString(System.Globalization.CultureInfo.InvariantCulture)}:card:%"));

    public Task<int> QueuedForAsync(long userId, string kind) =>
        CountAsync(
            "SELECT count(*) FROM core.notifications WHERE recipient_user_id = @user AND kind = @kind",
            ("user", userId),
            ("kind", kind));

    public Task<int> QueuedForChatAsync(long chatId) =>
        CountAsync("SELECT count(*) FROM core.notifications WHERE chat_id = @chat", ("chat", chatId));

    /// <summary>What the module's own write left behind, if anything.</summary>
    public Task<int> CounterAsync(string key) =>
        CountAsync("SELECT coalesce(max(value), 0) FROM core.counters WHERE key = @key", ("key", key));

    public ValueTask DisposeAsync() => Platform.DisposeAsync();

    private async Task<int> CountAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using NpgsqlConnection connection = await Platform.Services
            .GetRequiredService<Data.IDatabaseConnections>().Runtime.OpenConnectionAsync(CancellationToken.None);
        await using NpgsqlCommand command = new(sql, connection);
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (int)(long)(await command.ExecuteScalarAsync(CancellationToken.None))!;
    }
}
