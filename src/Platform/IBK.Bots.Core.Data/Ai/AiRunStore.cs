using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Core.Data.Ai;

/// <summary>One row of <c>core.ai_runs</c> as it is written.</summary>
/// <param name="ModuleCode">Whose budget.</param>
/// <param name="TaskCode"><c>&lt;module&gt;.&lt;task&gt;</c>.</param>
/// <param name="PromptVersion">The template version that was sent.</param>
/// <param name="Runtime"><c>claude-code</c>.</param>
/// <param name="Model">The model that answered, if known.</param>
/// <param name="InputTokens">Input tokens including cache traffic.</param>
/// <param name="OutputTokens">Output tokens.</param>
/// <param name="CostUsd">The runtime's estimate.</param>
/// <param name="DurationMs">Wall time.</param>
/// <param name="Outcome">One of <c>AiOutcomes</c>.</param>
/// <param name="Error">Code and detail when not <c>ok</c>.</param>
/// <param name="CorrelationId">The trail.</param>
/// <param name="SubjectType">The module's word for the thing.</param>
/// <param name="SubjectId">Its id.</param>
public sealed record AiRunRecord(
    string ModuleCode,
    string TaskCode,
    int PromptVersion,
    string Runtime,
    string? Model,
    long InputTokens,
    long OutputTokens,
    decimal CostUsd,
    long DurationMs,
    string Outcome,
    string? Error,
    Guid CorrelationId,
    string? SubjectType,
    long? SubjectId);

/// <summary>
/// <c>core.ai_runs</c> as the executor and the budget use it (plan/11 §4). Plain Npgsql for the same reason as the
/// other ledgers: the spend question is asked before every call and has to be one statement, and the insert must
/// not depend on a <c>DbContext</c> being alive at the end of a job that already outlived several.
/// </summary>
public sealed class AiRunStore(IDatabaseConnections connections)
{
    private const string Table = CoreDbContext.SchemaName + ".ai_runs";

    private static readonly string InsertSql = $"""
        INSERT INTO {Table}
            (at, module_code, task_code, prompt_version, runtime, model, input_tokens, output_tokens, cost_usd,
             duration_ms, outcome, error, correlation_id, subject_type, subject_id)
        VALUES
            (@at, @module_code, @task_code, @prompt_version, @runtime, @model, @input_tokens, @output_tokens, @cost_usd,
             @duration_ms, @outcome, @error, @correlation_id, @subject_type, @subject_id)
        RETURNING id
        """;

    private static readonly string SpendSql = $"""
        SELECT COALESCE(SUM(cost_usd), 0)
        FROM {Table}
        WHERE at >= @since AND (@module_code IS NULL OR module_code = @module_code)
        """;

    public async Task<long> RecordAsync(AiRunRecord run, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(InsertSql, connection);
        command.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, now.ToUniversalTime());
        command.Parameters.AddWithValue("module_code", run.ModuleCode);
        command.Parameters.AddWithValue("task_code", run.TaskCode);
        command.Parameters.AddWithValue("prompt_version", run.PromptVersion);
        command.Parameters.AddWithValue("runtime", run.Runtime);
        command.Parameters.AddWithValue("model", NpgsqlDbType.Text, (object?)run.Model ?? DBNull.Value);
        command.Parameters.AddWithValue("input_tokens", run.InputTokens);
        command.Parameters.AddWithValue("output_tokens", run.OutputTokens);
        command.Parameters.AddWithValue("cost_usd", NpgsqlDbType.Numeric, run.CostUsd);
        command.Parameters.AddWithValue("duration_ms", run.DurationMs);
        command.Parameters.AddWithValue("outcome", run.Outcome);
        command.Parameters.AddWithValue("error", NpgsqlDbType.Text, (object?)Truncate(run.Error) ?? DBNull.Value);
        command.Parameters.AddWithValue("correlation_id", NpgsqlDbType.Uuid, run.CorrelationId);
        command.Parameters.AddWithValue("subject_type", NpgsqlDbType.Text, (object?)run.SubjectType ?? DBNull.Value);
        command.Parameters.AddWithValue("subject_id", NpgsqlDbType.Bigint, (object?)run.SubjectId ?? DBNull.Value);
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>USD spent since <paramref name="since"/> — by one module, or by everybody when <paramref name="moduleCode"/> is <see langword="null"/>.</summary>
    public async Task<decimal> SpendSinceAsync(DateTimeOffset since, string? moduleCode, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(SpendSql, connection);
        command.Parameters.AddWithValue("since", NpgsqlDbType.TimestampTz, since.ToUniversalTime());
        command.Parameters.AddWithValue("module_code", NpgsqlDbType.Text, (object?)moduleCode ?? DBNull.Value);
        return (decimal)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>The column is 2000 characters; a CLI that dumps its stack trace does not get to break the insert.</summary>
    private static string? Truncate(string? error) =>
        error is { Length: > 2000 } ? error[..2000] : error;
}
