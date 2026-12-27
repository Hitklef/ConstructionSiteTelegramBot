namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.ai_runs</c> (DB_SCHEMA §1.7): one row per model call, made or refused. It is the ledger the monthly
/// budget is summed from and the answer to "what did recognition cost us in August?" — which is why a call that
/// failed is a row too: it cost the same tokens as one that worked.
/// </summary>
public sealed class AiRunRow
{
    public long Id { get; set; }

    public DateTimeOffset At { get; set; }

    /// <summary>Whose budget it is charged to.</summary>
    public required string ModuleCode { get; set; }

    /// <summary><c>&lt;module&gt;.&lt;task&gt;</c> — <c>expenses.extract_receipt</c>.</summary>
    public required string TaskCode { get; set; }

    /// <summary>Which <c>Prompts/&lt;module&gt;/&lt;task&gt;.v&lt;N&gt;.md</c> was sent.</summary>
    public int PromptVersion { get; set; }

    /// <summary><c>claude-code</c>; here so that a second runtime, should one come, is told apart in the ledger.</summary>
    public required string Runtime { get; set; }

    /// <summary>The model that answered, as the runtime reported it.</summary>
    public string? Model { get; set; }

    public long InputTokens { get; set; }

    public long OutputTokens { get; set; }

    /// <summary>The runtime's estimate; <c>numeric(10,4)</c> — a tenth of a cent is the finest anybody will ask about.</summary>
    public decimal CostUsd { get; set; }

    public long DurationMs { get; set; }

    /// <summary>One of <c>AiOutcomes</c>.</summary>
    public required string Outcome { get; set; }

    /// <summary>The error code and detail when the outcome is not <c>ok</c>; never the prompt, never the answer.</summary>
    public string? Error { get; set; }

    public Guid CorrelationId { get; set; }

    public string? SubjectType { get; set; }

    public long? SubjectId { get; set; }
}
