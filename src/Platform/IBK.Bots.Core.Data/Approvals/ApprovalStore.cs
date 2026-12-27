using IBK.Bots.Core.Abstractions.Approvals;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Core.Data.Approvals;

/// <summary>Where one card was drawn, so the decision can edit it rather than leave the offer standing.</summary>
/// <param name="UserId">Whose phone.</param>
/// <param name="ChatId">Which chat.</param>
/// <param name="MessageId">Which message.</param>
public sealed record CardRef(long UserId, long ChatId, int MessageId);

/// <summary>
/// <c>core.approvals</c> and <c>core.approval_events</c> (DB_SCHEMA §1.5). Plain Npgsql, for the same reason as the
/// other hot tables — and for one more: the decision has to be one statement whose <c>WHERE</c> carries the race.
/// <para>
/// <see cref="DecideAsync"/> is <c>UPDATE … WHERE status = 'pending'</c>. Two office workers pressing ✅ at the same
/// second are not two decisions: the second <c>UPDATE</c> matches nothing, gets nothing back, and its caller tells
/// the person who it was that decided. No lock is held while a module applies anything, and no read-then-write can
/// interleave, because there is no read.
/// </para>
/// </summary>
public sealed class ApprovalStore(IDatabaseConnections connections)
{
    private const string Approvals = CoreDbContext.SchemaName + ".approvals";

    private const string Events = CoreDbContext.SchemaName + ".approval_events";

    private const string Columns =
        "id, module_code, kind, subject_type, subject_id, object_id, requested_by, assigned_role, assigned_user_id, " +
        "status, decided_by, decided_at, comment, due_at, created_at, correlation_id";

    private static readonly string InsertSql = $"""
        INSERT INTO {Approvals}
            (module_code, kind, subject_type, subject_id, object_id, requested_by, assigned_role, assigned_user_id,
             status, due_at, correlation_id, created_at)
        VALUES (@module_code, @kind, @subject_type, @subject_id, @object_id, @requested_by, @assigned_role,
                @assigned_user_id, '{ApprovalStatuses.Pending}', @due_at, @correlation_id, @now)
        RETURNING {Columns}
        """;

    /// <summary>The race, written down: the first decision matches, every later one returns nothing.</summary>
    private static readonly string DecideSql = $"""
        UPDATE {Approvals}
        SET status = @status, decided_by = @decided_by, decided_at = @now, decision = @decision, comment = @comment
        WHERE id = @id AND status = '{ApprovalStatuses.Pending}'
        RETURNING {Columns}
        """;

    private static readonly string CancelSql = $"""
        UPDATE {Approvals}
        SET status = '{ApprovalStatuses.Cancelled}', decided_at = @now, comment = @comment
        WHERE id = @id AND status = '{ApprovalStatuses.Pending}'
        RETURNING {Columns}
        """;

    private static readonly string FindSql = $"SELECT {Columns} FROM {Approvals} WHERE id = @id";

    private static readonly string PendingForRoleSql = $"""
        SELECT {Columns} FROM {Approvals}
        WHERE assigned_role = @assigned_role AND status = '{ApprovalStatuses.Pending}'
        ORDER BY created_at, id
        """;

    /// <summary>
    /// One role's day in three numbers. The window is a Kyiv day handed in as two instants, because the office
    /// worked a Kyiv day and the column is UTC; what is still open is counted regardless of when it was asked.
    /// </summary>
    private static readonly string TallySql = $"""
        SELECT
            count(*) FILTER (WHERE status = '{ApprovalStatuses.Approved}' AND decided_at >= @from AND decided_at < @to),
            count(*) FILTER (WHERE status = '{ApprovalStatuses.Rejected}' AND decided_at >= @from AND decided_at < @to),
            count(*) FILTER (WHERE status = '{ApprovalStatuses.Pending}')
        FROM {Approvals}
        WHERE assigned_role = @assigned_role
        """;

    private static readonly string OpenForSubjectSql = $"""
        SELECT {Columns} FROM {Approvals}
        WHERE module_code = @module_code AND subject_type = @subject_type AND subject_id = @subject_id
          AND status = '{ApprovalStatuses.Pending}'
        ORDER BY id
        """;

    /// <summary>Late by its own <c>due_at</c> when it has one, and by the platform's patience when it does not.</summary>
    private static readonly string StaleSql = $"""
        SELECT {Columns} FROM {Approvals}
        WHERE status = '{ApprovalStatuses.Pending}' AND coalesce(due_at, created_at + @patience) < @now
        ORDER BY created_at, id
        """;

    private static readonly string CardRefsSql = $"SELECT card_message_refs FROM {Approvals} WHERE id = @id";

    private static readonly string SaveCardRefsSql = $"UPDATE {Approvals} SET card_message_refs = @refs WHERE id = @id";

    private static readonly string InsertEventSql = $"""
        INSERT INTO {Events} (approval_id, at, actor_user_id, action, details)
        VALUES (@approval_id, @at, @actor_user_id, @action, @details)
        """;

    private static readonly string TrailSql =
        $"SELECT id, approval_id, at, actor_user_id, action, details FROM {Events} WHERE approval_id = @approval_id ORDER BY at, id";

    /// <summary>Opens the connection and the transaction a decision lives in; the caller commits or disposes it.</summary>
    public async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> BeginAsync(CancellationToken cancellationToken)
    {
        NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        try
        {
            NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);
            return (connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public async Task<Approval> InsertAsync(ApprovalRequest request, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(InsertSql, connection);
        command.Parameters.AddWithValue("module_code", request.ModuleCode);
        command.Parameters.AddWithValue("kind", request.Kind);
        command.Parameters.AddWithValue("subject_type", request.SubjectType);
        command.Parameters.AddWithValue("subject_id", request.SubjectId);
        command.Parameters.AddWithValue("object_id", NpgsqlDbType.Bigint, (object?)request.ObjectId ?? DBNull.Value);
        command.Parameters.AddWithValue("requested_by", request.RequestedBy);
        command.Parameters.AddWithValue("assigned_role", request.AssignedRole);
        command.Parameters.AddWithValue("assigned_user_id", NpgsqlDbType.Bigint, (object?)request.AssignedUserId ?? DBNull.Value);
        command.Parameters.AddWithValue("due_at", NpgsqlDbType.TimestampTz, request.DueAt is { } due ? Utc(due) : DBNull.Value);
        command.Parameters.AddWithValue("correlation_id", NpgsqlDbType.Uuid, request.CorrelationId);
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, Utc(now));

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return Read(reader);
    }

    /// <summary>
    /// Takes the decision, or returns <see langword="null"/> because somebody already had. Runs inside the caller's
    /// transaction, so the module's own write goes in beside it or neither of them does.
    /// </summary>
    public static async Task<Approval?> DecideAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        long approvalId,
        string status,
        long actorUserId,
        string decisionJson,
        string? comment,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = new(DecideSql, connection, transaction);
        command.Parameters.AddWithValue("id", approvalId);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("decided_by", actorUserId);
        command.Parameters.AddWithValue("decision", NpgsqlDbType.Jsonb, decisionJson);
        command.Parameters.AddWithValue("comment", NpgsqlDbType.Text, (object?)comment ?? DBNull.Value);
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, Utc(now));
        return await SingleAsync(command, cancellationToken);
    }

    /// <summary>The submitter withdrew it; <see langword="null"/> when it had already been decided.</summary>
    public async Task<Approval?> CancelAsync(long approvalId, string? comment, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(CancelSql, connection);
        command.Parameters.AddWithValue("id", approvalId);
        command.Parameters.AddWithValue("comment", NpgsqlDbType.Text, (object?)comment ?? DBNull.Value);
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, Utc(now));
        return await SingleAsync(command, cancellationToken);
    }

    public async Task<Approval?> FindAsync(long approvalId, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(FindSql, connection);
        command.Parameters.AddWithValue("id", approvalId);
        return await SingleAsync(command, cancellationToken);
    }

    public async Task<IReadOnlyList<Approval>> PendingForRoleAsync(string roleCode, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(PendingForRoleSql, connection);
        command.Parameters.AddWithValue("assigned_role", roleCode);
        return await ManyAsync(command, cancellationToken);
    }

    public async Task<ApprovalTally> TallyForRoleAsync(string roleCode, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(TallySql, connection);
        command.Parameters.AddWithValue("assigned_role", roleCode);
        command.Parameters.AddWithValue("from", NpgsqlDbType.TimestampTz, Utc(from));
        command.Parameters.AddWithValue("to", NpgsqlDbType.TimestampTz, Utc(to));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new ApprovalTally((int)reader.GetInt64(0), (int)reader.GetInt64(1), (int)reader.GetInt64(2))
            : new ApprovalTally(0, 0, 0);
    }

    /// <summary>What is already open on one record — how a module avoids asking the same question twice.</summary>
    public async Task<IReadOnlyList<Approval>> OpenForSubjectAsync(string moduleCode, string subjectType, long subjectId, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(OpenForSubjectSql, connection);
        command.Parameters.AddWithValue("module_code", moduleCode);
        command.Parameters.AddWithValue("subject_type", subjectType);
        command.Parameters.AddWithValue("subject_id", subjectId);
        return await ManyAsync(command, cancellationToken);
    }

    public async Task<IReadOnlyList<Approval>> StaleAsync(TimeSpan patience, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(StaleSql, connection);
        command.Parameters.AddWithValue("patience", NpgsqlDbType.Interval, patience);
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, Utc(now));
        return await ManyAsync(command, cancellationToken);
    }

    public async Task<string?> CardRefsAsync(long approvalId, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(CardRefsSql, connection);
        command.Parameters.AddWithValue("id", approvalId);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    public async Task SaveCardRefsAsync(long approvalId, string refsJson, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(SaveCardRefsSql, connection);
        command.Parameters.AddWithValue("id", approvalId);
        command.Parameters.AddWithValue("refs", NpgsqlDbType.Jsonb, refsJson);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Writes one line of the trail, inside the caller's transaction when there is one.</summary>
    public async Task RecordEventAsync(
        long approvalId,
        long? actorUserId,
        string action,
        string? details,
        DateTimeOffset at,
        CancellationToken cancellationToken,
        NpgsqlConnection? connection = null,
        NpgsqlTransaction? transaction = null)
    {
        NpgsqlConnection own = connection ?? await connections.Runtime.OpenConnectionAsync(cancellationToken);
        try
        {
            await using NpgsqlCommand command = new(InsertEventSql, own, transaction);
            command.Parameters.AddWithValue("approval_id", approvalId);
            command.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, Utc(at));
            command.Parameters.AddWithValue("actor_user_id", NpgsqlDbType.Bigint, (object?)actorUserId ?? DBNull.Value);
            command.Parameters.AddWithValue("action", action);
            command.Parameters.AddWithValue("details", NpgsqlDbType.Jsonb, (object?)details ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            if (connection is null)
            {
                await own.DisposeAsync();
            }
        }
    }

    public async Task<IReadOnlyList<ApprovalEvent>> TrailAsync(long approvalId, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(TrailSql, connection);
        command.Parameters.AddWithValue("approval_id", approvalId);

        List<ApprovalEvent> trail = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            trail.Add(new ApprovalEvent(
                reader.GetInt64(0),
                reader.GetInt64(1),
                reader.GetFieldValue<DateTimeOffset>(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5)));
        }

        return trail;
    }

    private static async Task<Approval?> SingleAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    private static async Task<IReadOnlyList<Approval>> ManyAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        List<Approval> approvals = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            approvals.Add(Read(reader));
        }

        return approvals;
    }

    private static Approval Read(NpgsqlDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetInt64(4),
            reader.IsDBNull(5) ? null : reader.GetInt64(5),
            reader.GetInt64(6),
            reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetInt64(8),
            reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetInt64(10),
            reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11),
            reader.IsDBNull(12) ? null : reader.GetString(12),
            reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13),
            reader.GetFieldValue<DateTimeOffset>(14),
            reader.GetGuid(15));

    /// <summary>Everything stored is UTC (ARCHITECTURE §4); Npgsql refuses any other offset outright.</summary>
    private static DateTimeOffset Utc(DateTimeOffset instant) => instant.ToUniversalTime();
}
