using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Data.Entities;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Core.Data.Jobs;

/// <summary>One job as the worker sees it.</summary>
/// <param name="Id">Row id.</param>
/// <param name="Kind">Which handler.</param>
/// <param name="Payload">What it is given.</param>
/// <param name="Cron">Its schedule, when it repeats.</param>
/// <param name="Attempts">How many times it has been started, this one included.</param>
/// <param name="MaxAttempts">How many it is allowed.</param>
/// <param name="CorrelationId">The trail it belongs to.</param>
/// <param name="ModuleCode">Whose work it is.</param>
public sealed record ClaimedJob(
    long Id,
    string Kind,
    string? Payload,
    string? Cron,
    int Attempts,
    int MaxAttempts,
    Guid CorrelationId,
    string? ModuleCode);

/// <summary>
/// <c>core.scheduled_jobs</c> and <c>core.job_runs</c> as the scheduler uses them (plan/10 §4). Plain Npgsql, like
/// the other two hot tables of this platform, and for the same reason: this is asked "what is due?" once a second by
/// every container, and the answer has to be one statement.
/// <para>
/// The claim is <c>FOR UPDATE SKIP LOCKED</c> inside one <c>UPDATE</c>: the database decides who gets a job, so two
/// containers cannot run one twice and neither of them waits for the other. A worker that dies holding a row leaves
/// it <c>running</c> with a stale lock, and <see cref="ReleaseStaleAsync"/> hands it back — the only recovery the
/// design needs, because every handler has to be safe to repeat anyway.
/// </para>
/// </summary>
public sealed class JobStore(IDatabaseConnections connections)
{
    private const string Jobs = CoreDbContext.SchemaName + ".scheduled_jobs";

    private const string Runs = CoreDbContext.SchemaName + ".job_runs";

    private const string EnqueueValues =
        "(module_code, kind, payload, due_at, cron, status, attempts, max_attempts, dedupe_key, correlation_id, created_at) " +
        "VALUES (@module_code, @kind, @payload, @due_at, @cron, '" + JobStatuses.Scheduled + "', 0, @max_attempts, @dedupe_key, @correlation_id, @now)";

    private static readonly string EnqueueSql = $"INSERT INTO {Jobs} {EnqueueValues} RETURNING id";

    /// <summary>
    /// With a dedup key the insert is idempotent: the no-op update is what makes <c>RETURNING</c> give back the id of
    /// the row that was already there, which <c>DO NOTHING</c> would not.
    /// </summary>
    private static readonly string EnqueueDedupedSql =
        $"INSERT INTO {Jobs} {EnqueueValues} ON CONFLICT (dedupe_key) DO UPDATE SET dedupe_key = excluded.dedupe_key RETURNING id";

    private static readonly string ClaimSql = $"""
        UPDATE {Jobs} AS j
        SET status = '{JobStatuses.Running}', attempts = j.attempts + 1, locked_by = @worker, locked_at = @now
        FROM (
            SELECT id FROM {Jobs}
            WHERE status = '{JobStatuses.Scheduled}' AND due_at <= @now
            ORDER BY due_at, id
            FOR UPDATE SKIP LOCKED
            LIMIT @limit
        ) AS due
        WHERE j.id = due.id
        RETURNING j.id, j.kind, j.payload, j.cron, j.attempts, j.max_attempts, j.correlation_id, j.module_code
        """;

    // A finished job gives its dedupe key up: the key makes an *open* request idempotent, and a request that was
    // done, or given up on, may legitimately be made again — a report rendered once more after a failure, the
    // monitoring-group invitation asked for again once the person has bound (plan/18 §4). Until part 21's review the
    // key was kept, so a second ask for the same person was silently folded into the finished row for as long as
    // the purge kept it. A recurring row never reaches these statuses: its row is the schedule.
    private static readonly string FinishSql = $"""
        UPDATE {Jobs}
        SET status = @status, due_at = @due_at, last_error = @last_error, locked_by = NULL, locked_at = NULL,
            finished_at = CASE WHEN @status = '{JobStatuses.Scheduled}' THEN NULL ELSE @now END,
            attempts = CASE WHEN @reset_attempts THEN 0 ELSE attempts END,
            dedupe_key = CASE WHEN @status IN ('{JobStatuses.Done}', '{JobStatuses.Error}', '{JobStatuses.Cancelled}') THEN NULL ELSE dedupe_key END
        WHERE id = @id
        """;

    private static readonly string RecordRunSql = $"""
        INSERT INTO {Runs} (job_id, attempt, started_at, finished_at, outcome, error, duration_ms)
        VALUES (@job_id, @attempt, @started_at, @finished_at, @outcome, @error, @duration_ms)
        """;

    private static readonly string ReleaseStaleSql = $"""
        UPDATE {Jobs}
        SET status = '{JobStatuses.Scheduled}', locked_by = NULL, locked_at = NULL, due_at = @now
        WHERE status = '{JobStatuses.Running}' AND locked_at < @before
        """;

    private static readonly string NextDueSql =
        $"SELECT min(due_at) FROM {Jobs} WHERE status = '{JobStatuses.Scheduled}'";

    private static readonly string UpsertRecurringSql = $"""
        INSERT INTO {Jobs} (module_code, kind, payload, due_at, cron, status, attempts, max_attempts, dedupe_key, correlation_id, created_at)
        VALUES (@module_code, @kind, @payload, @due_at, @cron, '{JobStatuses.Scheduled}', 0, @max_attempts, @dedupe_key, '00000000-0000-0000-0000-000000000000', @now)
        ON CONFLICT (dedupe_key) DO UPDATE SET cron = excluded.cron, module_code = excluded.module_code, payload = excluded.payload
        RETURNING id
        """;

    private static readonly string PurgeSql = $"""
        DELETE FROM {Jobs}
        WHERE status = ANY(@statuses) AND cron IS NULL AND finished_at < @before
        """;

    private static readonly string PurgeRunsSql = $"DELETE FROM {Runs} WHERE started_at < @before";

    private static readonly string CountSql = $"SELECT count(*) FROM {Jobs} WHERE status = @status";

    /// <summary>Puts a job in the queue, or finds the one that already carries the same dedup key.</summary>
    public async Task<long> EnqueueAsync(NewJob job, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(job.DedupeKey is null ? EnqueueSql : EnqueueDedupedSql, connection);
        command.Parameters.AddWithValue("module_code", NpgsqlDbType.Text, (object?)job.ModuleCode ?? DBNull.Value);
        command.Parameters.AddWithValue("kind", job.Kind);
        command.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, (object?)job.Payload ?? DBNull.Value);
        command.Parameters.AddWithValue("due_at", NpgsqlDbType.TimestampTz, Utc(job.DueAt ?? now));
        command.Parameters.AddWithValue("cron", NpgsqlDbType.Text, DBNull.Value);
        command.Parameters.AddWithValue("max_attempts", JobRetries.MaximumAttempts);
        command.Parameters.AddWithValue("dedupe_key", NpgsqlDbType.Text, (object?)job.DedupeKey ?? DBNull.Value);
        command.Parameters.AddWithValue("correlation_id", NpgsqlDbType.Uuid, job.CorrelationId);
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, Utc(now));
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>
    /// Creates or refreshes the one row of a recurring job. Its dedup key is its kind, so a deployment that changes a
    /// cron changes the row rather than adding a second one — and two containers starting at once cannot make two.
    /// </summary>
    public async Task<long> UpsertRecurringAsync(
        string kind,
        string? moduleCode,
        string cron,
        string? payload,
        DateTimeOffset dueAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(UpsertRecurringSql, connection);
        command.Parameters.AddWithValue("module_code", NpgsqlDbType.Text, (object?)moduleCode ?? DBNull.Value);
        command.Parameters.AddWithValue("kind", kind);
        command.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, (object?)payload ?? DBNull.Value);
        command.Parameters.AddWithValue("due_at", NpgsqlDbType.TimestampTz, Utc(dueAt));
        command.Parameters.AddWithValue("cron", cron);
        command.Parameters.AddWithValue("max_attempts", JobRetries.MaximumAttempts);
        command.Parameters.AddWithValue("dedupe_key", RecurringKey(kind));
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, Utc(now));
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>The dedup key a recurring job's row carries; its kind, because there is one of it.</summary>
    public static string RecurringKey(string kind) => "recurring:" + kind;

    /// <summary>Takes up to <paramref name="limit"/> due jobs for this worker. Never waits for another worker.</summary>
    public async Task<IReadOnlyList<ClaimedJob>> ClaimAsync(string worker, int limit, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(ClaimSql, connection);
        command.Parameters.AddWithValue("worker", worker);
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, Utc(now));
        command.Parameters.AddWithValue("limit", limit);

        List<ClaimedJob> claimed = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            claimed.Add(new ClaimedJob(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetInt32(4),
                reader.GetInt32(5),
                reader.GetGuid(6),
                reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return claimed;
    }

    /// <summary>
    /// Writes down how a job ended. <paramref name="status"/> <c>scheduled</c> means "try again at
    /// <paramref name="dueAt"/>" — the same statement serves a retry, a recurring job's next run and a final state,
    /// because to this table they are all "when is it next due, and is it finished".
    /// </summary>
    public async Task FinishAsync(
        long id,
        string status,
        DateTimeOffset dueAt,
        string? error,
        bool resetAttempts,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(FinishSql, connection);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("due_at", NpgsqlDbType.TimestampTz, Utc(dueAt));
        command.Parameters.AddWithValue("last_error", NpgsqlDbType.Text, (object?)Shorten(error) ?? DBNull.Value);
        command.Parameters.AddWithValue("reset_attempts", resetAttempts);
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, Utc(now));
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>One line of history per attempt.</summary>
    public async Task RecordRunAsync(
        long jobId,
        int attempt,
        DateTimeOffset startedAt,
        DateTimeOffset finishedAt,
        string outcome,
        string? error,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(RecordRunSql, connection);
        command.Parameters.AddWithValue("job_id", jobId);
        command.Parameters.AddWithValue("attempt", attempt);
        command.Parameters.AddWithValue("started_at", NpgsqlDbType.TimestampTz, Utc(startedAt));
        command.Parameters.AddWithValue("finished_at", NpgsqlDbType.TimestampTz, Utc(finishedAt));
        command.Parameters.AddWithValue("outcome", outcome);
        command.Parameters.AddWithValue("error", NpgsqlDbType.Text, (object?)Shorten(error) ?? DBNull.Value);
        command.Parameters.AddWithValue("duration_ms", (int)Math.Min(int.MaxValue, (finishedAt - startedAt).TotalMilliseconds));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Hands back the jobs of a worker that died holding them. Returns how many.</summary>
    public async Task<int> ReleaseStaleAsync(DateTimeOffset before, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(ReleaseStaleSql, connection);
        command.Parameters.AddWithValue("before", NpgsqlDbType.TimestampTz, Utc(before));
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, Utc(now));
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>When the next job falls due, so the worker sleeps until then instead of asking every second.</summary>
    public async Task<DateTimeOffset?> NextDueAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(NextDueSql, connection);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) && !reader.IsDBNull(0)
            ? reader.GetFieldValue<DateTimeOffset>(0)
            : null;
    }

    /// <summary>Drops finished one-shot jobs past their retention; a recurring row is never purged, it is the schedule.</summary>
    public async Task<int> PurgeBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(PurgeSql, connection);
        command.Parameters.AddWithValue("statuses", JobStatuses.Purgeable.ToArray());
        command.Parameters.AddWithValue("before", NpgsqlDbType.TimestampTz, Utc(before));
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Drops the run history past its retention; the jobs themselves keep their last error.</summary>
    public async Task<int> PurgeRunsBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(PurgeRunsSql, connection);
        command.Parameters.AddWithValue("before", NpgsqlDbType.TimestampTz, Utc(before));
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>How many jobs are in one state; <c>/metrics</c> and the digest.</summary>
    public async Task<int> CountAsync(string status, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(CountSql, connection);
        command.Parameters.AddWithValue("status", status);
        return (int)(long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>The column holds 500 characters; a stack trace belongs in the log, not in the queue.</summary>
    private static string? Shorten(string? error) =>
        error is null ? null : error.Length <= 500 ? error : error[..500];

    /// <summary>
    /// Everything this table holds is UTC (ARCHITECTURE §4), and Npgsql refuses any other offset outright. The values
    /// that arrive here do not all come from the clock: a cron's next occurrence is worked out in Kyiv and carries
    /// Kyiv's offset, which is the same instant and the wrong thing to hand a driver. One conversion, at the edge.
    /// </summary>
    private static DateTimeOffset Utc(DateTimeOffset instant) => instant.ToUniversalTime();
}
