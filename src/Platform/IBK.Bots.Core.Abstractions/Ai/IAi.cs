namespace IBK.Bots.Core.Abstractions.Ai;

/// <summary>The values of <c>ai_runs.outcome</c> (DB_SCHEMA §1.7): how one call ended.</summary>
public static class AiOutcomes
{
    /// <summary>The model answered, the answer parsed and passed validation.</summary>
    public const string Ok = "ok";

    /// <summary>Anything else that went wrong once the call was made: the CLI failed, the JSON did not parse, validation refused it.</summary>
    public const string Error = "error";

    /// <summary>The runtime did not answer inside its budget and was killed.</summary>
    public const string Timeout = "timeout";

    /// <summary>The month's money was spent before the call — no process was started (plan/11 §4).</summary>
    public const string BudgetExceeded = "budget_exceeded";

    public static IReadOnlyList<string> All { get; } = [Ok, Error, Timeout, BudgetExceeded];
}

/// <summary>
/// The stable codes of what can go wrong around a model call. They are <see cref="AppError.Code"/> values, not event
/// codes: a module reads them to decide what to do, and the catalogue events (<c>core.ai_*</c>) are what the
/// monitoring group hears about.
/// </summary>
public static class AiErrors
{
    /// <summary>AI is switched off by configuration (empty executable path); nothing was attempted.</summary>
    public const string Disabled = "ai.disabled";

    /// <summary>The runtime cannot be started on this machine: the CLI is missing or its login is gone.</summary>
    public const string Unavailable = "ai.unavailable";

    /// <summary>The month's budget is spent; see <see cref="AiOutcomes.BudgetExceeded"/>.</summary>
    public const string BudgetExceeded = "ai.budget_exceeded";

    public const string Timeout = "ai.timeout";

    /// <summary>The CLI ran and reported a failure of its own (<c>is_error</c>, non-zero exit).</summary>
    public const string CliError = "ai.cli_error";

    /// <summary>The CLI produced something that is not its JSON envelope.</summary>
    public const string NoJson = "ai.no_json";

    /// <summary>The model's answer parsed as JSON but the task could not accept it.</summary>
    public const string InvalidOutput = "ai.invalid_output";

    /// <summary>The reasons that are not this input's fault: the module degrades instead of retrying.</summary>
    public static bool IsUnavailability(string? code) => code is Disabled or Unavailable or BudgetExceeded;

    /// <summary>
    /// An unavailability no retry will cure: AI switched off by configuration, or the month's budget spent. A module
    /// gives up on the first of these instead of five times a minute apart (2026-10-02); <see cref="Unavailable"/> —
    /// the CLI not starting, not logged in, not answering — stays worth the retries.
    /// </summary>
    public static bool IsFinal(string? code) => code is Disabled or BudgetExceeded;
}

/// <summary>Who and what a call is about, for <c>ai_runs</c> and the log; every field is optional.</summary>
/// <param name="SubjectType">The module's word for the thing — <c>submission</c>, <c>delivery</c>.</param>
/// <param name="SubjectId">Its id in the module's schema.</param>
/// <param name="UserId">The person whose photo or text it is.</param>
/// <param name="CorrelationId">The trail; the ambient one when <see langword="null"/>.</param>
public sealed record AiCall(
    string? SubjectType = null,
    long? SubjectId = null,
    long? UserId = null,
    Guid? CorrelationId = null)
{
    public static AiCall None { get; } = new();
}

/// <summary>What one call cost, as the runtime reported it.</summary>
/// <param name="Model">The model that actually answered, when the runtime says; otherwise the one asked for.</param>
/// <param name="InputTokens">Input tokens including cache reads and writes.</param>
/// <param name="OutputTokens">Output tokens.</param>
/// <param name="CostUsd">The runtime's own estimate in USD.</param>
/// <param name="DurationMs">Wall time of the process.</param>
public sealed record AiUsage(string? Model, long InputTokens, long OutputTokens, decimal CostUsd, long DurationMs)
{
    public static AiUsage None { get; } = new(null, 0, 0, 0, 0);
}

/// <summary>Factories of <see cref="AiResult{TOutput}"/> (CA1000 keeps generic types free of static members).</summary>
public static class AiResult
{
    public static AiResult<TOutput> Success<TOutput>(TOutput output, long? runId, AiUsage usage)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(usage);
        return new(output, AiOutcomes.Ok, null, runId, usage);
    }

    public static AiResult<TOutput> Failure<TOutput>(string outcome, AppError error, long? runId = null, AiUsage? usage = null)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(default, outcome, error, runId, usage ?? AiUsage.None);
    }
}

/// <summary>
/// The answer of <see cref="IAi.ExecuteAsync{TInput, TOutput}"/>: the output when everything held, otherwise the
/// outcome and the error — and in both cases the row id in <c>ai_runs</c> and what it cost, because a failed call
/// costs money too.
/// </summary>
/// <typeparam name="TOutput">The task's output type.</typeparam>
public sealed class AiResult<TOutput>
{
    internal AiResult(TOutput? output, string outcome, AppError? error, long? runId, AiUsage usage)
    {
        Output = output;
        Outcome = outcome;
        Error = error;
        RunId = runId;
        Usage = usage;
    }

    /// <summary>The validated output; <see langword="null"/> unless <see cref="IsSuccess"/>.</summary>
    public TOutput? Output { get; }

    /// <summary>One of <see cref="AiOutcomes"/>.</summary>
    public string Outcome { get; }

    /// <summary>Why there is no output; its code is one of <see cref="AiErrors"/>.</summary>
    public AppError? Error { get; }

    /// <summary>The <c>ai_runs</c> row, when one was written.</summary>
    public long? RunId { get; }

    public AiUsage Usage { get; }

    public bool IsSuccess => Error is null && Output is not null;

    /// <summary>
    /// AI cannot serve right now and this input is not the reason — the budget is spent, the CLI is missing, AI is
    /// off. The module falls back (asks the office to enter the data) rather than retrying.
    /// </summary>
    public bool IsUnavailable => AiErrors.IsUnavailability(Error?.Code);
}

/// <summary>
/// The one door to the model (plan/11 §4): a module hands over a task and its input and gets a typed result. Behind
/// the door, in this order: the month's budget is checked before any process is started; the prompt is built on the
/// task's versioned template; the runtime runs with its tools restricted to reading the attachments; the answer is
/// parsed and validated by the task; and the call is written to <c>ai_runs</c> whatever happened. Never on the tap
/// path — a call takes seconds — so the caller is a job or a module's own worker.
/// </summary>
public interface IAi
{
    /// <summary>Whether a runtime is configured at all; <see langword="false"/> means every call ends in <see cref="AiErrors.Disabled"/>.</summary>
    bool Enabled { get; }

    Task<AiResult<TOutput>> ExecuteAsync<TInput, TOutput>(
        IAiTask<TInput, TOutput> task,
        TInput input,
        AiCall context,
        CancellationToken cancellationToken = default);
}
