namespace IBK.Bots.Ai.Runtime;

/// <summary>One call to the model, as the runtime sees it: text in, JSON out, files it may look at.</summary>
/// <param name="Prompt">The whole prompt; the runtime adds nothing to it.</param>
/// <param name="Schema">The JSON schema the answer must satisfy.</param>
/// <param name="Attachments">Files the model may read; their directories are the only ones opened to it.</param>
public sealed record AiRunRequest(string Prompt, string Schema, IReadOnlyList<string> Attachments);

/// <summary>What one call came back with: a payload or an error code, and always what it cost.</summary>
/// <param name="PayloadJson">The structured answer, as JSON text; <see langword="null"/> on failure.</param>
/// <param name="ErrorCode">One of <c>AiErrors</c> when there is no payload.</param>
/// <param name="ErrorDetail">What the CLI said, truncated, for the log and <c>ai_runs.error</c>.</param>
/// <param name="Model">The model that answered, when the envelope names it; otherwise the one asked for.</param>
/// <param name="InputTokens">Input tokens including cache writes and reads.</param>
/// <param name="OutputTokens">Output tokens.</param>
/// <param name="CostUsd">The CLI's own estimate.</param>
/// <param name="DurationMs">Wall time of the process.</param>
public sealed record AiRunResult(
    string? PayloadJson,
    string? ErrorCode,
    string? ErrorDetail,
    string? Model,
    long InputTokens,
    long OutputTokens,
    decimal CostUsd,
    long DurationMs)
{
    public bool IsSuccess => PayloadJson is not null;

    public static AiRunResult Failed(string code, string detail, string? model, long durationMs = 0) =>
        new(null, code, detail, model, 0, 0, 0, durationMs);
}

/// <summary>
/// The thing that talks to a model. There is one real implementation (<see cref="ClaudeCodeRuntime"/>) and one for
/// the tests; the abstraction exists so that every test of the executor, the budget and the tasks runs without a
/// CLI, a login or a bill.
/// </summary>
public interface IAiRuntime
{
    /// <summary>The value of <c>ai_runs.runtime</c>.</summary>
    string Name { get; }

    /// <summary>Whether a call can be attempted at all (configuration); the executor answers <c>ai.disabled</c> otherwise.</summary>
    bool Enabled { get; }

    /// <summary>The model being asked for, for the ledger when the envelope does not say.</summary>
    string Model { get; }

    Task<AiRunResult> RunAsync(AiRunRequest request, CancellationToken cancellationToken);
}
