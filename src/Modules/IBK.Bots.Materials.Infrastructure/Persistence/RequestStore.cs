using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using IBK.Bots.Core.Data;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Materials.Infrastructure.Persistence;

/// <summary>
/// <c>materials.requests</c>, <c>materials.request_items</c> and <c>materials.request_events</c> (DB_SCHEMA §4).
/// Every read of a status goes through <c>v_request_items</c>, so the module cannot compute one differently from
/// the database; every write that changes a line writes its event in the same transaction, so the trail is never
/// one step behind the row.
/// </summary>
internal sealed class RequestStore(IDatabaseConnections connections) : IRequestStore
{
    private const string Requests = "materials.requests";

    private const string Items = "materials.request_items";

    private const string Events = "materials.request_events";

    private const string RequestColumns = "id, public_id, object_id, created_by, created_at, raw_text";

    private const string ItemColumns = """
        id, request_id, line_no, resource_item_id, pos_no, name, unit, qty_ordered, qty_delivered,
        off_sheet, over_plan, approved_at, rejected_at, reject_comment, ordered_at, expected_date, cancelled_at, status,
        closed_at, close_reason, exhausted
        """;

    private static readonly string InsertRequestSql = $"""
        INSERT INTO {Requests} (public_id, object_id, created_by, raw_text, created_at)
        VALUES (@public_id, @object_id, @created_by, @raw_text, @at)
        RETURNING {RequestColumns}
        """;

    private static readonly string InsertItemSql = $"""
        INSERT INTO {Items}
            (request_id, object_id, line_no, resource_item_id, pos_no, name, unit, qty_ordered, off_sheet, over_plan, exhausted)
        VALUES (@request_id, @object_id, @line_no, @resource_item_id, @pos_no, @name, @unit, @qty, @off_sheet, @over_plan, @exhausted)
        RETURNING id
        """;

    private static readonly string InsertEventSql = $"""
        INSERT INTO {Events} (request_item_id, at, actor_user_id, event, details)
        VALUES (@item_id, @at, @actor, @event, @details)
        """;

    private static readonly string FindSql = $"SELECT {RequestColumns} FROM {Requests} WHERE id = @id";

    private static readonly string FindByPublicIdSql = $"SELECT {RequestColumns} FROM {Requests} WHERE public_id = @public_id";

    private static readonly string FindByItemSql = $"""
        SELECT {RequestColumns} FROM {Requests}
        WHERE id = (SELECT request_id FROM {Items} WHERE id = @item_id)
        """;

    private static readonly string OfObjectSql = $"""
        SELECT {RequestColumns} FROM {Requests}
        WHERE object_id = @object_id AND (@user_id::bigint IS NULL OR created_by = @user_id)
        ORDER BY created_at DESC, id DESC
        LIMIT @limit
        """;

    /// <summary>What can be closed by hand: a request with a line approved, ordered or partly delivered, oldest first.</summary>
    private static readonly string ClosableSql = $"""
        SELECT {RequestColumns} FROM {Requests}
        WHERE object_id = @object_id
          AND id IN (SELECT v.request_id FROM materials.v_request_items v
                     WHERE v.object_id = @object_id AND v.status IN ('approved', 'ordered', 'partial'))
        ORDER BY created_at, id
        LIMIT @limit
        """;

    /// <summary>
    /// Closing by hand (plan/15 §10): every approved line of the request that has not arrived in full and is not
    /// already closed. What arrived stays arrived; the rest will not come.
    /// </summary>
    private static readonly string CloseSql = $"""
        UPDATE {Items} i SET closed_at = @at, closed_by = @actor, close_reason = @reason
        WHERE i.request_id = @request_id AND i.closed_at IS NULL AND i.rejected_at IS NULL AND i.cancelled_at IS NULL
          AND i.approved_at IS NOT NULL
          AND coalesce((SELECT sum(d.qty) FROM materials.delivery_items d
                        WHERE d.request_item_id = i.id AND d.status = 'posted'), 0) < i.qty_ordered
        RETURNING i.id
        """;

    private static readonly string OfDaySql = $"""
        SELECT {RequestColumns} FROM {Requests}
        WHERE created_by = @user_id AND (created_at AT TIME ZONE 'Europe/Kyiv')::date = @day
        ORDER BY created_at DESC, id DESC
        """;

    private static readonly string ItemsSql = $"""
        SELECT {ItemColumns} FROM materials.v_request_items
        WHERE request_id = ANY(@ids)
        ORDER BY request_id, line_no
        """;

    /// <summary>Approve or refuse, and only when nobody has decided yet — a second press changes nothing.</summary>
    private static readonly string ApproveSql = $"""
        UPDATE {Items} SET approved_at = @at, approved_by = @actor
        WHERE id = @id AND approved_at IS NULL AND rejected_at IS NULL AND cancelled_at IS NULL
        RETURNING id
        """;

    private static readonly string RejectSql = $"""
        UPDATE {Items} SET rejected_at = @at, rejected_by = @actor, reject_comment = @comment
        WHERE id = @id AND approved_at IS NULL AND rejected_at IS NULL AND cancelled_at IS NULL
        RETURNING id
        """;

    private static readonly string OrderSql = $"""
        UPDATE {Items} SET ordered_at = @at, ordered_by = @actor, expected_date = @expected
        WHERE id = @id AND approved_at IS NOT NULL AND ordered_at IS NULL AND cancelled_at IS NULL
        RETURNING id
        """;

    /// <summary>
    /// A line is the foreman's to take back only while it is new or approved (plan/15 §4) — which is what
    /// <c>RequestStatuses.CanCancel</c> says and «Стан заявок» offers. Something already posted against it makes it
    /// partly or wholly delivered even when nobody marked it ordered, and until 2026-09-28 such a line was taken back
    /// with the rest of its request, the delivered bags and all.
    /// </summary>
    private static readonly string CancelSql = $"""
        UPDATE {Items} i SET cancelled_at = @at, cancelled_by = @actor
        WHERE i.id = @id AND i.rejected_at IS NULL AND i.cancelled_at IS NULL AND i.ordered_at IS NULL
          AND NOT EXISTS (SELECT 1 FROM materials.delivery_items d WHERE d.request_item_id = i.id AND d.status = 'posted')
        RETURNING i.id
        """;

    private static readonly string CancelRequestSql = $"""
        UPDATE {Items} i SET cancelled_at = @at, cancelled_by = @actor
        WHERE i.request_id = @request_id AND i.rejected_at IS NULL AND i.cancelled_at IS NULL AND i.ordered_at IS NULL
          AND NOT EXISTS (SELECT 1 FROM materials.delivery_items d WHERE d.request_item_id = i.id AND d.status = 'posted')
        RETURNING i.id
        """;

    /// <summary>What the object still owes, oldest order first — the FIFO the matcher walks (part 16).</summary>
    private const string OpenItemsSql = """
        SELECT v.id, v.request_id, v.pos_no, v.resource_item_id, v.name, v.unit,
               (v.qty_ordered - v.qty_delivered)::numeric(18,3) AS qty_left, v.ordered_at
        FROM materials.v_request_items v
        WHERE v.object_id = @object_id
          AND v.status IN ('approved', 'ordered', 'partial')
          AND v.qty_ordered > v.qty_delivered
        ORDER BY coalesce(v.ordered_at, v.created_at), v.id
        """;

    private static readonly string TrailSql = $"""
        SELECT e.id, e.request_item_id, e.at, e.actor_user_id, e.event, e.details
        FROM {Events} e
        JOIN {Items} i ON i.id = e.request_item_id
        WHERE i.request_id = @request_id
        ORDER BY e.at, e.id
        """;

    public async Task<Request> CreateAsync(
        NewRequest request,
        string publicId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);

        long requestId;
        await using (NpgsqlCommand insert = new(InsertRequestSql, connection, transaction))
        {
            insert.Parameters.AddWithValue("public_id", publicId);
            insert.Parameters.AddWithValue("object_id", request.ObjectId);
            insert.Parameters.AddWithValue("created_by", request.CreatedBy);
            insert.Parameters.AddWithValue("raw_text", (object?)request.RawText ?? DBNull.Value);
            insert.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
            requestId = (long)(await insert.ExecuteScalarAsync(cancellationToken))!;
        }

        int lineNo = 0;
        foreach (NewRequestItem item in request.Items)
        {
            lineNo++;
            long itemId;
            await using (NpgsqlCommand insert = new(InsertItemSql, connection, transaction))
            {
                insert.Parameters.AddWithValue("request_id", requestId);
                insert.Parameters.AddWithValue("object_id", request.ObjectId);
                insert.Parameters.AddWithValue("line_no", lineNo);
                insert.Parameters.AddWithValue("resource_item_id", (object?)item.ResourceItemId ?? DBNull.Value);
                insert.Parameters.AddWithValue("pos_no", (object?)item.PosNo ?? DBNull.Value);
                insert.Parameters.AddWithValue("name", item.Name);
                insert.Parameters.AddWithValue("unit", item.Unit);
                insert.Parameters.AddWithValue("qty", NpgsqlDbType.Numeric, item.QtyOrdered);
                insert.Parameters.AddWithValue("off_sheet", item.OffSheet);
                insert.Parameters.AddWithValue("over_plan", item.OverPlan);
                insert.Parameters.AddWithValue("exhausted", item.Exhausted);
                itemId = (long)(await insert.ExecuteScalarAsync(cancellationToken))!;
            }

            await WriteEventAsync(connection, transaction, itemId, at, request.CreatedBy, RequestEvents.Created, null, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return (await FindAsync(requestId, cancellationToken))!;
    }

    public Task<Request?> FindAsync(long requestId, CancellationToken cancellationToken = default) =>
        OneAsync(FindSql, command => command.Parameters.AddWithValue("id", requestId), cancellationToken);

    public Task<Request?> FindByPublicIdAsync(string publicId, CancellationToken cancellationToken = default) =>
        OneAsync(FindByPublicIdSql, command => command.Parameters.AddWithValue("public_id", publicId ?? string.Empty), cancellationToken);

    public Task<Request?> FindByItemAsync(long requestItemId, CancellationToken cancellationToken = default) =>
        OneAsync(FindByItemSql, command => command.Parameters.AddWithValue("item_id", requestItemId), cancellationToken);

    public Task<IReadOnlyList<Request>> OfObjectAsync(
        long objectId,
        long? userId,
        int limit,
        CancellationToken cancellationToken = default) =>
        ManyAsync(
            OfObjectSql,
            command =>
            {
                command.Parameters.AddWithValue("object_id", objectId);
                command.Parameters.AddWithValue("user_id", (object?)userId ?? DBNull.Value);
                command.Parameters.AddWithValue("limit", limit);
            },
            cancellationToken);

    private const string PositionUseSql = """
        SELECT ri.pos_no,
               coalesce(sum(i.qty_ordered), 0)::numeric(18,3) AS ordered,
               count(*) FILTER (WHERE r.created_at >= @since)::int AS recent
        FROM materials.request_items i
        JOIN materials.requests r ON r.id = i.request_id
        JOIN materials.resource_items ri ON ri.id = i.resource_item_id
        WHERE i.object_id = @object_id
          AND r.created_by = @user_id
          AND i.rejected_at IS NULL
          AND i.cancelled_at IS NULL
          AND ri.removed_at IS NULL
        GROUP BY ri.pos_no
        """;

    public async Task<IReadOnlyList<PositionUse>> PositionUseAsync(long objectId, long userId, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        List<PositionUse> uses = [];
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(PositionUseSql, connection);
        command.Parameters.AddWithValue("object_id", objectId);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("since", NpgsqlDbType.TimestampTz, since);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            uses.Add(new PositionUse(reader.GetString(0), reader.GetDecimal(1), reader.GetInt32(2)));
        }

        return uses;
    }

    public Task<IReadOnlyList<Request>> ClosableAsync(long objectId, int limit, CancellationToken cancellationToken = default) =>
        ManyAsync(
            ClosableSql,
            command =>
            {
                command.Parameters.AddWithValue("object_id", objectId);
                command.Parameters.AddWithValue("limit", limit);
            },
            cancellationToken);

    public async Task<int> CloseRequestAsync(
        long requestId,
        long actorUserId,
        string reason,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        List<long> closed = [];
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (NpgsqlCommand command = new(CloseSql, connection, transaction))
        {
            command.Parameters.AddWithValue("request_id", requestId);
            command.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
            command.Parameters.AddWithValue("actor", actorUserId);
            command.Parameters.AddWithValue("reason", reason);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                closed.Add(reader.GetInt64(0));
            }
        }

        foreach (long itemId in closed)
        {
            await WriteEventAsync(connection, transaction, itemId, at, actorUserId, RequestEvents.Closed, Details("reason", reason), cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return closed.Count;
    }

    public Task<IReadOnlyList<Request>> OfDayAsync(long userId, DateOnly day, CancellationToken cancellationToken = default) =>
        ManyAsync(
            OfDaySql,
            command =>
            {
                command.Parameters.AddWithValue("user_id", userId);
                command.Parameters.AddWithValue("day", NpgsqlDbType.Date, day);
            },
            cancellationToken);

    public async Task<int> DecideAsync(
        IReadOnlyList<RequestDecision> decisions,
        long actorUserId,
        DateTimeOffset at,
        DbConnection? connection = null,
        DbTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(decisions);

        // Inside Core's approval transaction the decision and its events belong to it; on its own it opens one.
        bool ours = connection is null;
        NpgsqlConnection own = connection as NpgsqlConnection
            ?? await connections.Runtime.OpenConnectionAsync(cancellationToken);
        NpgsqlTransaction? mine = transaction as NpgsqlTransaction
            ?? (ours ? await own.BeginTransactionAsync(cancellationToken) : null);

        int decided = await ApplyDecisionsAsync(decisions, actorUserId, at, own, mine, cancellationToken);
        if (ours)
        {
            await mine!.CommitAsync(cancellationToken);
            await mine.DisposeAsync();
            await own.DisposeAsync();
        }

        return decided;
    }

    private static async Task<int> ApplyDecisionsAsync(
        IReadOnlyList<RequestDecision> decisions,
        long actorUserId,
        DateTimeOffset at,
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        CancellationToken cancellationToken)
    {
        int decided = 0;
        foreach (RequestDecision decision in decisions)
        {
            await using NpgsqlCommand command = new(decision.Approved ? ApproveSql : RejectSql, connection, transaction);
            command.Parameters.AddWithValue("id", decision.RequestItemId);
            command.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
            command.Parameters.AddWithValue("actor", actorUserId);
            if (!decision.Approved)
            {
                command.Parameters.AddWithValue("comment", (object?)decision.Comment ?? DBNull.Value);
            }

            if (await command.ExecuteScalarAsync(cancellationToken) is null)
            {
                continue;
            }

            decided++;
            await WriteEventAsync(
                connection,
                transaction,
                decision.RequestItemId,
                at,
                actorUserId,
                decision.Approved ? RequestEvents.Approved : RequestEvents.Rejected,
                decision.Comment is { Length: > 0 } comment ? Details("comment", comment) : null,
                cancellationToken);

            if (decision.Approved && decision.Ordered)
            {
                await OrderInAsync(connection, transaction, decision.RequestItemId, decision.Expected, actorUserId, at, cancellationToken);
            }
        }

        return decided;
    }

    /// <summary>The «ordered» half of a decision with a date: the same transaction, its own event (plan/15 §10).</summary>
    private static async Task OrderInAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        long requestItemId,
        DateOnly? expected,
        long actorUserId,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        await using (NpgsqlCommand command = new(OrderSql, connection, transaction))
        {
            command.Parameters.AddWithValue("id", requestItemId);
            command.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
            command.Parameters.AddWithValue("actor", actorUserId);
            command.Parameters.AddWithValue("expected", NpgsqlDbType.Date, (object?)expected ?? DBNull.Value);
            if (await command.ExecuteScalarAsync(cancellationToken) is null)
            {
                return;
            }
        }

        await WriteEventAsync(
            connection,
            transaction,
            requestItemId,
            at,
            actorUserId,
            RequestEvents.Ordered,
            expected is { } date ? Details("expected", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) : null,
            cancellationToken);
    }

    public async Task<bool> CancelAsync(
        long requestItemId,
        long actorUserId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (NpgsqlCommand command = new(CancelSql, connection, transaction))
        {
            command.Parameters.AddWithValue("id", requestItemId);
            command.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
            command.Parameters.AddWithValue("actor", actorUserId);
            if (await command.ExecuteScalarAsync(cancellationToken) is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }
        }

        await WriteEventAsync(connection, transaction, requestItemId, at, actorUserId, RequestEvents.Cancelled, null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<int> CancelRequestAsync(
        long requestId,
        long actorUserId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        List<long> cancelled = [];
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (NpgsqlCommand command = new(CancelRequestSql, connection, transaction))
        {
            command.Parameters.AddWithValue("request_id", requestId);
            command.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
            command.Parameters.AddWithValue("actor", actorUserId);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                cancelled.Add(reader.GetInt64(0));
            }
        }

        foreach (long itemId in cancelled)
        {
            await WriteEventAsync(connection, transaction, itemId, at, actorUserId, RequestEvents.Cancelled, null, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return cancelled.Count;
    }

    public async Task<IReadOnlyList<OpenRequestItem>> OpenItemsAsync(long objectId, CancellationToken cancellationToken = default)
    {
        List<OpenRequestItem> open = [];
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(OpenItemsSql, connection);
        command.Parameters.AddWithValue("object_id", objectId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            open.Add(new OpenRequestItem(
                reader.GetInt64(0),
                reader.GetInt64(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetDecimal(6),
                reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7)));
        }

        return open;
    }

    public async Task<IReadOnlyList<RequestTrail>> TrailAsync(long requestId, CancellationToken cancellationToken = default)
    {
        List<RequestTrail> trail = [];
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(TrailSql, connection);
        command.Parameters.AddWithValue("request_id", requestId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            trail.Add(new RequestTrail(
                reader.GetInt64(0),
                reader.GetInt64(1),
                reader.GetFieldValue<DateTimeOffset>(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5)));
        }

        return trail;
    }

    private static string Details(string key, string value) =>
        JsonSerializer.Serialize(new Dictionary<string, string>(StringComparer.Ordinal) { [key] = value });

    private static async Task WriteEventAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        long requestItemId,
        DateTimeOffset at,
        long? actorUserId,
        string code,
        string? details,
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = new(InsertEventSql, connection, transaction);
        command.Parameters.AddWithValue("item_id", requestItemId);
        command.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
        command.Parameters.AddWithValue("actor", (object?)actorUserId ?? DBNull.Value);
        command.Parameters.AddWithValue("event", code);
        command.Parameters.AddWithValue("details", NpgsqlDbType.Jsonb, (object?)details ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<Request?> OneAsync(string sql, Action<NpgsqlCommand> parameters, CancellationToken cancellationToken)
    {
        IReadOnlyList<Request> found = await ManyAsync(sql, parameters, cancellationToken);
        return found.Count > 0 ? found[0] : null;
    }

    private async Task<IReadOnlyList<Request>> ManyAsync(
        string sql,
        Action<NpgsqlCommand> parameters,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        List<(long Id, string PublicId, long ObjectId, long CreatedBy, DateTimeOffset CreatedAt, string? RawText)> headers = [];
        await using (NpgsqlCommand command = new(sql, connection))
        {
            parameters(command);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                headers.Add((
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetInt64(2),
                    reader.GetInt64(3),
                    reader.GetFieldValue<DateTimeOffset>(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5)));
            }
        }

        if (headers.Count == 0)
        {
            return [];
        }

        // One round trip for every line of every request, rather than one per request.
        Dictionary<long, List<RequestItem>> items = [];
        await using (NpgsqlCommand command = new(ItemsSql, connection))
        {
            command.Parameters.AddWithValue("ids", headers.Select(static header => header.Id).ToArray());
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                RequestItem item = new(
                    reader.GetInt64(0),
                    reader.GetInt64(1),
                    reader.GetInt32(2),
                    reader.IsDBNull(3) ? null : reader.GetInt64(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.GetDecimal(7),
                    reader.GetDecimal(8),
                    reader.GetBoolean(9),
                    reader.GetBoolean(10),
                    reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11),
                    reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12),
                    reader.IsDBNull(13) ? null : reader.GetString(13),
                    reader.IsDBNull(14) ? null : reader.GetFieldValue<DateTimeOffset>(14),
                    reader.IsDBNull(15) ? null : reader.GetFieldValue<DateOnly>(15),
                    reader.IsDBNull(16) ? null : reader.GetFieldValue<DateTimeOffset>(16),
                    reader.GetString(17),
                    reader.IsDBNull(18) ? null : reader.GetFieldValue<DateTimeOffset>(18),
                    reader.IsDBNull(19) ? null : reader.GetString(19),
                    reader.GetBoolean(20));

                if (!items.TryGetValue(item.RequestId, out List<RequestItem>? lines))
                {
                    lines = [];
                    items[item.RequestId] = lines;
                }

                lines.Add(item);
            }
        }

        return
        [
            .. headers.Select(header => new Request(
                header.Id,
                header.PublicId,
                header.ObjectId,
                header.CreatedBy,
                header.CreatedAt,
                header.RawText,
                items.TryGetValue(header.Id, out List<RequestItem>? lines) ? lines : [])),
        ];
    }
}
