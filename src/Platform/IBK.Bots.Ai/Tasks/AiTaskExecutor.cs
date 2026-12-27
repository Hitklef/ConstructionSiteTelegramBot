using IBK.Bots.Ai.Budget;
using IBK.Bots.Ai.Runtime;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Data.Ai;
using IBK.Bots.Core.Resilience;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Ai.Tasks;

/// <summary>
/// <see cref="IAi"/> (plan/11 §4): budget → prompt → runtime → parse → validate → ledger, in that order and always all
/// the way to the ledger. Two things it owns that a module must never have to remember: that a call is refused
/// <i>before</i> a process exists when the money is gone, and that the platform's <see cref="IServiceState"/> learns
/// the truth about the model — degraded the moment the CLI cannot start, restored the moment a call works — which is
/// what lets an acknowledgement say "recognition is unavailable, the office will enter it" instead of going quiet.
/// </summary>
public sealed partial class AiTaskExecutor(
    IAiRuntime runtime,
    PromptRegistry prompts,
    AiBudget budget,
    AiRunStore runs,
    Breakers breakers,
    IServiceState state,
    IIncidentService incidents,
    IOperationTimer timer,
    IClock clock,
    ILogger<AiTaskExecutor> logger) : IAi
{
    private int _unavailableReported;

    public bool Enabled => runtime.Enabled;

    public async Task<AiResult<TOutput>> ExecuteAsync<TInput, TOutput>(
        IAiTask<TInput, TOutput> task,
        TInput input,
        AiCall context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(context);

        if (!runtime.Enabled)
        {
            // Nothing was attempted and nothing was spent: not a ledger row, just the honest answer — and the
            // platform's state says so, so the next acknowledgement promises no recognition (NOTIFICATIONS §3.7).
            state.DegradeByConfiguration(Dependencies.Ai, Dependencies.TextKey(Dependencies.Ai));
            return AiResult.Failure<TOutput>(AiOutcomes.Error, new AppError(AiErrors.Disabled, ErrorLevel.Info, "AI is switched off by configuration"));
        }

        if (await budget.CheckAsync(task.ModuleCode, cancellationToken) is { } exceeded)
        {
            // The money is gone for the month: every acknowledgement from here on says the office enters it by hand
            // (NOTIFICATIONS §3.7/§9), and a module that asks hears it before any process exists.
            state.Degrade(Dependencies.Ai, Dependencies.TextKey(Dependencies.Ai));
            long refused = await RecordAsync(task, context, AiUsage.None with { Model = runtime.Model }, AiOutcomes.BudgetExceeded, exceeded.Detail, cancellationToken);
            return AiResult.Failure<TOutput>(AiOutcomes.BudgetExceeded, new AppError(AiErrors.BudgetExceeded, ErrorLevel.Notice, exceeded.Detail), refused);
        }

        Breaker circuit = breakers.For(Dependencies.Ai);
        if (!circuit.Allow())
        {
            // The runtime failed to start five times in a row (SECURITY §4): nothing is spawned for a minute, and the
            // module hears the same honest answer it would get from a failed start — as a ledger row, like every refusal.
            string waiting = $"{AiErrors.Unavailable}: the runtime is degraded, waiting {circuit.RemainingOpen.TotalSeconds:0} s before the next attempt";
            long heldBack = await RecordAsync(task, context, AiUsage.None with { Model = runtime.Model }, AiOutcomes.Error, waiting, cancellationToken);
            return AiResult.Failure<TOutput>(AiOutcomes.Error, new AppError(AiErrors.Unavailable, ErrorLevel.Error, waiting), heldBack);
        }

        string prompt = task.BuildPrompt(prompts.Template(task), input);
        IReadOnlyList<string> attachments = task.Attachments(input);

        AiRunResult run;
        using (timer.Track("ai." + task.Code))
        {
            run = await runtime.RunAsync(new AiRunRequest(prompt, task.Schema, attachments), cancellationToken);
        }

        AiUsage usage = new(run.Model ?? runtime.Model, run.InputTokens, run.OutputTokens, run.CostUsd, run.DurationMs);
        if (!run.IsSuccess)
        {
            return await FailedRunAsync<TOutput>(task, context, run, usage, cancellationToken);
        }

        // The model answered: the dependency is healthy whatever the answer turns out to be worth.
        circuit.Succeeded();
        Interlocked.Exchange(ref _unavailableReported, 0);

        Result<TOutput> parsed = task.Parse(run.PayloadJson!, input);
        if (parsed.IsSuccess)
        {
            parsed = task.Validate(parsed.Value, input);
        }

        if (!parsed.IsSuccess)
        {
            string detail = $"{AiErrors.InvalidOutput}: {parsed.Error.Detail}";
            long invalid = await RecordAsync(task, context, usage, AiOutcomes.Error, detail, cancellationToken);
            LogRejected(logger, task.Code, parsed.Error.Detail);
            await incidents.RecordAsync(
                new AppError(CoreEvents.AiFailed, ErrorLevel.Notice, $"{task.Code}: {detail}"),
                Context(task, context),
                cancellationToken);
            return AiResult.Failure<TOutput>(
                AiOutcomes.Error,
                new AppError(AiErrors.InvalidOutput, ErrorLevel.Error, parsed.Error.Detail) { Cause = parsed.Error.Cause },
                invalid,
                usage);
        }

        long ok = await RecordAsync(task, context, usage, AiOutcomes.Ok, null, cancellationToken);
        LogRan(logger, task.Code, usage.Model ?? "?", usage.InputTokens, usage.OutputTokens, usage.CostUsd, usage.DurationMs);
        return AiResult.Success(parsed.Value, ok, usage);
    }

    private async Task<AiResult<TOutput>> FailedRunAsync<TOutput>(
        IAiTaskDescriptor task,
        AiCall context,
        AiRunResult run,
        AiUsage usage,
        CancellationToken cancellationToken)
    {
        string code = run.ErrorCode ?? AiErrors.CliError;
        string detail = $"{code}: {run.ErrorDetail}";
        string outcome = code == AiErrors.Timeout ? AiOutcomes.Timeout : AiOutcomes.Error;
        long runId = await RecordAsync(task, context, usage, outcome, detail, cancellationToken);

        if (code is AiErrors.Unavailable or AiErrors.Disabled or AiErrors.Timeout)
        {
            // The CLI is not there, not logged in, or not answering: every module must know before its next
            // acknowledgement, and the admin once — not once per photo of a foreman who keeps trying. Five in a row
            // open the breaker (SECURITY §4).
            if (breakers.For(Dependencies.Ai).Failed())
            {
                LogBreakerOpened(logger, Breaker.DefaultThreshold, Breaker.DefaultOpenFor.TotalSeconds);
            }

            if (Interlocked.Exchange(ref _unavailableReported, 1) == 0)
            {
                await incidents.RecordAsync(
                    new AppError(CoreEvents.AiUnavailable, ErrorLevel.Error, detail),
                    Context(task, context),
                    cancellationToken);
            }
        }
        else
        {
            await incidents.RecordAsync(
                new AppError(CoreEvents.AiFailed, ErrorLevel.Notice, $"{task.Code}: {detail}"),
                Context(task, context),
                cancellationToken);
        }

        ErrorLevel level = code is AiErrors.Unavailable or AiErrors.Disabled ? ErrorLevel.Error : ErrorLevel.Notice;
        return AiResult.Failure<TOutput>(outcome, new AppError(code, level, run.ErrorDetail ?? code), runId, usage);
    }

    private Task<long> RecordAsync(IAiTaskDescriptor task, AiCall context, AiUsage usage, string outcome, string? error, CancellationToken cancellationToken) =>
        runs.RecordAsync(
            new AiRunRecord(
                task.ModuleCode,
                task.Code,
                task.PromptVersion,
                runtime.Name,
                usage.Model,
                usage.InputTokens,
                usage.OutputTokens,
                usage.CostUsd,
                usage.DurationMs,
                outcome,
                error,
                context.CorrelationId ?? CorrelationScope.Id ?? Guid.Empty,
                context.SubjectType,
                context.SubjectId),
            clock.UtcNow,
            cancellationToken);

    private static IncidentContext Context(IAiTaskDescriptor task, AiCall context) =>
        new(
            ModuleCode: ModuleCodes.IsKnown(task.ModuleCode) ? task.ModuleCode : ModuleCodes.Core,
            CorrelationId: context.CorrelationId,
            UserId: context.UserId,
            SubjectType: context.SubjectType,
            SubjectId: context.SubjectId);

    [LoggerMessage(Level = LogLevel.Information, Message = "AI {Task} answered with {Model}: {InputTokens}/{OutputTokens} tokens, ${Cost:0.####}, {Ms} ms")]
    private static partial void LogRan(ILogger logger, string task, string model, long inputTokens, long outputTokens, decimal cost, long ms);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The AI runtime failed {Threshold} times in a row; calls wait {Seconds} s before the next try")]
    private static partial void LogBreakerOpened(ILogger logger, int threshold, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "AI {Task} answered, but the answer was refused: {Detail}")]
    private static partial void LogRejected(ILogger logger, string task, string detail);
}
