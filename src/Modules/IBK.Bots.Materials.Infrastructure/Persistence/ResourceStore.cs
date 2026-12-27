using System.Globalization;
using IBK.Bots.Core.Data;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Materials.Infrastructure.Persistence;

/// <summary>
/// <c>materials.resource_versions</c> and <c>materials.resource_items</c> (DB_SCHEMA §4). Importing is one
/// transaction: the old current version stops being current, the new one is written with its positions, and the
/// diff is computed from what was there a moment ago — so the report the uploader reads is the report of what they
/// have just done, not of what somebody else did in between.
/// </summary>
internal sealed class ResourceStore(IDatabaseConnections connections) : IResourceStore
{
    private const string Versions = "materials.resource_versions";

    private const string Items = "materials.resource_items";

    private const string VersionColumns =
        "id, object_id, version_no, is_current, loaded_by, loaded_at, source_file_id, note, positions";

    private const string ItemColumns = "id, version_id, object_id, pos_no, name, unit, qty_plan, price_plan_kop, added_at, exhausted_at, removed_at";

    private static readonly string CurrentVersionSql =
        $"SELECT {VersionColumns} FROM {Versions} WHERE object_id = @object_id AND is_current";

    private static readonly string RetireSql =
        $"UPDATE {Versions} SET is_current = false WHERE object_id = @object_id AND is_current RETURNING id";

    private static readonly string NextVersionSql =
        $"SELECT coalesce(max(version_no), 0) + 1 FROM {Versions} WHERE object_id = @object_id";

    private static readonly string InsertVersionSql = $"""
        INSERT INTO {Versions} (object_id, version_no, is_current, loaded_by, loaded_at, source_file_id, note, positions)
        VALUES (@object_id, @version_no, true, @loaded_by, @at, @file_id, @note, @positions)
        RETURNING {VersionColumns}
        """;

    private static readonly string InsertItemSql = $"""
        INSERT INTO {Items} (version_id, object_id, pos_no, name, unit, qty_plan, price_plan_kop)
        VALUES (@version_id, @object_id, @pos_no, @name, @unit, @qty_plan, @price)
        """;

    private static readonly string PositionsSql = $"""
        SELECT {ItemColumns} FROM {Items}
        WHERE version_id = (SELECT id FROM {Versions} WHERE object_id = @object_id AND is_current)
          AND removed_at IS NULL
        ORDER BY id
        """;

    private static readonly string AllPositionsSql = $"""
        SELECT {ItemColumns} FROM {Items}
        WHERE version_id = (SELECT id FROM {Versions} WHERE object_id = @object_id AND is_current)
        ORDER BY id
        """;

    private static readonly string FindSql = $"""
        SELECT {ItemColumns} FROM {Items}
        WHERE version_id = (SELECT id FROM {Versions} WHERE object_id = @object_id AND is_current)
          AND removed_at IS NULL
          AND pos_no = ANY(@numbers)
        """;

    private static readonly string FindByIdSql = $"""
        SELECT {ItemColumns} FROM {Items}
        WHERE id = @id
          AND object_id = @object_id
          AND version_id = (SELECT id FROM {Versions} WHERE object_id = @object_id AND is_current)
        """;

    /// <summary>Whether a live position of the current version carries the number — other than the row named.</summary>
    private static readonly string NumberTakenSql = $"""
        SELECT EXISTS (
            SELECT 1 FROM {Items}
            WHERE version_id = (SELECT id FROM {Versions} WHERE object_id = @object_id AND is_current)
              AND pos_no = @pos_no
              AND removed_at IS NULL
              AND id <> @except)
        """;

    /// <summary>The removal mark, onto every row of the material: same object, same number, same unit, every version.</summary>
    private static readonly string RemoveSql = $"""
        UPDATE {Items} SET removed_at = @at, removed_by = @by
        WHERE object_id = @object_id
          AND pos_no = @pos_no
          AND lower(btrim(unit)) = lower(btrim(@unit))
          AND removed_at IS NULL
        """;

    /// <summary>The removal undone on exactly the rows one removal marked.</summary>
    private static readonly string UnremoveSql = $"""
        UPDATE {Items} SET removed_at = NULL, removed_by = NULL
        WHERE object_id = @object_id
          AND pos_no = @pos_no
          AND removed_at = @at
        """;

    private static readonly string ExhaustSql = $"""
        UPDATE {Items} SET exhausted_at = @at, exhausted_by = @by
        WHERE id = @id AND exhausted_at IS NULL AND removed_at IS NULL
        """;

    private static readonly string UnexhaustSql = $"""
        UPDATE {Items} SET exhausted_at = NULL, exhausted_by = NULL
        WHERE id = @id
        """;

    private static readonly string AddItemSql = $"""
        INSERT INTO {Items} (version_id, object_id, pos_no, name, unit, qty_plan, price_plan_kop, added_at, added_by)
        VALUES ((SELECT id FROM {Versions} WHERE object_id = @object_id AND is_current), @object_id, @pos_no, @name, @unit, @qty_plan, @price, @at, @by)
        RETURNING {ItemColumns}
        """;

    private const string BalancesSql = """
        SELECT resource_item_id, qty_plan, qty_requested
        FROM materials.v_resource_balance
        WHERE object_id = @object_id
        """;

    public async Task<SheetImport> ImportAsync(
        long objectId,
        IReadOnlyList<SheetPosition> positions,
        long? loadedBy,
        long? sourceFileId,
        string? note,
        int skipped,
        int duplicates,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(positions);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);

        IReadOnlyList<ResourceItem> before = await ReadItemsAsync(
            connection, transaction, PositionsSql, command => Add(command, "object_id", objectId), cancellationToken);

        await using (NpgsqlCommand retire = new(RetireSql, connection, transaction))
        {
            Add(retire, "object_id", objectId);
            await retire.ExecuteNonQueryAsync(cancellationToken);
        }

        int versionNo;
        await using (NpgsqlCommand next = new(NextVersionSql, connection, transaction))
        {
            Add(next, "object_id", objectId);
            versionNo = Convert.ToInt32(await next.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
        }

        ResourceVersion version;
        await using (NpgsqlCommand insert = new(InsertVersionSql, connection, transaction))
        {
            Add(insert, "object_id", objectId);
            Add(insert, "version_no", versionNo);
            insert.Parameters.AddWithValue("loaded_by", (object?)loadedBy ?? DBNull.Value);
            insert.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
            insert.Parameters.AddWithValue("file_id", (object?)sourceFileId ?? DBNull.Value);
            insert.Parameters.AddWithValue("note", (object?)note ?? DBNull.Value);
            Add(insert, "positions", positions.Count);
            await using NpgsqlDataReader reader = await insert.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            version = ReadVersion(reader);
        }

        foreach (SheetPosition position in positions)
        {
            await using NpgsqlCommand item = new(InsertItemSql, connection, transaction);
            Add(item, "version_id", version.Id);
            Add(item, "object_id", objectId);
            item.Parameters.AddWithValue("pos_no", position.PosNo);
            item.Parameters.AddWithValue("name", position.Name);
            item.Parameters.AddWithValue("unit", position.Unit);
            item.Parameters.AddWithValue("qty_plan", NpgsqlDbType.Numeric, position.QtyPlan);
            Add(item, "price", position.PricePlanKop);
            await item.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new SheetImport(version, Compare(before, positions), skipped, duplicates);
    }

    public async Task<ResourceVersion?> CurrentAsync(long objectId, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(CurrentVersionSql, connection);
        Add(command, "object_id", objectId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadVersion(reader) : null;
    }

    public Task<IReadOnlyList<ResourceItem>> PositionsAsync(long objectId, CancellationToken cancellationToken = default) =>
        PositionsAsync(objectId, includeRemoved: false, cancellationToken);

    public async Task<IReadOnlyList<ResourceItem>> PositionsAsync(long objectId, bool includeRemoved, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        return await ReadItemsAsync(
            connection, null, includeRemoved ? AllPositionsSql : PositionsSql, command => Add(command, "object_id", objectId), cancellationToken);
    }

    public async Task<ResourceItem?> FindByIdAsync(long objectId, long itemId, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        return await FindByIdAsync(connection, null, objectId, itemId, cancellationToken);
    }

    public async Task<SheetEdit> RemoveAsync(long objectId, long itemId, long by, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await FindByIdAsync(connection, transaction, objectId, itemId, cancellationToken) is not { } item)
        {
            return SheetEdit.Refused(SheetEditRefusal.Gone);
        }

        if (item.IsRemoved)
        {
            return SheetEdit.Refused(SheetEditRefusal.Unchanged);
        }

        await using (NpgsqlCommand remove = new(RemoveSql, connection, transaction))
        {
            remove.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
            Add(remove, "by", by);
            Add(remove, "object_id", objectId);
            remove.Parameters.AddWithValue("pos_no", item.PosNo);
            remove.Parameters.AddWithValue("unit", item.Unit);
            await remove.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return SheetEdit.Done(item with { RemovedAt = at });
    }

    public async Task<SheetEdit> ExhaustAsync(long objectId, long itemId, long by, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        if (await FindByIdAsync(connection, null, objectId, itemId, cancellationToken) is not { } item || item.IsRemoved)
        {
            return SheetEdit.Refused(SheetEditRefusal.Gone);
        }

        if (item.IsExhausted)
        {
            return SheetEdit.Refused(SheetEditRefusal.Unchanged);
        }

        await using NpgsqlCommand exhaust = new(ExhaustSql, connection);
        exhaust.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
        Add(exhaust, "by", by);
        Add(exhaust, "id", itemId);
        await exhaust.ExecuteNonQueryAsync(cancellationToken);
        return SheetEdit.Done(item with { ExhaustedAt = at });
    }

    public async Task<SheetEdit> RestoreAsync(long objectId, long itemId, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await FindByIdAsync(connection, transaction, objectId, itemId, cancellationToken) is not { } item)
        {
            return SheetEdit.Refused(SheetEditRefusal.Gone);
        }

        if (item.RemovedAt is { } removedAt)
        {
            if (await NumberTakenAsync(connection, transaction, objectId, item.PosNo, itemId, cancellationToken))
            {
                return SheetEdit.Refused(SheetEditRefusal.NumberTaken);
            }

            await using NpgsqlCommand unremove = new(UnremoveSql, connection, transaction);
            Add(unremove, "object_id", objectId);
            unremove.Parameters.AddWithValue("pos_no", item.PosNo);
            unremove.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, removedAt);
            await unremove.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return SheetEdit.Done(item with { RemovedAt = null });
        }

        if (!item.IsExhausted)
        {
            return SheetEdit.Refused(SheetEditRefusal.Unchanged);
        }

        await using (NpgsqlCommand unexhaust = new(UnexhaustSql, connection, transaction))
        {
            Add(unexhaust, "id", itemId);
            await unexhaust.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return SheetEdit.Done(item with { ExhaustedAt = null });
    }

    public async Task<SheetEdit> AddAsync(long objectId, SheetPosition position, long by, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(position);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (NpgsqlCommand current = new(CurrentVersionSql, connection, transaction))
        {
            Add(current, "object_id", objectId);
            if (await current.ExecuteScalarAsync(cancellationToken) is null)
            {
                return SheetEdit.Refused(SheetEditRefusal.NoSheet);
            }
        }

        if (await NumberTakenAsync(connection, transaction, objectId, position.PosNo, 0, cancellationToken))
        {
            return SheetEdit.Refused(SheetEditRefusal.NumberTaken);
        }

        ResourceItem added;
        await using (NpgsqlCommand insert = new(AddItemSql, connection, transaction))
        {
            Add(insert, "object_id", objectId);
            insert.Parameters.AddWithValue("pos_no", position.PosNo);
            insert.Parameters.AddWithValue("name", position.Name);
            insert.Parameters.AddWithValue("unit", position.Unit);
            insert.Parameters.AddWithValue("qty_plan", NpgsqlDbType.Numeric, position.QtyPlan);
            Add(insert, "price", position.PricePlanKop);
            insert.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
            Add(insert, "by", by);
            await using NpgsqlDataReader reader = await insert.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            added = ReadItem(reader);
        }

        await transaction.CommitAsync(cancellationToken);
        return SheetEdit.Done(added);
    }

    public async Task<IReadOnlyDictionary<string, ResourceItem>> FindAsync(
        long objectId,
        IReadOnlyCollection<string> posNumbers,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(posNumbers);

        if (posNumbers.Count == 0)
        {
            return new Dictionary<string, ResourceItem>(StringComparer.Ordinal);
        }

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        IReadOnlyList<ResourceItem> found = await ReadItemsAsync(
            connection,
            null,
            FindSql,
            command =>
            {
                Add(command, "object_id", objectId);
                command.Parameters.AddWithValue("numbers", posNumbers.ToArray());
            },
            cancellationToken);

        return found.ToDictionary(static item => item.PosNo, static item => item, StringComparer.Ordinal);
    }

    public async Task<IReadOnlyDictionary<long, ResourceBalance>> BalancesAsync(
        long objectId,
        CancellationToken cancellationToken = default)
    {
        Dictionary<long, ResourceBalance> balances = [];
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(BalancesSql, connection);
        Add(command, "object_id", objectId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            balances[reader.GetInt64(0)] = new ResourceBalance(reader.GetInt64(0), reader.GetDecimal(1), reader.GetDecimal(2));
        }

        return balances;
    }

    /// <summary>
    /// What the new sheet did to the old one. Positions are compared by their number, because that is what a
    /// request points at and what a foreman types; a changed name, unit or planned quantity is one line of the
    /// report, so whoever uploaded a corrected estimate can see at a glance whether it is the correction they meant.
    /// </summary>
    internal static SheetDiff Compare(IReadOnlyList<ResourceItem> before, IReadOnlyList<SheetPosition> after)
    {
        if (before.Count == 0)
        {
            return SheetDiff.First;
        }

        Dictionary<string, ResourceItem> old = before.ToDictionary(static item => item.PosNo, static item => item, StringComparer.Ordinal);
        List<string> added = [];
        List<string> changed = [];
        foreach (SheetPosition position in after)
        {
            if (!old.Remove(position.PosNo, out ResourceItem? was))
            {
                added.Add($"{position.PosNo}. {position.Name}");
                continue;
            }

            // Every difference of a line, not the first one found: a line renamed and re-counted at once used to
            // report the rename and keep the new quantity to itself (part 21's third review).
            bool renamed = !string.Equals(was.Name, position.Name, StringComparison.Ordinal);
            List<string> differences = [];
            if (renamed)
            {
                differences.Add($"{was.Name} → {position.Name}");
            }

            if (!string.Equals(was.Unit, position.Unit, StringComparison.Ordinal))
            {
                differences.Add($"{was.Unit} → {position.Unit}");
            }

            if (was.QtyPlan != position.QtyPlan)
            {
                differences.Add($"{Amount(was.QtyPlan)} → {Amount(position.QtyPlan)}");
            }

            if (differences.Count > 0)
            {
                changed.Add($"{position.PosNo}. {(renamed ? string.Empty : position.Name + ": ")}{string.Join(", ", differences)}");
            }
        }

        return new SheetDiff(added, changed, [.. old.Values.Select(static item => $"{item.PosNo}. {item.Name}")]);
    }

    private static string Amount(decimal value) =>
        value == decimal.Truncate(value)
            ? ((long)value).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.###", CultureInfo.InvariantCulture);

    private static async Task<ResourceItem?> FindByIdAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        long objectId,
        long itemId,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<ResourceItem> found = await ReadItemsAsync(
            connection,
            transaction,
            FindByIdSql,
            command =>
            {
                Add(command, "id", itemId);
                Add(command, "object_id", objectId);
            },
            cancellationToken);
        return found.Count == 0 ? null : found[0];
    }

    private static async Task<bool> NumberTakenAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        long objectId,
        string posNo,
        long except,
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand taken = new(NumberTakenSql, connection, transaction);
        Add(taken, "object_id", objectId);
        taken.Parameters.AddWithValue("pos_no", posNo);
        Add(taken, "except", except);
        return (bool)(await taken.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task<IReadOnlyList<ResourceItem>> ReadItemsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string sql,
        Action<NpgsqlCommand> parameters,
        CancellationToken cancellationToken)
    {
        List<ResourceItem> items = [];
        await using NpgsqlCommand command = new(sql, connection, transaction);
        parameters(command);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(ReadItem(reader));
        }

        return items;
    }

    private static ResourceItem ReadItem(NpgsqlDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetInt64(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetDecimal(6),
            reader.GetInt64(7))
        {
            AddedAt = reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
            ExhaustedAt = reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
            RemovedAt = reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10),
        };

    private static ResourceVersion ReadVersion(NpgsqlDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetInt32(2),
            reader.GetBoolean(3),
            reader.IsDBNull(4) ? null : reader.GetInt64(4),
            reader.GetFieldValue<DateTimeOffset>(5),
            reader.IsDBNull(6) ? null : reader.GetInt64(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.GetInt32(8));

    private static void Add(NpgsqlCommand command, string name, long value) =>
        command.Parameters.AddWithValue(name, value);

    private static void Add(NpgsqlCommand command, string name, int value) =>
        command.Parameters.AddWithValue(name, value);
}
