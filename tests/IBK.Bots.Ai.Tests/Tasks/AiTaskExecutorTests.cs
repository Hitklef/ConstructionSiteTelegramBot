using IBK.Bots.Ai.Budget;
using IBK.Bots.Ai.DependencyInjection;
using IBK.Bots.Ai.Invoices;
using IBK.Bots.Ai.Runtime;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Data;
using IBK.Bots.Core.Data.Ai;
using IBK.Bots.Core.Resilience;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace IBK.Bots.Ai.Tests.Tasks;

/// <summary>
/// The executor against the ledger (plan/11 §4, §7 A03): budget → prompt → runtime → parse → validate → <c>ai_runs</c>,
/// with a canned model so that what is tested is the door, not what is behind it.
/// </summary>
public sealed class AiTaskExecutorTests
{
    /// <summary>A03: a spent budget refuses the call before any process exists; the refusal is a row and the module hears "unavailable".</summary>
    [DatabaseFact]
    public async Task ASpentBudgetRefusesBeforeAnyProcessAndSaysSoOnceAsync()
    {
        FakeAiRuntime model = new FakeAiRuntime().Respond("""{"answer":"never asked"}""");
        await using AiHarness harness = await AiHarness.StartAsync(nameof(ASpentBudgetRefusesBeforeAnyProcessAndSaysSoOnceAsync), model);
        await harness.Platform.SettingsAdministration.SetGlobalAsync(AiBudget.ModuleSetting(ModuleCodes.Expenses), "1", actorUserId: null);
        await harness.Platform.ReloadAsync();
        await harness.SpendAsync(ModuleCodes.Expenses, 1.25m);

        AiResult<EchoAnswer> first = await harness.Ai.ExecuteAsync(harness.Task, new EchoInput("чек"), AiCall.None);
        AiResult<EchoAnswer> second = await harness.Ai.ExecuteAsync(harness.Task, new EchoInput("чек"), AiCall.None);

        Assert.Equal(0, model.Calls);
        Assert.Equal(AiOutcomes.BudgetExceeded, first.Outcome);
        Assert.True(first.IsUnavailable);
        Assert.False(first.IsSuccess);
        Assert.Equal(AiErrors.BudgetExceeded, first.Error!.Code);
        Assert.NotNull(first.RunId);
        Assert.Equal(2, await harness.RunsAsync(AiOutcomes.BudgetExceeded));
        Assert.Single(harness.Platform.Monitoring.Messages, message => message.Definition.Code == CoreEvents.AiBudgetExceeded);
        Assert.Equal(AiOutcomes.BudgetExceeded, second.Outcome);
    }

    /// <summary>
    /// A spent budget and a switched-off model both leave the dependency degraded, so the next acknowledgement promises
    /// no recognition (NOTIFICATIONS §3.7) — and a module that asks can tell both from a hiccup: <see cref="AiErrors.IsFinal"/>
    /// says there is no point in a second attempt. Until 2026-10-02 neither touched the service state, so the person
    /// read «розпізнаю» on a photo nobody was going to recognise.
    /// </summary>
    [DatabaseFact]
    public async Task ASpentBudgetAndASwitchedOffModelDegradeTheDependencyAndAreFinalAsync()
    {
        FakeAiRuntime model = new FakeAiRuntime().Respond("""{"answer":"never asked"}""");
        await using AiHarness harness = await AiHarness.StartAsync(nameof(ASpentBudgetAndASwitchedOffModelDegradeTheDependencyAndAreFinalAsync), model);
        IServiceState services = harness.Platform.Services.GetRequiredService<IServiceState>();
        Assert.True(services.IsHealthy(Dependencies.Ai));

        model.Enabled = false;
        AiResult<EchoAnswer> off = await harness.Ai.ExecuteAsync(harness.Task, new EchoInput("чек"), AiCall.None);

        Assert.Equal(AiErrors.Disabled, off.Error!.Code);
        Assert.True(AiErrors.IsFinal(off.Error.Code));
        Assert.False(services.IsHealthy(Dependencies.Ai));
        // Switched off is a configuration, not an outage: nothing for the monitoring group.
        Assert.DoesNotContain(harness.Platform.Monitoring.Messages, message => message.Definition.Code == CoreEvents.AiUnavailable);

        model.Enabled = true;
        services.Restore(Dependencies.Ai);
        await harness.Platform.SettingsAdministration.SetGlobalAsync(AiBudget.ModuleSetting(ModuleCodes.Expenses), "1", actorUserId: null);
        await harness.Platform.ReloadAsync();
        await harness.SpendAsync(ModuleCodes.Expenses, 1.25m);
        AiResult<EchoAnswer> spent = await harness.Ai.ExecuteAsync(harness.Task, new EchoInput("чек"), AiCall.None);

        Assert.Equal(AiErrors.BudgetExceeded, spent.Error!.Code);
        Assert.True(AiErrors.IsFinal(spent.Error.Code));
        Assert.False(services.IsHealthy(Dependencies.Ai));
        Assert.False(AiErrors.IsFinal(AiErrors.Unavailable));
        Assert.False(AiErrors.IsFinal(AiErrors.Timeout));
        Assert.Equal(0, model.Calls);
    }

    /// <summary>A limit of zero is "count, don't cap": the call goes ahead and the ledger gets its cost.</summary>
    [DatabaseFact]
    public async Task AZeroLimitCountsWithoutCappingAndTheLedgerKeepsTheCostAsync()
    {
        FakeAiRuntime model = new FakeAiRuntime().Respond("""{"answer":"Цемент М500"}""", costUsd: 0.0421m, inputTokens: 5000, outputTokens: 120);
        await using AiHarness harness = await AiHarness.StartAsync(nameof(AZeroLimitCountsWithoutCappingAndTheLedgerKeepsTheCostAsync), model);
        await harness.SpendAsync(ModuleCodes.Expenses, 999m);

        AiResult<EchoAnswer> result = await harness.Ai.ExecuteAsync(
            harness.Task,
            new EchoInput("чек"),
            new AiCall("submission", 42, null, Guid.CreateVersion7()));

        Assert.True(result.IsSuccess);
        Assert.Equal("Цемент М500", result.Output!.Answer);
        Assert.Equal((0.0421m, 5000L, 120L, "fake-model"), (result.Usage.CostUsd, result.Usage.InputTokens, result.Usage.OutputTokens, result.Usage.Model));
        Assert.Equal(1, model.Calls);
        Assert.Contains("TEMPLATE:чек", model.Requests.Single().Prompt, StringComparison.Ordinal);

        (string outcome, decimal cost, string task, int version, string subjectType, long subjectId) = await harness.LastRunAsync();
        Assert.Equal((AiOutcomes.Ok, 0.0421m, EchoTask.TaskCode, 1, "submission", 42L), (outcome, cost, task, version, subjectType, subjectId));
    }

    /// <summary>An answer the task refuses is still a call that cost money: a row with the reason, and no output.</summary>
    [DatabaseFact]
    public async Task AnAnswerTheTaskRefusesIsRecordedAsAnErrorAsync()
    {
        FakeAiRuntime model = new FakeAiRuntime().Respond("""{"answer":""}""");
        await using AiHarness harness = await AiHarness.StartAsync(nameof(AnAnswerTheTaskRefusesIsRecordedAsAnErrorAsync), model);

        AiResult<EchoAnswer> result = await harness.Ai.ExecuteAsync(harness.Task, new EchoInput("x"), AiCall.None);

        Assert.False(result.IsSuccess);
        Assert.False(result.IsUnavailable);
        Assert.Equal(AiOutcomes.Error, result.Outcome);
        Assert.Equal(AiErrors.InvalidOutput, result.Error!.Code);
        Assert.Contains("empty", result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(1, await harness.RunsAsync(AiOutcomes.Error));
        Assert.Single(harness.Platform.Monitoring.Messages, message => message.Definition.Code == CoreEvents.AiFailed);
    }

    /// <summary>A CLI that cannot start degrades the AI dependency for everybody and is reported once; the next good call restores it.</summary>
    [DatabaseFact]
    public async Task AMissingCliDegradesTheDependencyOnceAndAWorkingCallRestoresItAsync()
    {
        FakeAiRuntime model = new FakeAiRuntime()
            .Fail(AiErrors.Unavailable, "\"claude\" could not be started")
            .Fail(AiErrors.Unavailable, "\"claude\" could not be started")
            .Respond("""{"answer":"back"}""");
        await using AiHarness harness = await AiHarness.StartAsync(nameof(AMissingCliDegradesTheDependencyOnceAndAWorkingCallRestoresItAsync), model);
        IServiceState services = harness.Platform.Services.GetRequiredService<IServiceState>();

        AiResult<EchoAnswer> down = await harness.Ai.ExecuteAsync(harness.Task, new EchoInput("x"), AiCall.None);
        await harness.Ai.ExecuteAsync(harness.Task, new EchoInput("x"), AiCall.None);

        Assert.True(down.IsUnavailable);
        Assert.Equal(AiErrors.Unavailable, down.Error!.Code);
        Assert.False(services.IsHealthy(Dependencies.Ai));
        Assert.Single(harness.Platform.Monitoring.Messages, message => message.Definition.Code == CoreEvents.AiUnavailable);
        Assert.Equal(2, await harness.RunsAsync(AiOutcomes.Error));

        AiResult<EchoAnswer> back = await harness.Ai.ExecuteAsync(harness.Task, new EchoInput("x"), AiCall.None);

        Assert.True(back.IsSuccess);
        Assert.True(services.IsHealthy(Dependencies.Ai));
    }

    /// <summary>A timeout is its own outcome in the ledger — the question "how often does the model not answer in time?" has an answer.</summary>
    [DatabaseFact]
    public async Task ATimeoutIsItsOwnOutcomeAsync()
    {
        FakeAiRuntime model = new FakeAiRuntime().Fail(AiErrors.Timeout, "claude did not answer within 180 s", costUsd: 0.01m);
        await using AiHarness harness = await AiHarness.StartAsync(nameof(ATimeoutIsItsOwnOutcomeAsync), model);

        AiResult<EchoAnswer> result = await harness.Ai.ExecuteAsync(harness.Task, new EchoInput("x"), AiCall.None);

        Assert.Equal(AiOutcomes.Timeout, result.Outcome);
        Assert.False(result.IsUnavailable);
        Assert.Equal(1, await harness.RunsAsync(AiOutcomes.Timeout));
    }

    /// <summary>
    /// A02: the synthetic invoice through the real pipeline and the invoice task — the OCR text reaches the
    /// prompt, the model (canned) answers with lines and totals, and the ledger has the row. Skipped without the tools.
    /// </summary>
    [DatabaseFact]
    public async Task TheInvoiceGoesThroughVisionIntoThePromptAndComesBackAsLinesAsync()
    {
        ProcessRunner runner = new(NullLogger<ProcessRunner>.Instance);
        bool tools = (await runner.RunAsync(new ProcessRequest("tesseract", ["--list-langs"], TimeSpan.FromSeconds(20)), CancellationToken.None)) is { Succeeded: true } langs
            && (langs.StandardOutput + langs.StandardError).Contains("ukr", StringComparison.Ordinal)
            && (await runner.RunAsync(new ProcessRequest("convert", ["-version"], TimeSpan.FromSeconds(20)), CancellationToken.None)).Succeeded;
        if (!tools)
        {
            return; // Tesseract with ukr data and ImageMagick are in the image; a developer machine may lack them
        }

        const string answer = """
            {"readable":true,"documents":[
              {"pages":[1],"doc_no":"РН-4512","doc_date":"05.08.2026","supplier":"ТОВ «Будпостач»",
               "prices_include_vat":true,"total":18200.00,"total_with_vat":null,
               "items":[
                 {"name":"Цемент ПЦ І-500, мішок 25 кг","unit":"шт","qty":40,"price":215.00,"sum":8600.00},
                 {"name":"Арматура А500С Ø12","unit":"м","qty":200,"price":38.50,"sum":7700.00},
                 {"name":"Суміш ЦПС М150, 25 кг","unit":"шт","qty":20,"price":95.00,"sum":1900.00}]}],
             "notes":null}
            """;
        FakeAiRuntime model = new FakeAiRuntime().Respond(answer, costUsd: 0.035m);
        await using AiHarness harness = await AiHarness.StartAsync(nameof(TheInvoiceGoesThroughVisionIntoThePromptAndComesBackAsLinesAsync), model);
        IVision vision = harness.Platform.Services.GetRequiredService<IVision>();
        ExtractInvoicesTask task = harness.Platform.Services.GetRequiredService<ExtractInvoicesTask>();
        string invoice = Path.Combine(AppContext.BaseDirectory, "Assets", "invoice-sample.png");

        using VisionResult seen = await vision.AnalyseAsync(new VisionRequest(DocumentProfiles.Invoice, [invoice], ModuleCodes.Materials));
        AiResult<RecognizedInvoiceSet> result = await harness.Ai.ExecuteAsync(task, InvoiceTaskInput.From(seen), new AiCall("delivery", 12));

        Assert.True(result.IsSuccess, result.Error?.ToString());
        AiRunRequest request = model.Requests.Single();
        Assert.Contains("РН-4512", request.Prompt, StringComparison.Ordinal); // what OCR read is in the prompt
        Assert.Contains("Сторінка 1 — OCR:", request.Prompt, StringComparison.Ordinal);
        Assert.Equal(seen.ImagesForModel, request.Attachments); // and the invoice profile always shows the page
        Assert.Single(request.Attachments);

        RecognizedInvoice recognised = Assert.Single(result.Output!.Documents);
        Assert.Equal(("РН-4512", "2026-08-05", 3), (recognised.DocNo, recognised.DocDate, recognised.Items.Count));
        Assert.Equal(1_820_000L, recognised.TotalDocKop);
        Assert.Equal((40d, 21500L, 860000L), (recognised.Items[0].Qty, recognised.Items[0].PriceKop, recognised.Items[0].SumKop));
        Assert.Equal(recognised.TotalDocKop, recognised.RowsTotalKop);

        (string outcome, decimal cost, string taskCode, _, string subjectType, long subjectId) = await harness.LastRunAsync();
        Assert.Equal((AiOutcomes.Ok, 0.035m, ExtractInvoicesTask.TaskCode, "delivery", 12L), (outcome, cost, taskCode, subjectType, subjectId));
    }

    /// <summary>The start sequence insists on every task's prompt file (plan/11 §4) and refuses a module code it does not know.</summary>
    [DatabaseFact]
    public async Task TheStartupCheckInsistsOnAPromptForEveryTaskAsync()
    {
        await using AiHarness harness = await AiHarness.StartAsync(nameof(TheStartupCheckInsistsOnAPromptForEveryTaskAsync), new FakeAiRuntime());

        harness.Platform.Services.VerifyAiTasks(); // the invoice task and the echo task both have their templates

        ServiceCollection broken = new();
        broken.AddSingleton<IAiTaskDescriptor>(new Unprompted());
        await using ServiceProvider provider = broken.BuildServiceProvider();
        InvalidOperationException refusal = Assert.Throws<InvalidOperationException>(() => provider.VerifyAiTasks());
        Assert.Contains("no embedded resource", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("nowhere", refusal.Message, StringComparison.Ordinal);
    }

    private sealed class Unprompted : IAiTaskDescriptor
    {
        public string Code => "expenses.unprompted";

        public string ModuleCode => "nowhere";

        public int PromptVersion => 1;
    }
}

/// <summary>The platform with the AI module and a canned model, plus the questions the tests ask of the ledger.</summary>
public sealed class AiHarness : IAsyncDisposable
{
    private AiHarness(MasterDataHarness platform, EchoTask task)
    {
        Platform = platform;
        Task = task;
    }

    public MasterDataHarness Platform { get; }

    public EchoTask Task { get; }

    public IAi Ai => Platform.Services.GetRequiredService<IAi>();

    public static async Task<AiHarness> StartAsync(string purpose, FakeAiRuntime model)
    {
        EchoTask task = new();
        MasterDataHarness platform = await MasterDataHarness.CreateAsync(
            purpose,
            services: services =>
            {
                services.AddSingleton<IAiRuntime>(model);
                services.AddSingleton(task);
                services.AddSingleton<IAiTaskDescriptor>(task);
                services.AddBotsAi();
            });
        return new AiHarness(platform, task);
    }

    /// <summary>A call that already happened this month, for the budget to find.</summary>
    public Task SpendAsync(string moduleCode, decimal usd) =>
        Platform.Services.GetRequiredService<AiRunStore>().RecordAsync(
            new AiRunRecord(moduleCode, "test.earlier", 1, "fake", "fake-model", 1000, 100, usd, 800, AiOutcomes.Ok, null, Guid.Empty, null, null),
            Platform.Clock?.UtcNow ?? DateTimeOffset.UtcNow,
            CancellationToken.None);

    public async Task<int> RunsAsync(string outcome)
    {
        await using NpgsqlConnection connection = await Platform.Services.GetRequiredService<IDatabaseConnections>().Runtime.OpenConnectionAsync();
        await using NpgsqlCommand command = new("SELECT count(*) FROM core.ai_runs WHERE outcome = @outcome AND task_code = @task", connection);
        command.Parameters.AddWithValue("outcome", outcome);
        command.Parameters.AddWithValue("task", EchoTask.TaskCode);
        return (int)(long)(await command.ExecuteScalarAsync())!;
    }

    public async Task<(string Outcome, decimal Cost, string Task, int Version, string SubjectType, long SubjectId)> LastRunAsync()
    {
        await using NpgsqlConnection connection = await Platform.Services.GetRequiredService<IDatabaseConnections>().Runtime.OpenConnectionAsync();
        await using NpgsqlCommand command = new("SELECT outcome, cost_usd, task_code, prompt_version, subject_type, subject_id FROM core.ai_runs ORDER BY id DESC LIMIT 1", connection);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetString(0), reader.GetDecimal(1), reader.GetString(2), reader.GetInt32(3), reader.GetString(4), reader.GetInt64(5));
    }

    public ValueTask DisposeAsync() => Platform.DisposeAsync();
}

public sealed record EchoInput(string Text);

public sealed record EchoAnswer(string Answer);

/// <summary>A task with nothing to it: the prompt is the template plus the text, the answer is one string that must not be empty.</summary>
public sealed class EchoTask : IAiTask<EchoInput, EchoAnswer>
{
    public const string TaskCode = "expenses.echo";

    public string Code => TaskCode;

    public string ModuleCode => ModuleCodes.Expenses;

    public int PromptVersion => 1;

    public string Schema => """{"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"]}""";

    public string BuildPrompt(string promptTemplate, EchoInput input) => promptTemplate + ":" + input.Text;

    public Result<EchoAnswer> Parse(string json, EchoInput input) =>
        new EchoAnswer(System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("answer").GetString() ?? string.Empty);

    public Result<EchoAnswer> Validate(EchoAnswer output, EchoInput input) =>
        output.Answer.Length == 0
            ? new AppError(AiErrors.InvalidOutput, ErrorLevel.Error, "the answer is empty")
            : output;
}
