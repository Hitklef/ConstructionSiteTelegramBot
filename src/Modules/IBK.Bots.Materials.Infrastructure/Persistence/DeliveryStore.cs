using IBK.Bots.Core.Data;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Materials.Infrastructure.Persistence;

/// <summary>
/// <c>materials.deliveries</c>, <c>delivery_items</c> and <c>delivery_files</c> (DB_SCHEMA §4). Two methods carry
/// the weight: <see cref="ApplyMatchesAsync"/>, which writes what the matcher decided about a whole document at
/// once, and <see cref="PostAsync"/>, which turns every matched line into a delivered quantity in one transaction —
/// so the numbers <c>v_request_items</c> reads can never be half of a decision.
/// </summary>
internal sealed class DeliveryStore(IDatabaseConnections connections) : IDeliveryStore
{
    private const string Deliveries = "materials.deliveries";

    private const string Items = "materials.delivery_items";

    private const string Files = "materials.delivery_files";

    private const string Documents = "materials.delivery_documents";

    private const string HeaderColumns = """
        id, public_id, object_id, request_id, source, doc_no, doc_date, supplier, total_doc_kop,
        reported_by, status, reject_reason, is_unrequested, card_message_id, created_at, posted_at, reversed_at
        """;

    private const string LineColumns = """
        id, delivery_id, line_no, name_in_doc, unit, qty, price_kop, sum_kop, request_item_id, resource_item_id,
        match_kind, match_confidence, is_substitution, surplus_qty, shortage_qty, status, note, document_id, price_source
        """;

    private static readonly string InsertSql = $"""
        INSERT INTO {Deliveries}
            (public_id, object_id, request_id, source, reported_by, status, is_unrequested, telegram_file_unique_id, vat_included, created_at)
        VALUES (@public_id, @object_id, @request_id, @source, @reported_by, '{DeliveryStatuses.Recognizing}', @unrequested, @file_uid, true, @at)
        RETURNING id
        """;

    private static readonly string FindSql = $"SELECT {HeaderColumns} FROM {Deliveries} WHERE id = @id";

    private static readonly string FindByFileSql =
        $"SELECT {HeaderColumns} FROM {Deliveries} WHERE telegram_file_unique_id = @file_uid";

    private static readonly string OfDaySql = $"""
        SELECT {HeaderColumns} FROM {Deliveries}
        WHERE reported_by = @user_id AND (created_at AT TIME ZONE 'Europe/Kyiv')::date = @day
        ORDER BY created_at DESC, id DESC
        """;

    private static readonly string OfObjectSql = $"""
        SELECT {HeaderColumns} FROM {Deliveries}
        WHERE object_id = @object_id AND (@status::text IS NULL OR status = @status)
        ORDER BY created_at DESC, id DESC
        LIMIT @limit
        """;

    private static readonly string LinesSql = $"SELECT {LineColumns} FROM {Items} WHERE delivery_id = ANY(@ids) ORDER BY delivery_id, line_no";

    private static readonly string DocumentsSql = $"""
        SELECT id, delivery_id, no, doc_no, doc_date, supplier, total_doc_kop, first_page, last_page
        FROM {Documents} WHERE delivery_id = ANY(@ids) ORDER BY delivery_id, no
        """;

    private static readonly string InsertDocumentSql = $"""
        INSERT INTO {Documents} (delivery_id, no, doc_no, doc_date, supplier, total_doc_kop, vat_included, first_page, last_page)
        VALUES (@delivery_id, (SELECT coalesce(max(no), 0) + 1 FROM {Documents} WHERE delivery_id = @delivery_id),
                @doc_no, @doc_date, @supplier, @total, true, @first_page, @last_page)
        RETURNING id
        """;

    private static readonly string HeaderSql = $"""
        UPDATE {Deliveries}
        SET doc_no = @doc_no, doc_date = @doc_date, supplier = @supplier, total_doc_kop = @total, ai_run_id = @ai_run
        WHERE id = @id
        """;

    private static readonly string ClearLinesSql = $"UPDATE {Items} SET status = '{DeliveryLineStatuses.Rejected}' WHERE delivery_id = @id AND status <> '{DeliveryLineStatuses.Posted}'";

    private static readonly string InsertLineSql = $"""
        INSERT INTO {Items}
            (delivery_id, line_no, name_in_doc, unit, qty, price_kop, sum_kop, match_kind, match_confidence, is_substitution, status, document_id, price_source)
        VALUES (@delivery_id, @line_no, @name, @unit, @qty, @price, @sum, '{MatchKinds.Unmatched}', 0, false, '{DeliveryLineStatuses.Question}', @document_id, @price_source)
        """;

    private static readonly string MatchSql = $"""
        UPDATE {Items}
        SET request_item_id = @request_item_id, resource_item_id = @resource_item_id, match_kind = @kind,
            match_confidence = @confidence, is_substitution = @substitution, surplus_qty = @surplus,
            shortage_qty = @shortage, status = @status, note = @note
        WHERE id = @id AND status <> '{DeliveryLineStatuses.Posted}'
        """;

    private static readonly string AmendSql = $"""
        UPDATE {Items}
        SET request_item_id = coalesce(@request_item_id, request_item_id),
            resource_item_id = coalesce(@resource_item_id, resource_item_id),
            qty = coalesce(@qty, qty),
            status = coalesce(@status, status),
            is_substitution = coalesce(@substitution, is_substitution),
            match_kind = CASE WHEN @request_item_id::bigint IS NULL THEN match_kind ELSE '{MatchKinds.Manual}' END,
            match_confidence = CASE WHEN @request_item_id::bigint IS NULL THEN match_confidence ELSE 1 END,
            note = coalesce(@note, note)
        WHERE id = @id AND status <> '{DeliveryLineStatuses.Posted}'
        RETURNING id
        """;

    /// <summary>
    /// The estimator's correction (plan/17 §10). A line given a request line is pending and matched by hand whatever it
    /// was before; a value not given stays as it was. Only a line still open to argument is touched.
    /// </summary>
    private static readonly string ReviseSql = $"""
        UPDATE {Items}
        SET request_item_id = coalesce(@request_item_id, request_item_id),
            resource_item_id = CASE WHEN @request_item_id::bigint IS NULL THEN resource_item_id ELSE @resource_item_id END,
            qty = coalesce(@qty, qty),
            price_kop = coalesce(@price, price_kop),
            sum_kop = coalesce(@sum, sum_kop),
            price_source = CASE WHEN @price::bigint IS NULL OR @price = price_kop THEN price_source ELSE '{PriceSources.Office}' END,
            is_substitution = coalesce(@substitution, is_substitution),
            surplus_qty = CASE WHEN @request_item_id::bigint IS NULL THEN surplus_qty ELSE @surplus END,
            shortage_qty = CASE WHEN @request_item_id::bigint IS NULL THEN shortage_qty ELSE @shortage END,
            status = CASE WHEN coalesce(@request_item_id, request_item_id) IS NULL THEN status ELSE '{DeliveryLineStatuses.Pending}' END,
            match_kind = CASE WHEN @request_item_id::bigint IS NULL OR @request_item_id = request_item_id THEN match_kind ELSE '{MatchKinds.Manual}' END,
            match_confidence = CASE WHEN @request_item_id::bigint IS NULL OR @request_item_id = request_item_id THEN match_confidence ELSE 1 END,
            note = coalesce(@note, note)
        WHERE id = @id AND status IN ('{DeliveryLineStatuses.Pending}', '{DeliveryLineStatuses.Question}')
        RETURNING id
        """;

    /// <summary>A line typed in by the estimator: after the others, on no paper, matched by hand.</summary>
    private static readonly string AddLineSql = $"""
        INSERT INTO {Items}
            (delivery_id, line_no, name_in_doc, unit, qty, price_kop, sum_kop, request_item_id, resource_item_id,
             match_kind, match_confidence, is_substitution, surplus_qty, shortage_qty, status, note, price_source)
        VALUES (@delivery_id, (SELECT coalesce(max(line_no), 0) + 1 FROM {Items} WHERE delivery_id = @delivery_id),
                @name, @unit, @qty, @price, @sum, @request_item_id, @resource_item_id,
                '{MatchKinds.Manual}', 1, coalesce(@substitution, false), @surplus, @shortage,
                CASE WHEN @request_item_id::bigint IS NULL THEN '{DeliveryLineStatuses.Question}' ELSE '{DeliveryLineStatuses.Pending}' END, @note,
                CASE WHEN @price::bigint IS NULL THEN NULL ELSE '{PriceSources.Office}' END)
        RETURNING id
        """;

    private static readonly string StatusSql = $"""
        UPDATE {Deliveries}
        SET status = @status,
            reject_reason = coalesce(@reason, reject_reason),
            rejected_by = CASE WHEN @status = '{DeliveryStatuses.Rejected}' THEN @actor ELSE rejected_by END,
            approval_id = coalesce(@approval_id, approval_id)
        WHERE id = @id AND status = @expected
        RETURNING id
        """;

    private static readonly string CardSql = $"UPDATE {Deliveries} SET card_message_id = @message_id WHERE id = @id RETURNING id";

    /// <summary>Only a line that is counted against a request may be posted; the CHECK says so too.</summary>
    private static readonly string PostLinesSql = $"""
        UPDATE {Items} SET status = '{DeliveryLineStatuses.Posted}'
        WHERE delivery_id = @id AND status = '{DeliveryLineStatuses.Pending}' AND request_item_id IS NOT NULL
        RETURNING id
        """;

    private static readonly string PostSql = $"""
        UPDATE {Deliveries} SET status = '{DeliveryStatuses.Posted}', posted_at = @at, posted_by = @actor
        WHERE id = @id AND status = '{DeliveryStatuses.AwaitingOffice}'
        RETURNING id
        """;

    /// <summary>Taking a posting back (plan/16 §11): only a posted document, only its posted lines.</summary>
    private static readonly string ReverseLinesSql = $"""
        UPDATE {Items} SET status = '{DeliveryLineStatuses.Reversed}'
        WHERE delivery_id = @id AND status = '{DeliveryLineStatuses.Posted}'
          AND EXISTS (SELECT 1 FROM {Deliveries} d WHERE d.id = @id AND d.status = '{DeliveryStatuses.Posted}')
        RETURNING id
        """;

    private static readonly string ReverseSql = $"""
        UPDATE {Deliveries} SET status = '{DeliveryStatuses.Reversed}', reversed_at = @at, reversed_by = @actor, reverse_reason = @reason
        WHERE id = @id AND status = '{DeliveryStatuses.Posted}'
        RETURNING id
        """;

    private static readonly string AttachSql =
        $"INSERT INTO {Files} (delivery_id, file_id, page_no) VALUES (@id, @file_id, @page_no) ON CONFLICT DO NOTHING";

    private static readonly string FilesSql = $"SELECT file_id FROM {Files} WHERE delivery_id = @id ORDER BY page_no";

    public async Task<Delivery> CreateAsync(
        NewDelivery delivery,
        string publicId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(InsertSql, connection);
        command.Parameters.AddWithValue("public_id", publicId);
        command.Parameters.AddWithValue("object_id", delivery.ObjectId);
        command.Parameters.AddWithValue("request_id", (object?)delivery.RequestId ?? DBNull.Value);
        command.Parameters.AddWithValue("source", delivery.Source);
        command.Parameters.AddWithValue("reported_by", delivery.ReportedBy);
        command.Parameters.AddWithValue("unrequested", delivery.IsUnrequested);
        command.Parameters.AddWithValue("file_uid", (object?)delivery.TelegramFileUniqueId ?? DBNull.Value);
        command.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
        long id = (long)(await command.ExecuteScalarAsync(cancellationToken))!;
        return (await FindAsync(id, cancellationToken))!;
    }

    public Task<Delivery?> FindAsync(long deliveryId, CancellationToken cancellationToken = default) =>
        OneAsync(FindSql, command => command.Parameters.AddWithValue("id", deliveryId), cancellationToken);

    public Task<Delivery?> FindByFileAsync(string telegramFileUniqueId, CancellationToken cancellationToken = default) =>
        OneAsync(
            FindByFileSql,
            command => command.Parameters.AddWithValue("file_uid", telegramFileUniqueId ?? string.Empty),
            cancellationToken);

    public Task<IReadOnlyList<Delivery>> OfDayAsync(long userId, DateOnly day, CancellationToken cancellationToken = default) =>
        ManyAsync(
            OfDaySql,
            command =>
            {
                command.Parameters.AddWithValue("user_id", userId);
                command.Parameters.AddWithValue("day", NpgsqlDbType.Date, day);
            },
            cancellationToken);

    public Task<IReadOnlyList<Delivery>> OfObjectAsync(
        long objectId,
        string? status,
        int limit,
        CancellationToken cancellationToken = default) =>
        ManyAsync(
            OfObjectSql,
            command =>
            {
                command.Parameters.AddWithValue("object_id", objectId);
                command.Parameters.AddWithValue("status", (object?)status ?? DBNull.Value);
                command.Parameters.AddWithValue("limit", limit);
            },
            cancellationToken);

    public Task<Delivery> ReadAsync(
        long deliveryId,
        DeliveryHeader header,
        IReadOnlyList<NewDeliveryLine> lines,
        CancellationToken cancellationToken = default) =>
        ReadAsync(deliveryId, header, lines, [], cancellationToken);

    public async Task<Delivery> ReadAsync(
        long deliveryId,
        DeliveryHeader header,
        IReadOnlyList<NewDeliveryLine> lines,
        IReadOnlyList<DeliveryDocumentRead> documents,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(documents);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (NpgsqlCommand command = new(HeaderSql, connection, transaction))
        {
            command.Parameters.AddWithValue("id", deliveryId);
            command.Parameters.AddWithValue("doc_no", (object?)header.DocNo ?? DBNull.Value);
            command.Parameters.AddWithValue("doc_date", NpgsqlDbType.Date, (object?)header.DocDate ?? DBNull.Value);
            command.Parameters.AddWithValue("supplier", (object?)header.Supplier ?? DBNull.Value);
            command.Parameters.AddWithValue("total", (object?)header.TotalDocKop ?? DBNull.Value);
            command.Parameters.AddWithValue("ai_run", (object?)header.AiRunId ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        // A re-read replaces what was read before; nothing is deleted, the old lines are struck off.
        await using (NpgsqlCommand command = new(ClearLinesSql, connection, transaction))
        {
            command.Parameters.AddWithValue("id", deliveryId);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        // Every paper of the submission is a row of its own, and its lines point at it (plan/16 §10).
        List<long> documentIds = [];
        foreach (DeliveryDocumentRead document in documents)
        {
            await using NpgsqlCommand command = new(InsertDocumentSql, connection, transaction);
            command.Parameters.AddWithValue("delivery_id", deliveryId);
            command.Parameters.AddWithValue("doc_no", (object?)document.Header.DocNo ?? DBNull.Value);
            command.Parameters.AddWithValue("doc_date", NpgsqlDbType.Date, (object?)document.Header.DocDate ?? DBNull.Value);
            command.Parameters.AddWithValue("supplier", (object?)document.Header.Supplier ?? DBNull.Value);
            command.Parameters.AddWithValue("total", (object?)document.Header.TotalDocKop ?? DBNull.Value);
            command.Parameters.AddWithValue("first_page", document.FirstPage);
            command.Parameters.AddWithValue("last_page", document.LastPage);
            documentIds.Add((long)(await command.ExecuteScalarAsync(cancellationToken))!);
        }

        int lineNo = 0;
        foreach (NewDeliveryLine line in lines)
        {
            lineNo++;
            await using NpgsqlCommand command = new(InsertLineSql, connection, transaction);
            command.Parameters.AddWithValue(
                "document_id",
                NpgsqlDbType.Bigint,
                line.Document >= 0 && line.Document < documentIds.Count ? documentIds[line.Document] : DBNull.Value);
            command.Parameters.AddWithValue("delivery_id", deliveryId);
            command.Parameters.AddWithValue("line_no", lineNo);
            command.Parameters.AddWithValue("name", line.NameInDoc);
            command.Parameters.AddWithValue("unit", (object?)line.Unit ?? DBNull.Value);
            command.Parameters.AddWithValue("qty", NpgsqlDbType.Numeric, line.Qty);
            command.Parameters.AddWithValue("price", (object?)line.PriceKop ?? DBNull.Value);
            command.Parameters.AddWithValue("sum", (object?)line.SumKop ?? DBNull.Value);
            command.Parameters.AddWithValue("price_source", NpgsqlDbType.Text, (object?)line.PriceSource ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return (await FindAsync(deliveryId, cancellationToken))!;
    }

    public async Task ApplyMatchesAsync(IReadOnlyList<LineMatch> matches, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(matches);

        if (matches.Count == 0)
        {
            return;
        }

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);
        foreach (LineMatch match in matches)
        {
            await using NpgsqlCommand command = new(MatchSql, connection, transaction);
            command.Parameters.AddWithValue("id", match.DeliveryItemId);
            command.Parameters.AddWithValue("request_item_id", (object?)match.RequestItemId ?? DBNull.Value);
            command.Parameters.AddWithValue("resource_item_id", (object?)match.Candidate?.ResourceItemId ?? DBNull.Value);
            command.Parameters.AddWithValue("kind", match.Kind);
            command.Parameters.AddWithValue("confidence", NpgsqlDbType.Numeric, Math.Round((decimal)match.Confidence, 3));
            command.Parameters.AddWithValue("substitution", match.Kind == MatchKinds.Substitution);
            command.Parameters.AddWithValue("surplus", NpgsqlDbType.Numeric, match.Surplus);
            command.Parameters.AddWithValue("shortage", NpgsqlDbType.Numeric, match.Shortage);
            command.Parameters.AddWithValue("status", match.Status);
            command.Parameters.AddWithValue("note", (object?)match.Note ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<bool> AmendLineAsync(
        long deliveryItemId,
        long? requestItemId,
        long? resourceItemId,
        decimal? qty,
        string? status,
        bool? isSubstitution,
        string? note,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(AmendSql, connection);
        command.Parameters.AddWithValue("id", deliveryItemId);
        command.Parameters.AddWithValue("request_item_id", (object?)requestItemId ?? DBNull.Value);
        command.Parameters.AddWithValue("resource_item_id", (object?)resourceItemId ?? DBNull.Value);
        command.Parameters.AddWithValue("qty", NpgsqlDbType.Numeric, (object?)qty ?? DBNull.Value);
        command.Parameters.AddWithValue("status", (object?)status ?? DBNull.Value);
        command.Parameters.AddWithValue("substitution", (object?)isSubstitution ?? DBNull.Value);
        command.Parameters.AddWithValue("note", (object?)note ?? DBNull.Value);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async Task<bool> ReviseLineAsync(long deliveryItemId, LineRevision revision, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(revision);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(ReviseSql, connection);
        command.Parameters.AddWithValue("id", deliveryItemId);
        Revision(command, revision);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async Task<long> AddLineAsync(long deliveryId, NewDeliveryLine line, LineRevision revision, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(revision);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(AddLineSql, connection);
        command.Parameters.AddWithValue("delivery_id", deliveryId);
        command.Parameters.AddWithValue("name", line.NameInDoc);
        command.Parameters.AddWithValue("unit", NpgsqlDbType.Varchar, (object?)line.Unit ?? DBNull.Value);
        Revision(command, revision with
        {
            Qty = revision.Qty ?? line.Qty,
            PriceKop = revision.PriceKop ?? line.PriceKop,
            SumKop = revision.SumKop ?? line.SumKop,
        });
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>The parameters both statements share, typed so that a null is still a bigint or a numeric.</summary>
    private static void Revision(NpgsqlCommand command, LineRevision revision)
    {
        command.Parameters.AddWithValue("request_item_id", NpgsqlDbType.Bigint, (object?)revision.RequestItemId ?? DBNull.Value);
        command.Parameters.AddWithValue("resource_item_id", NpgsqlDbType.Bigint, (object?)revision.ResourceItemId ?? DBNull.Value);
        command.Parameters.AddWithValue("qty", NpgsqlDbType.Numeric, (object?)revision.Qty ?? DBNull.Value);
        command.Parameters.AddWithValue("price", NpgsqlDbType.Bigint, (object?)revision.PriceKop ?? DBNull.Value);
        command.Parameters.AddWithValue("sum", NpgsqlDbType.Bigint, (object?)revision.SumKop ?? DBNull.Value);
        command.Parameters.AddWithValue("substitution", NpgsqlDbType.Boolean, (object?)revision.IsSubstitution ?? DBNull.Value);
        command.Parameters.AddWithValue("surplus", NpgsqlDbType.Numeric, (object?)revision.SurplusQty ?? DBNull.Value);
        command.Parameters.AddWithValue("shortage", NpgsqlDbType.Numeric, (object?)revision.ShortageQty ?? DBNull.Value);
        command.Parameters.AddWithValue("note", NpgsqlDbType.Text, (object?)revision.Note ?? DBNull.Value);
    }

    public async Task<bool> SetStatusAsync(
        long deliveryId,
        string expected,
        string status,
        long? actorUserId = null,
        string? reason = null,
        long? approvalId = null,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(StatusSql, connection);
        command.Parameters.AddWithValue("id", deliveryId);
        command.Parameters.AddWithValue("expected", expected);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("actor", (object?)actorUserId ?? DBNull.Value);
        command.Parameters.AddWithValue("reason", (object?)reason ?? DBNull.Value);
        command.Parameters.AddWithValue("approval_id", (object?)approvalId ?? DBNull.Value);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async Task<bool> SetCardMessageAsync(long deliveryId, int messageId, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(CardSql, connection);
        command.Parameters.AddWithValue("id", deliveryId);
        command.Parameters.AddWithValue("message_id", messageId);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async Task<int> PostAsync(long deliveryId, long actorUserId, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);

        int posted = 0;
        await using (NpgsqlCommand command = new(PostLinesSql, connection, transaction))
        {
            command.Parameters.AddWithValue("id", deliveryId);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                posted++;
            }
        }

        await using (NpgsqlCommand command = new(PostSql, connection, transaction))
        {
            command.Parameters.AddWithValue("id", deliveryId);
            command.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
            command.Parameters.AddWithValue("actor", actorUserId);
            if (await command.ExecuteScalarAsync(cancellationToken) is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return 0;
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return posted;
    }

    public async Task<int> ReverseAsync(long deliveryId, long actorUserId, string reason, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);

        int reversed = 0;
        await using (NpgsqlCommand command = new(ReverseLinesSql, connection, transaction))
        {
            command.Parameters.AddWithValue("id", deliveryId);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                reversed++;
            }
        }

        await using (NpgsqlCommand command = new(ReverseSql, connection, transaction))
        {
            command.Parameters.AddWithValue("id", deliveryId);
            command.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
            command.Parameters.AddWithValue("actor", actorUserId);
            command.Parameters.AddWithValue("reason", reason);
            if (await command.ExecuteScalarAsync(cancellationToken) is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return 0;
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return reversed;
    }

    public async Task AttachFileAsync(long deliveryId, long fileId, int pageNo, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(AttachSql, connection);
        command.Parameters.AddWithValue("id", deliveryId);
        command.Parameters.AddWithValue("file_id", fileId);
        command.Parameters.AddWithValue("page_no", pageNo);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<long>> FilesAsync(long deliveryId, CancellationToken cancellationToken = default)
    {
        List<long> files = [];
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(FilesSql, connection);
        command.Parameters.AddWithValue("id", deliveryId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            files.Add(reader.GetInt64(0));
        }

        return files;
    }

    private async Task<Delivery?> OneAsync(string sql, Action<NpgsqlCommand> parameters, CancellationToken cancellationToken)
    {
        IReadOnlyList<Delivery> found = await ManyAsync(sql, parameters, cancellationToken);
        return found.Count > 0 ? found[0] : null;
    }

    private async Task<IReadOnlyList<Delivery>> ManyAsync(
        string sql,
        Action<NpgsqlCommand> parameters,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        List<Delivery> headers = [];
        await using (NpgsqlCommand command = new(sql, connection))
        {
            parameters(command);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                headers.Add(new Delivery(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetInt64(2),
                    reader.IsDBNull(3) ? null : reader.GetInt64(3),
                    reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetFieldValue<DateOnly>(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.IsDBNull(8) ? null : reader.GetInt64(8),
                    reader.GetInt64(9),
                    reader.GetString(10),
                    reader.IsDBNull(11) ? null : reader.GetString(11),
                    reader.GetBoolean(12),
                    reader.IsDBNull(13) ? null : reader.GetInt32(13),
                    reader.GetFieldValue<DateTimeOffset>(14),
                    reader.IsDBNull(15) ? null : reader.GetFieldValue<DateTimeOffset>(15),
                    [],
                    reader.IsDBNull(16) ? null : reader.GetFieldValue<DateTimeOffset>(16)));
            }
        }

        if (headers.Count == 0)
        {
            return [];
        }

        Dictionary<long, List<DeliveryLine>> lines = [];
        await using (NpgsqlCommand command = new(LinesSql, connection))
        {
            command.Parameters.AddWithValue("ids", headers.Select(static header => header.Id).ToArray());
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                DeliveryLine line = new(
                    reader.GetInt64(0),
                    reader.GetInt64(1),
                    reader.GetInt32(2),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetDecimal(5),
                    reader.IsDBNull(6) ? null : reader.GetInt64(6),
                    reader.IsDBNull(7) ? null : reader.GetInt64(7),
                    reader.IsDBNull(8) ? null : reader.GetInt64(8),
                    reader.IsDBNull(9) ? null : reader.GetInt64(9),
                    reader.GetString(10),
                    reader.GetDecimal(11),
                    reader.GetBoolean(12),
                    reader.IsDBNull(13) ? null : reader.GetDecimal(13),
                    reader.IsDBNull(14) ? null : reader.GetDecimal(14),
                    reader.GetString(15),
                    reader.IsDBNull(16) ? null : reader.GetString(16),
                    reader.IsDBNull(17) ? null : reader.GetInt64(17),
                    reader.IsDBNull(18) ? null : reader.GetString(18));

                if (!lines.TryGetValue(line.DeliveryId, out List<DeliveryLine>? list))
                {
                    list = [];
                    lines[line.DeliveryId] = list;
                }

                list.Add(line);
            }
        }

        Dictionary<long, List<DeliveryDocument>> documents = [];
        await using (NpgsqlCommand command = new(DocumentsSql, connection))
        {
            command.Parameters.AddWithValue("ids", headers.Select(static header => header.Id).ToArray());
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                long deliveryId = reader.GetInt64(1);
                if (!documents.TryGetValue(deliveryId, out List<DeliveryDocument>? list))
                {
                    list = [];
                    documents[deliveryId] = list;
                }

                list.Add(new DeliveryDocument(
                    reader.GetInt64(0),
                    reader.GetInt32(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetFieldValue<DateOnly>(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetInt64(6),
                    reader.GetInt32(7),
                    reader.GetInt32(8)));
            }
        }

        return
        [
            .. headers.Select(header => header with
            {
                Lines = lines.TryGetValue(header.Id, out List<DeliveryLine>? found) ? found : [],
                Documents = documents.TryGetValue(header.Id, out List<DeliveryDocument>? papers) ? papers : [],
            }),
        ];
    }
}
