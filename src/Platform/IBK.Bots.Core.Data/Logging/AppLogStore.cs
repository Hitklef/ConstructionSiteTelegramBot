using System.Globalization;
using System.Text;
using IBK.Bots.Core.Data.Migrations;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Core.Data.Logging;

/// <summary>
/// The only code that talks to <c>core.app_log</c>. Writes go in with the binary <c>COPY</c> protocol — a batch of two
/// hundred rows costs one round trip and no parsing — and fall back to a single parameterised multi-row INSERT when a
/// server refuses the copy (plan/06 §8). Reads are what an admin needs to resolve an incident code back to what
/// happened. Partition maintenance runs as the owner, because it is DDL.
/// </summary>
public sealed class AppLogStore(IDatabaseConnections connections) : IAppLogWriter
{
    private static readonly string CopyCommand =
        $"COPY {CoreDbContext.SchemaName}.{AppLogSchema.Table} ({string.Join(", ", AppLogRow.Columns)}) FROM STDIN (FORMAT BINARY)";

    /// <summary>Writes a batch; returns how many rows landed.</summary>
    public async Task<int> WriteAsync(IReadOnlyList<AppLogRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return 0;
        }

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        try
        {
            await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(CopyCommand, cancellationToken);
            foreach (AppLogRow row in rows)
            {
                await WriteRowAsync(writer, row.Bounded(), cancellationToken);
            }

            await writer.CompleteAsync(cancellationToken);
            return rows.Count;
        }
        catch (Exception exception) when (exception is NpgsqlException or NotSupportedException && exception is not OperationCanceledException)
        {
            // A server or proxy that cannot do binary COPY must not cost us the events.
            return await InsertAsync(connection, rows, cancellationToken);
        }
    }

    /// <summary>One record by its id — what an incident code resolves to (plan/06 §4).</summary>
    public async Task<AppLogRow?> FindAsync(long id, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = connections.Runtime.CreateCommand(
            $"SELECT {string.Join(", ", AppLogRow.Columns)} FROM {CoreDbContext.SchemaName}.{AppLogSchema.Table} WHERE id = @id");
        command.Parameters.AddWithValue("id", id);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    /// <summary>Everything that happened while handling one update, oldest first — the correlation chain.</summary>
    public async Task<IReadOnlyList<AppLogRow>> FindByCorrelationAsync(Guid correlationId, int limit, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = connections.Runtime.CreateCommand(
            $"SELECT {string.Join(", ", AppLogRow.Columns)} FROM {CoreDbContext.SchemaName}.{AppLogSchema.Table} WHERE correlation_id = @correlation ORDER BY id LIMIT @limit");
        command.Parameters.AddWithValue("correlation", correlationId);
        command.Parameters.AddWithValue("limit", limit);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        List<AppLogRow> rows = [];
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(Read(reader));
        }

        return rows;
    }


    /// <summary>
    /// The filtered search the administrator's 📜 Логи screen and its Mini App page are (plan/18 §4). Every filter is
    /// optional and every one is a parameter — the text one is an <c>ILIKE</c> over the message, which is what
    /// somebody looking for "Соняшник" in a thousand lines actually wants, and which the daily partitions keep cheap
    /// by making the period the first thing the planner narrows on.
    /// </summary>
    public async Task<IReadOnlyList<AppLogRow>> SearchAsync(AppLogQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        List<string> where = ["at >= @from", "at < @to", "level >= @level"];
        if (query.ModuleCode is not null)
        {
            where.Add("module_code = @module");
        }

        if (query.UserId is not null)
        {
            where.Add("user_id = @user");
        }

        if (query.ObjectId is not null)
        {
            where.Add("object_id = @object");
        }

        if (query.Text is not null)
        {
            where.Add("message ILIKE @text");
        }

        await using NpgsqlCommand command = connections.Runtime.CreateCommand(
            $"SELECT {string.Join(", ", AppLogRow.Columns)} FROM {CoreDbContext.SchemaName}.{AppLogSchema.Table} "
            + $"WHERE {string.Join(" AND ", where)} ORDER BY id DESC LIMIT @limit OFFSET @offset");
        command.Parameters.AddWithValue("from", query.From);
        command.Parameters.AddWithValue("to", query.To);
        command.Parameters.AddWithValue("level", query.MinimumLevel);
        command.Parameters.AddWithValue("limit", Math.Clamp(query.Limit, 1, AppLogQuery.MaximumRows));
        command.Parameters.AddWithValue("offset", Math.Max(0, query.Offset));
        if (query.ModuleCode is { } module)
        {
            command.Parameters.AddWithValue("module", module);
        }

        if (query.UserId is { } userId)
        {
            command.Parameters.AddWithValue("user", userId);
        }

        if (query.ObjectId is { } objectId)
        {
            command.Parameters.AddWithValue("object", objectId);
        }

        if (query.Text is { } text)
        {
            // The wildcards are added here rather than taken from the caller: a person typing "%" means a per cent
            // sign, and a search box that lets somebody write their own pattern is a search box that can be made slow.
            command.Parameters.AddWithValue("text", "%" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%");
        }

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        List<AppLogRow> rows = [];
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(Read(reader));
        }

        return rows;
    }

    /// <summary>How many events of at least this level were written since a moment; the digest counts with it.</summary>
    public async Task<int> CountAsync(DateTimeOffset since, int minimumLevel, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = connections.Runtime.CreateCommand(
            $"SELECT count(*) FROM {CoreDbContext.SchemaName}.{AppLogSchema.Table} WHERE at >= @since AND level >= @level");
        command.Parameters.AddWithValue("since", since);
        command.Parameters.AddWithValue("level", minimumLevel);
        return (int)(long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>Incident counts per event code since a moment, most frequent first — the body of the daily digest.</summary>
    public async Task<IReadOnlyList<(string? ModuleCode, string? EventCode, int Count)>> CountByEventAsync(
        DateTimeOffset since,
        int minimumLevel,
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = connections.Runtime.CreateCommand($"""
            SELECT module_code, event_code, count(*)::int
            FROM {CoreDbContext.SchemaName}.{AppLogSchema.Table}
            WHERE at >= @since AND level >= @level
            GROUP BY module_code, event_code
            ORDER BY count(*) DESC, module_code, event_code
            LIMIT 20
            """);
        command.Parameters.AddWithValue("since", since);
        command.Parameters.AddWithValue("level", minimumLevel);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        List<(string?, string?, int)> counts = [];
        while (await reader.ReadAsync(cancellationToken))
        {
            counts.Add((reader.IsDBNull(0) ? null : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt32(2)));
        }

        return counts;
    }

    /// <summary>Creates the daily partitions up to <paramref name="daysAhead"/> days ahead; returns how many were added.</summary>
    public async Task<int> EnsurePartitionsAsync(int daysAhead, CancellationToken cancellationToken)
    {
        await using NpgsqlDataSource owner = connections.CreateOwner();
        await using NpgsqlCommand command = owner.CreateCommand(
            $"SELECT {CoreDbContext.SchemaName}.{AppLogSchema.EnsurePartitionsFunction}(@days)");
        command.Parameters.AddWithValue("days", daysAhead);
        return (int)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>Drops every partition that ends before the given day; returns the names dropped.</summary>
    public async Task<IReadOnlyList<string>> DropPartitionsBeforeAsync(DateOnly before, CancellationToken cancellationToken)
    {
        await using NpgsqlDataSource owner = connections.CreateOwner();
        await using NpgsqlCommand command = owner.CreateCommand(
            $"SELECT {CoreDbContext.SchemaName}.{AppLogSchema.DropPartitionsFunction}(@before)");
        command.Parameters.AddWithValue("before", before);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        List<string> dropped = [];
        while (await reader.ReadAsync(cancellationToken))
        {
            dropped.Add(reader.GetString(0));
        }

        return dropped;
    }

    /// <summary>The daily partitions that exist right now, in name order (the maintenance job reports them).</summary>
    public async Task<IReadOnlyList<string>> PartitionsAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = connections.Runtime.CreateCommand($"""
            SELECT c.relname FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = '{CoreDbContext.SchemaName}' AND c.relname ~ '{AppLogSchema.PartitionNamePattern}'
            ORDER BY c.relname
            """);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        List<string> partitions = [];
        while (await reader.ReadAsync(cancellationToken))
        {
            partitions.Add(reader.GetString(0));
        }

        return partitions;
    }

    private static async Task WriteRowAsync(NpgsqlBinaryImporter writer, AppLogRow row, CancellationToken cancellationToken)
    {
        await writer.StartRowAsync(cancellationToken);
        await writer.WriteAsync(row.Id, NpgsqlDbType.Bigint, cancellationToken);
        await writer.WriteAsync(row.At, NpgsqlDbType.TimestampTz, cancellationToken);
        await writer.WriteAsync((short)row.Level, NpgsqlDbType.Smallint, cancellationToken);
        await WriteNullableAsync(writer, row.ModuleCode, NpgsqlDbType.Varchar, cancellationToken);
        await WriteNullableAsync(writer, row.BotId, NpgsqlDbType.Bigint, cancellationToken);
        await WriteNullableAsync(writer, row.EventCode, NpgsqlDbType.Varchar, cancellationToken);
        await writer.WriteAsync(row.Message, NpgsqlDbType.Text, cancellationToken);
        await WriteNullableAsync(writer, row.Exception, NpgsqlDbType.Text, cancellationToken);
        await WriteNullableAsync(writer, row.CorrelationId, NpgsqlDbType.Uuid, cancellationToken);
        await WriteNullableAsync(writer, row.TelegramUserId, NpgsqlDbType.Bigint, cancellationToken);
        await WriteNullableAsync(writer, row.UserId, NpgsqlDbType.Bigint, cancellationToken);
        await WriteNullableAsync(writer, row.ObjectId, NpgsqlDbType.Bigint, cancellationToken);
        await WriteNullableAsync(writer, row.SubjectType, NpgsqlDbType.Varchar, cancellationToken);
        await WriteNullableAsync(writer, row.SubjectId, NpgsqlDbType.Bigint, cancellationToken);
        await WriteNullableAsync(writer, row.DurationMs, NpgsqlDbType.Integer, cancellationToken);
        await WriteNullableAsync(writer, row.Properties, NpgsqlDbType.Jsonb, cancellationToken);
    }

    private static async Task WriteNullableAsync<T>(NpgsqlBinaryImporter writer, T? value, NpgsqlDbType type, CancellationToken cancellationToken)
    {
        if (value is null)
        {
            await writer.WriteNullAsync(cancellationToken);
        }
        else
        {
            await writer.WriteAsync(value, type, cancellationToken);
        }
    }

    /// <summary>The fallback path: one parameterised statement with a row per event, never SQL built from values.</summary>
    private static async Task<int> InsertAsync(NpgsqlConnection connection, IReadOnlyList<AppLogRow> rows, CancellationToken cancellationToken)
    {
        StringBuilder sql = new($"INSERT INTO {CoreDbContext.SchemaName}.{AppLogSchema.Table} ({string.Join(", ", AppLogRow.Columns)}) VALUES ");
        await using NpgsqlCommand command = connection.CreateCommand();
        for (int i = 0; i < rows.Count; i++)
        {
            AppLogRow row = rows[i].Bounded();
            if (i > 0)
            {
                sql.Append(", ");
            }

            sql.Append(CultureInfo.InvariantCulture, $"(@i{i}, @a{i}, @l{i}, @m{i}, @b{i}, @e{i}, @g{i}, @x{i}, @c{i}, @t{i}, @u{i}, @o{i}, @s{i}, @j{i}, @d{i}, @p{i}::jsonb)");
            command.Parameters.AddWithValue($"i{i}", row.Id);
            command.Parameters.AddWithValue($"a{i}", row.At);
            command.Parameters.AddWithValue($"l{i}", (short)row.Level);
            AddNullable(command, $"m{i}", row.ModuleCode);
            AddNullable(command, $"b{i}", row.BotId);
            AddNullable(command, $"e{i}", row.EventCode);
            command.Parameters.AddWithValue($"g{i}", row.Message);
            AddNullable(command, $"x{i}", row.Exception);
            AddNullable(command, $"c{i}", row.CorrelationId);
            AddNullable(command, $"t{i}", row.TelegramUserId);
            AddNullable(command, $"u{i}", row.UserId);
            AddNullable(command, $"o{i}", row.ObjectId);
            AddNullable(command, $"s{i}", row.SubjectType);
            AddNullable(command, $"j{i}", row.SubjectId);
            AddNullable(command, $"d{i}", row.DurationMs);
            AddNullable(command, $"p{i}", row.Properties);
        }

        command.CommandText = sql.ToString();
        await command.ExecuteNonQueryAsync(cancellationToken);
        return rows.Count;
    }

    private static void AddNullable<T>(NpgsqlCommand command, string name, T? value) =>
        command.Parameters.AddWithValue(name, (object?)value ?? DBNull.Value);

    private static AppLogRow Read(NpgsqlDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetFieldValue<DateTimeOffset>(1),
        reader.GetInt16(2),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetInt64(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.GetString(6),
        reader.IsDBNull(7) ? null : reader.GetString(7),
        reader.IsDBNull(8) ? null : reader.GetGuid(8),
        reader.IsDBNull(9) ? null : reader.GetInt64(9),
        reader.IsDBNull(10) ? null : reader.GetInt64(10),
        reader.IsDBNull(11) ? null : reader.GetInt64(11),
        reader.IsDBNull(12) ? null : reader.GetString(12),
        reader.IsDBNull(13) ? null : reader.GetInt64(13),
        reader.IsDBNull(14) ? null : reader.GetInt32(14),
        reader.IsDBNull(15) ? null : reader.GetString(15));
}
