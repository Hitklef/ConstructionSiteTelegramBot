using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Incidents;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.Tests.Dispatch;

/// <summary>
/// A06 (plan/07 §7): a bot whose token Telegram will not accept keeps <c>/readyz</c> at 503 and says which bot and
/// why, raises an incident somebody can act on, and becomes ready by itself once the token works — no restart, no
/// manual step. A loop that dies after it once worked is a restart rather than an outage, and is reported as one.
/// </summary>
public sealed class SupervisorTests
{
    private static readonly DispatchTuning Fast = new()
    {
        PollingFirstRetry = TimeSpan.FromMilliseconds(50),
        PollingMaximumRetry = TimeSpan.FromMilliseconds(100),
        Sweep = TimeSpan.FromSeconds(30),
    };

    [DatabaseFact]
    public async Task AnInvalidTokenKeepsTheProcessUnreadyUntilItIsFixedAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AnInvalidTokenKeepsTheProcessUnreadyUntilItIsFixedAsync), bot: "main", tuning: Fast);
        FakeTelegramTransport telegram = harness.Transport!;
        telegram.PrepareFailure = new HttpRequestException("Unauthorized");

        BotHealth health = harness.Services.GetRequiredService<BotHealth>();
        PollingSupervisor supervisor = harness.Services.GetRequiredService<PollingSupervisor>();

        // Before anything has happened the bot is simply not ready yet.
        Assert.Equal("the bot \"main\" has not polled yet", await health.CheckAsync(CancellationToken.None));

        await supervisor.StartAsync(CancellationToken.None);
        try
        {
            string reason = await EventuallyAsync(async () =>
            {
                string? current = await health.CheckAsync(CancellationToken.None);
                return current is not null && current.Contains("cannot reach Telegram", StringComparison.Ordinal) ? current : null;
            });
            Assert.Contains("Unauthorized", reason, StringComparison.Ordinal);

            // A bot that has never worked is not a hiccup; it is reported as a bot that is unavailable.
            MonitoringMessage incident = await EventuallyAsync(() => Task.FromResult(
                harness.Monitoring.Messages.FirstOrDefault(message => message.Definition.Code == CoreEvents.BotUnavailable)));
            Assert.Contains("Unauthorized", incident.Text, StringComparison.Ordinal);

            // The token is fixed; nothing else happens, and the process becomes ready on its own.
            telegram.PrepareFailure = null;
            await EventuallyAsync(async () => await health.CheckAsync(CancellationToken.None) is null ? "ready" : null);
            Assert.True(health.HasPolled("main"));
        }
        finally
        {
            telegram.Complete();
            await supervisor.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>A loop that dies after the bot has worked is a restart, and the group hears about it as one.</summary>
    [DatabaseFact]
    public async Task ALoopThatDiesAfterWorkingIsRestartedAndReportedAsARestartAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(ALoopThatDiesAfterWorkingIsRestartedAndReportedAsARestartAsync), bot: "main", tuning: Fast);
        FakeTelegramTransport telegram = harness.Transport!;
        telegram.PollFailure = new HttpRequestException("the connection was reset");

        BotHealth health = harness.Services.GetRequiredService<BotHealth>();
        PollingSupervisor supervisor = harness.Services.GetRequiredService<PollingSupervisor>();

        await supervisor.StartAsync(CancellationToken.None);
        try
        {
            MonitoringMessage restart = await EventuallyAsync(() => Task.FromResult(
                harness.Monitoring.Messages.FirstOrDefault(message => message.Definition.Code == CoreEvents.PollingRestarted)));
            Assert.Contains("the connection was reset", restart.Text, StringComparison.Ordinal);

            // The bot had already answered once, so the process stays ready while its loop is being restarted:
            // a momentary reconnect is not a reason to take a container out of service.
            Assert.Null(await health.CheckAsync(CancellationToken.None));
            Assert.True(health.Restarts("main") >= 1);

            // And it is polling again: an update sent after the restart still reaches the dispatcher.
            telegram.Deliver(TestUpdates.Text("after the restart"));
            await EventuallyAsync(async () =>
                await harness.Updates.CountAsync(harness.Bots.Require("main"), CancellationToken.None) == 1 ? "arrived" : null);
        }
        finally
        {
            telegram.Complete();
            await supervisor.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// An update the dispatcher cannot accept — here one for a bot the registry has no row for, in production a
    /// database blip during the claim — is lost on its own, with an incident: the batch behind it still arrives and
    /// the loop is not restarted. Until 2026-10-02 the exception restarted the poll while the transport had already
    /// confirmed the whole batch to Telegram, so every update behind the failed one vanished unread.
    /// </summary>
    [DatabaseFact]
    public async Task AnUpdateThatCannotBeAcceptedCostsNeitherTheBatchBehindItNorARestartAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AnUpdateThatCannotBeAcceptedCostsNeitherTheBatchBehindItNorARestartAsync), bot: "main", tuning: Fast);
        FakeTelegramTransport telegram = harness.Transport!;
        BotHealth health = harness.Services.GetRequiredService<BotHealth>();
        PollingSupervisor supervisor = harness.Services.GetRequiredService<PollingSupervisor>();

        await supervisor.StartAsync(CancellationToken.None);
        try
        {
            telegram.Deliver(TestUpdates.Text("from nowhere", chatId: 100, telegramUserId: 100, bot: "ghost"));
            telegram.Deliver(TestUpdates.Text("after the one that failed", chatId: 101, telegramUserId: 101));

            await EventuallyAsync(async () =>
                await harness.Updates.CountAsync(harness.Bots.Require("main"), CancellationToken.None) == 1 ? "arrived" : null);
            MonitoringMessage dropped = await EventuallyAsync(() => Task.FromResult(
                harness.Monitoring.Messages.FirstOrDefault(message => message.Definition.Code == CoreEvents.UpdateDropped)));
            Assert.Contains("could not be accepted", dropped.Text, StringComparison.Ordinal);
            Assert.Equal(0, health.Restarts("main"));
            Assert.DoesNotContain(harness.Monitoring.Messages, message => message.Definition.Code == CoreEvents.PollingRestarted);
        }
        finally
        {
            telegram.Complete();
            await supervisor.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// The open conversations are back in memory before the first update is accepted: a press on a form that
    /// survived the restart is answered against its draft (plan/08 §4). Until 2026-10-02 only the idle sweep's first
    /// tick loaded them, up to a minute later.
    /// </summary>
    [DatabaseFact]
    public async Task OpenConversationsAreLoadedBeforeTheFirstUpdateIsAcceptedAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(OpenConversationsAreLoadedBeforeTheFirstUpdateIsAcceptedAsync));
        await chat.StartFlowAsync();
        Assert.NotNull(chat.Drafts.Peek(chat.Platform.Bots.Require(ConversationHarness.BotName), ConversationHarness.Chat));

        await chat.RestartAsync();
        long botId = chat.Platform.Bots.Require(ConversationHarness.BotName);
        Assert.False(chat.Drafts.IsLoaded);
        Assert.Null(chat.Drafts.Peek(botId, ConversationHarness.Chat));

        PollingSupervisor supervisor = chat.Platform.Services.GetRequiredService<PollingSupervisor>();
        await supervisor.StartAsync(CancellationToken.None);
        try
        {
            await EventuallyAsync(() => Task.FromResult(chat.Drafts.IsLoaded ? "loaded" : null));
            Assert.Equal(DemoFlow.FlowCode, chat.Drafts.Peek(botId, ConversationHarness.Chat)?.FlowCode);
        }
        finally
        {
            chat.Telegram.Complete();
            await supervisor.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>A process with no bots at all — a migration run, a test — has nothing to wait for and is ready.</summary>
    [DatabaseFact]
    public async Task AProcessWithoutBotsIsReadyAtOnceAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(AProcessWithoutBotsIsReadyAtOnceAsync));

        Assert.Null(await harness.Services.GetRequiredService<BotHealth>().CheckAsync(CancellationToken.None));
    }

    private static async Task<T> EventuallyAsync<T>(Func<Task<T?>> read, int attempts = 250)
        where T : class
    {
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            if (await read() is { } value)
            {
                return value;
            }

            await Task.Delay(20);
        }

        Assert.Fail("the expected state never arrived");
        throw new InvalidOperationException();
    }
}
