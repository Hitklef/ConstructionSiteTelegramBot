using System.Net;
using IBK.Bots.Ai.DependencyInjection;
using IBK.Bots.Ai.Runtime;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Files;
using IBK.Bots.Core.Resilience;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Security.Tests.Resilience;

/// <summary>
/// The breakers where they sit (SECURITY §4, plan/24 §7): Drive answering 500 five times opens its breaker, the
/// next upload job does not even call, an acknowledgement for a photo says the fallback, and uploads resume after
/// recovery; the AI runtime and the Telegram outbox behave the same way behind their own breakers.
/// </summary>
public sealed class DependencyBreakerTests
{
    [DatabaseFact]
    public async Task DriveReturning500FiveTimesOpensTheBreakerAndUploadsResumeAfterRecoveryAsync()
    {
        string dataDirectory = Path.Combine(Path.GetTempPath(), "ibk-security-tests", Guid.NewGuid().ToString("N"));
        FakeDrive drive = new() { RootFolderId = "root", Failure = new AppError(FileCodes.DriveUnavailable, ErrorLevel.Error, "Drive files.list: HTTP 500") };
        ControllableClock clock = new(new DateTimeOffset(2026, 9, 18, 9, 0, 0, TimeSpan.Zero));
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(DriveReturning500FiveTimesOpensTheBreakerAndUploadsResumeAfterRecoveryAsync),
            clock: clock,
            bot: "main",
            services: services =>
            {
                services.Configure<StorageOptions>(options => options.DataDirectory = dataDirectory);
                services.AddSingleton<IDrive>(drive);
            });
        UserInfo foreman = (await harness.Users.CreateAsync(new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, TelegramUserId: 100), actorUserId: null)).Value;
        ObjectInfo site = (await harness.Objects.CreateAsync(new NewObject("SON", "Сонячний"), actorUserId: foreman.Id)).Value;
        IFiles files = harness.Services.GetRequiredService<IFiles>();
        FileUploadJob job = harness.Services.GetServices<IJobHandler>().OfType<FileUploadJob>().Single();
        IServiceState state = harness.Services.GetRequiredService<IServiceState>();

        List<long> ids = [];
        for (int index = 0; index < 6; index++)
        {
            using MemoryStream content = new(new byte[512]);
            Result<FileRegistration> registered = await files.RegisterAsync(
                new NewFile(ModuleCodes.Expenses, FileKinds.Photo, "image/jpeg", "exp-1", index + 1, ObjectId: site.Id, CreatedBy: foreman.Id, TelegramFileId: $"f{index}", TelegramFileUniqueId: $"u{index}"),
                content);
            ids.Add(registered.Value.File.Id);
        }

        // Five failures, five real calls; the sixth job fails fast without one.
        for (int index = 0; index < 5; index++)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => job.RunAsync(new JobContext(ids[index], FileUploadJob.Payload(ids[index]), Guid.NewGuid()), CancellationToken.None));
        }

        int callsBefore = drive.Calls;
        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => job.RunAsync(new JobContext(ids[5], FileUploadJob.Payload(ids[5]), Guid.NewGuid()), CancellationToken.None));
        Assert.Equal(callsBefore, drive.Calls);
        Assert.Contains("degraded", refused.Message, StringComparison.Ordinal);
        Assert.True(harness.Services.GetRequiredService<Breakers>().For(Dependencies.Drive).IsOpen);
        Assert.False(state.IsHealthy(Dependencies.Drive));

        // The acknowledgement for a photo says the fallback (NOTIFICATIONS §3.7).
        await harness.Notify.AcknowledgeAsync(new NotifySubject(ModuleCodes.Expenses, "submission", 1, foreman.Id, site.Id), "main", 100, "acknowledgement", [site.Name]);
        string acknowledgement = WebUtility.HtmlDecode(harness.Transport!.Sent.Last(message => message.ChatId == 100).Message.Text);
        Assert.Contains(harness.Texts.Resolve(Dependencies.TextKey(Dependencies.Drive), Languages.Default), acknowledgement, StringComparison.Ordinal);

        // Drive is back and the minute is over: the trial goes through, everything follows, the state is restored.
        drive.Failure = null;
        clock.Advance(Breaker.DefaultOpenFor);
        foreach (long id in ids)
        {
            await job.RunAsync(new JobContext(id, FileUploadJob.Payload(id), Guid.NewGuid(), Attempt: 2), CancellationToken.None);
        }

        Assert.Equal(6, drive.Uploads);
        Assert.True(state.IsHealthy(Dependencies.Drive));
        Assert.False(harness.Services.GetRequiredService<Breakers>().For(Dependencies.Drive).IsOpen);
        Directory.Delete(dataDirectory, recursive: true);
    }

    [DatabaseFact]
    public async Task TheAiRuntimeFailingFiveTimesIsNotSpawnedAgainForAMinuteAsync()
    {
        FakeAiRuntime model = new();
        for (int index = 0; index < 5; index++)
        {
            model.Fail(AiErrors.Unavailable, "claude: command not found");
        }

        ProbeTask task = new();
        ControllableClock clock = new();
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(TheAiRuntimeFailingFiveTimesIsNotSpawnedAgainForAMinuteAsync),
            clock: clock,
            services: services =>
            {
                services.AddSingleton<IAiRuntime>(model);
                services.AddSingleton(task);
                services.AddSingleton<IAiTaskDescriptor>(task);
                services.AddBotsAi();
            });
        IAi ai = harness.Services.GetRequiredService<IAi>();

        for (int index = 0; index < 5; index++)
        {
            AiResult<ProbeAnswer> failed = await ai.ExecuteAsync(task, new ProbeInput("q"), AiCall.None);
            Assert.Equal(AiErrors.Unavailable, failed.Error!.Code);
        }

        Assert.Equal(5, model.Calls);
        AiResult<ProbeAnswer> heldBack = await ai.ExecuteAsync(task, new ProbeInput("q"), AiCall.None);
        Assert.Equal(AiErrors.Unavailable, heldBack.Error!.Code);
        Assert.Equal(5, model.Calls); // nothing was spawned
        Assert.NotNull(heldBack.RunId); // but the refusal is a ledger row, like every other
        Assert.Equal(6, await RunsAsync(harness, AiOutcomes.Error));
        Assert.False(harness.Services.GetRequiredService<IServiceState>().IsHealthy(Dependencies.Ai));

        clock.Advance(Breaker.DefaultOpenFor);
        model.Respond("""{"answer":"back"}""");
        AiResult<ProbeAnswer> answered = await ai.ExecuteAsync(task, new ProbeInput("q"), AiCall.None);
        Assert.True(answered.IsSuccess, answered.Error?.ToString());
        Assert.Equal("back", answered.Output!.Answer);
        Assert.True(harness.Services.GetRequiredService<IServiceState>().IsHealthy(Dependencies.Ai));
    }

    [DatabaseFact]
    public async Task TelegramNotAnsweringFiveSendsMakesTheOutboxWaitAMinuteAsync()
    {
        ControllableClock clock = new();
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(TelegramNotAnsweringFiveSendsMakesTheOutboxWaitAMinuteAsync), clock: clock, bot: "main");

        // Five people, one message each: the outbox sends one message per chat and pass, so five failures take one pass.
        List<UserInfo> foremen = [];
        for (int index = 0; index < 5; index++)
        {
            foremen.Add((await harness.Users.CreateAsync(new NewUser($"Прораб {index}", $"+38050123456{index}", RoleCodes.Foreman, TelegramUserId: 100 + index), actorUserId: null)).Value);
        }

        await harness.ReloadAsync();
        harness.Transport!.OnSend = (_, _) => new SendResult(SendOutcome.Unavailable, null, "Telegram: 502 Bad Gateway");
        NotificationsWorker outbox = harness.Worker;

        foreach (UserInfo foreman in foremen)
        {
            await harness.Notify.ResultAsync(new NotifySubject(ModuleCodes.Expenses, "submission", foreman.Id, foreman.Id), new FlowResult(ProcessingStates.Done, "result"));
        }

        Assert.Equal(5, await outbox.RunPassAsync(CancellationToken.None)); // five tries, five failures
        Assert.True(harness.Services.GetRequiredService<Breakers>().For(Dependencies.Telegram).IsOpen);
        Assert.False(harness.Services.GetRequiredService<IServiceState>().IsHealthy(Dependencies.Telegram));

        // Three more, due now: the pass claims nothing while the breaker is open — the rows stay, Telegram is left alone.
        foreach (UserInfo foreman in foremen.Take(3))
        {
            await harness.Notify.ResultAsync(new NotifySubject(ModuleCodes.Expenses, "submission", 100 + foreman.Id, foreman.Id), new FlowResult(ProcessingStates.Done, "another result"));
        }

        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(0, await outbox.RunPassAsync(CancellationToken.None));
        Assert.Equal(8, await PendingAsync(harness));

        // Telegram is back and the outage's minute (and the failed rows' own minute of backoff) is over: the trial
        // pass goes through — one message per chat — and the rest follow on the next.
        harness.Transport.OnSend = null;
        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(5, await outbox.RunPassAsync(CancellationToken.None));
        Assert.Equal(3, await outbox.RunPassAsync(CancellationToken.None));
        Assert.Equal(0, await PendingAsync(harness));
        Assert.True(harness.Services.GetRequiredService<IServiceState>().IsHealthy(Dependencies.Telegram));
        Assert.False(harness.Services.GetRequiredService<Breakers>().For(Dependencies.Telegram).IsOpen);
    }

    /// <summary>
    /// The second open period of an outage: the rows have backed off five minutes, so the trial pass at +120 s claims
    /// nothing. Until 2026-10-02 that pass consumed the trial for good and the outbox never sent again; now the trial
    /// goes back, and when Telegram answers the rows go out.
    /// </summary>
    [DatabaseFact]
    public async Task ATrialPassThatClaimsNothingDoesNotStopTheOutboxForGoodAsync()
    {
        ControllableClock clock = new();
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(ATrialPassThatClaimsNothingDoesNotStopTheOutboxForGoodAsync), clock: clock, bot: "main");

        List<UserInfo> foremen = [];
        for (int index = 0; index < 5; index++)
        {
            foremen.Add((await harness.Users.CreateAsync(new NewUser($"Прораб {index}", $"+38050123457{index}", RoleCodes.Foreman, TelegramUserId: 200 + index), actorUserId: null)).Value);
        }

        await harness.ReloadAsync();
        harness.Transport!.OnSend = (_, _) => new SendResult(SendOutcome.Unavailable, null, "Telegram: 502 Bad Gateway");
        NotificationsWorker outbox = harness.Worker;
        Breaker breaker = harness.Services.GetRequiredService<Breakers>().For(Dependencies.Telegram);

        foreach (UserInfo foreman in foremen)
        {
            await harness.Notify.ResultAsync(new NotifySubject(ModuleCodes.Expenses, "submission", foreman.Id, foreman.Id), new FlowResult(ProcessingStates.Done, "result"));
        }

        Assert.Equal(5, await outbox.RunPassAsync(CancellationToken.None)); // five failures: open, rows back off a minute
        Assert.True(breaker.IsOpen);

        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(5, await outbox.RunPassAsync(CancellationToken.None)); // the trial fails again: open, rows back off five minutes
        Assert.True(breaker.IsOpen);

        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(0, await outbox.RunPassAsync(CancellationToken.None)); // the trial pass with nothing due

        // Telegram is back and the rows are due: they go out.
        harness.Transport.OnSend = null;
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(5, await outbox.RunPassAsync(CancellationToken.None));
        Assert.Equal(0, await PendingAsync(harness));
        Assert.False(breaker.IsOpen);
    }

    private static async Task<int> RunsAsync(MasterDataHarness harness, string outcome)
    {
        await using NpgsqlConnection connection = await harness.OpenOwnerAsync();
        await using NpgsqlCommand command = new("SELECT count(*) FROM core.ai_runs WHERE outcome = @outcome", connection);
        command.Parameters.AddWithValue("outcome", outcome);
        return (int)(long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<int> PendingAsync(MasterDataHarness harness)
    {
        await using NpgsqlConnection connection = await harness.OpenOwnerAsync();
        await using NpgsqlCommand command = new("SELECT count(*) FROM core.notifications WHERE status = 'pending'", connection);
        return (int)(long)(await command.ExecuteScalarAsync())!;
    }
}

public sealed record ProbeInput(string Text);

public sealed record ProbeAnswer(string Answer);

/// <summary>A task with a one-word prompt (<c>Prompts/expenses/probe.v1.md</c>), enough to drive the executor.</summary>
public sealed class ProbeTask : IAiTask<ProbeInput, ProbeAnswer>
{
    public string Code => "expenses.probe";

    public string ModuleCode => ModuleCodes.Expenses;

    public int PromptVersion => 1;

    public string Schema => """{"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"]}""";

    public string BuildPrompt(string promptTemplate, ProbeInput input) => promptTemplate + ":" + input.Text;

    public Result<ProbeAnswer> Parse(string json, ProbeInput input) =>
        new ProbeAnswer(System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("answer").GetString() ?? string.Empty);
}
