using IBK.Bots.Core.Data;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Materials.Infrastructure.Persistence;

/// <summary>
/// <c>materials.acts</c> and <c>materials.act_items</c> (DB_SCHEMA §4). An upload is one transaction: the earlier
/// upload of the same number, if any, is marked superseded, the new act is written with its positions, and the
/// count of positions the sheet does not know is taken against the current sheet — so the uploader is told at once
/// which of the act's lines will count against off-sheet material rather than against a position of the estimate.
/// </summary>
internal sealed class ActStore(IDatabaseConnections connections) : IActStore
{
    private const string Acts = "materials.acts";

    private const string Items = "materials.act_items";

    private const string ActColumns =
        "id, object_id, act_no, act_date, uploaded_by, uploaded_at, source_file_id, positions, superseded_at";

    private static readonly string InsertActSql = $"""
        INSERT INTO {Acts} (object_id, act_no, act_date, uploaded_by, uploaded_at, source_file_id, positions)
        VALUES (@object_id, @act_no, @act_date, @uploaded_by, @at, @file_id, @positions)
        RETURNING {ActColumns}
        """;

    private static readonly string SupersedeSql = $"""
        UPDATE {Acts}
        SET superseded_at = @at, superseded_by = @by
        WHERE object_id = @object_id AND lower(act_no) = lower(@act_no) AND superseded_at IS NULL AND id <> @by
        RETURNING id
        """;

    private static readonly string InsertItemSql = $"""
        INSERT INTO {Items} (act_id, object_id, pos_no, name, unit, qty)
        VALUES (@act_id, @object_id, @pos_no, @name, @unit, @qty)
        """;

    private const string OffSheetSql = """
        SELECT count(*)
        FROM unnest(@numbers) AS written(pos_no)
        WHERE NOT EXISTS (
            SELECT 1 FROM materials.resource_items p
            JOIN materials.resource_versions v ON v.id = p.version_id AND v.is_current
            WHERE p.object_id = @object_id AND p.pos_no = written.pos_no)
        """;

    private static readonly string CurrentSql = $"""
        SELECT {ActColumns} FROM {Acts}
        WHERE object_id = @object_id AND superseded_at IS NULL
        ORDER BY act_date DESC, id DESC
        """;

    public async Task<ActImport> ImportAsync(
        long objectId,
        string actNo,
        DateOnly actDate,
        IReadOnlyList<SheetPosition> positions,
        long? uploadedBy,
        long? sourceFileId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actNo);
        ArgumentNullException.ThrowIfNull(positions);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);

        Act act;
        await using (NpgsqlCommand insert = new(InsertActSql, connection, transaction))
        {
            insert.Parameters.AddWithValue("object_id", objectId);
            insert.Parameters.AddWithValue("act_no", actNo.Trim());
            insert.Parameters.AddWithValue("act_date", NpgsqlDbType.Date, actDate);
            insert.Parameters.AddWithValue("uploaded_by", (object?)uploadedBy ?? DBNull.Value);
            insert.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
            insert.Parameters.AddWithValue("file_id", (object?)sourceFileId ?? DBNull.Value);
            insert.Parameters.AddWithValue("positions", positions.Count);
            await using NpgsqlDataReader reader = await insert.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            act = Read(reader);
        }

        bool replaced;
        await using (NpgsqlCommand supersede = new(SupersedeSql, connection, transaction))
        {
            supersede.Parameters.AddWithValue("object_id", objectId);
            supersede.Parameters.AddWithValue("act_no", act.ActNo);
            supersede.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
            supersede.Parameters.AddWithValue("by", act.Id);
            await using NpgsqlDataReader reader = await supersede.ExecuteReaderAsync(cancellationToken);
            replaced = await reader.ReadAsync(cancellationToken);
        }

        foreach (SheetPosition position in positions)
        {
            await using NpgsqlCommand item = new(InsertItemSql, connection, transaction);
            item.Parameters.AddWithValue("act_id", act.Id);
            item.Parameters.AddWithValue("object_id", objectId);
            item.Parameters.AddWithValue("pos_no", position.PosNo);
            item.Parameters.AddWithValue("name", position.Name);
            item.Parameters.AddWithValue("unit", position.Unit);
            item.Parameters.AddWithValue("qty", NpgsqlDbType.Numeric, position.QtyPlan);
            await item.ExecuteNonQueryAsync(cancellationToken);
        }

        int offSheet = 0;
        if (positions.Count > 0)
        {
            await using NpgsqlCommand count = new(OffSheetSql, connection, transaction);
            count.Parameters.AddWithValue("object_id", objectId);
            count.Parameters.AddWithValue("numbers", NpgsqlDbType.Array | NpgsqlDbType.Text, positions.Select(static position => position.PosNo).ToArray());
            offSheet = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture);
        }

        await transaction.CommitAsync(cancellationToken);
        return new ActImport(act, replaced, offSheet);
    }

    public async Task<IReadOnlyList<Act>> CurrentAsync(long objectId, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(CurrentSql, connection);
        command.Parameters.AddWithValue("object_id", objectId);
        List<Act> acts = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            acts.Add(Read(reader));
        }

        return acts;
    }

    private static Act Read(NpgsqlDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetInt64(1),
        reader.GetString(2),
        reader.GetFieldValue<DateOnly>(3),
        reader.IsDBNull(4) ? null : reader.GetInt64(4),
        reader.GetFieldValue<DateTimeOffset>(5),
        reader.IsDBNull(6) ? null : reader.GetInt64(6),
        reader.GetInt32(7),
        reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8));
}
