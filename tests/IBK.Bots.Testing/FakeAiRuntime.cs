using System.Collections.Concurrent;
using IBK.Bots.Ai.Runtime;
using IBK.Bots.Core.Abstractions.Ai;

namespace IBK.Bots.Testing;

/// <summary>
/// The model, canned (ARCHITECTURE §1, plan/11 §4): every prompt it is handed is kept for the test to read, and the
/// answer is whatever the test queued — a structured payload with a made-up cost, or a failure with a code. No CLI,
/// no login, no bill, and a test of the executor or a task takes milliseconds.
/// </summary>
public sealed class FakeAiRuntime : IAiRuntime
{
    private readonly ConcurrentQueue<Func<AiRunRequest, AiRunResult>> _answers = new();

    public string Name => "fake";

    public bool Enabled { get; set; } = true;

    public string Model { get; set; } = "fake-model";

    /// <summary>Every request, in order; a test reads the prompt and the attachments the task built.</summary>
    public ConcurrentQueue<AiRunRequest> Requests { get; } = new();

    public int Calls => Requests.Count;

    /// <summary>What the model says next: a structured payload, with what it would have cost.</summary>
    public FakeAiRuntime Respond(string structuredOutputJson, decimal costUsd = 0.0123m, long inputTokens = 3120, long outputTokens = 210)
    {
        _answers.Enqueue(_ => new AiRunResult(structuredOutputJson, null, null, Model, inputTokens, outputTokens, costUsd, 1234));
        return this;
    }

    /// <summary>What the model says next, computed from the request — for a test that answers differently per prompt.</summary>
    public FakeAiRuntime Respond(Func<AiRunRequest, string> structuredOutputJson, decimal costUsd = 0.0123m)
    {
        _answers.Enqueue(request => new AiRunResult(structuredOutputJson(request), null, null, Model, 3120, 210, costUsd, 1234));
        return this;
    }

    /// <summary>The next call fails the way the CLI would: <see cref="AiErrors.Unavailable"/>, <see cref="AiErrors.Timeout"/>, <see cref="AiErrors.CliError"/>…</summary>
    public FakeAiRuntime Fail(string code, string detail = "as arranged by the test", decimal costUsd = 0)
    {
        _answers.Enqueue(_ => new AiRunResult(null, code, detail, Model, 0, 0, costUsd, 500));
        return this;
    }

    public Task<AiRunResult> RunAsync(AiRunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Requests.Enqueue(request);
        return Task.FromResult(_answers.TryDequeue(out Func<AiRunRequest, AiRunResult>? answer)
            ? answer(request)
            : AiRunResult.Failed(AiErrors.CliError, "the test queued no answer for this call", Model));
    }
}
