using IBK.Bots.Core.Data;
using IBK.Bots.Expenses.Application.Abstractions;
using IBK.Bots.Expenses.Application.Prepared;
using IBK.Bots.Expenses.Infrastructure.Persistence.Entities;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Expenses.Infrastructure.Persistence;

/// <summary>
/// <c>expenses.records</c> and the duplicate guard's <c>expenses.receipt_index</c> (DB_SCHEMA §2). The write is the
/// one transaction of this module: the records, the submission's status and the index rows go in together or not at
/// all, so a crash in the middle leaves a card the person can press ✅ on again, never half a receipt.
/// </summary>
internal sealed class RecordStore(IDatabaseConnections connections) : IRecordStore, IReceiptIndex
{
    private const string Records = "expenses.records";

    private const string Index = "expenses.receipt_index";

    private const string Submissions = "expenses.submissions";

    private const string Columns =
        "id, submission_id, object_id, user_id, expense_date, description, amount_kop, currency, vendor, confidence, source_kind, " +
        "status, written_at, cancelled_at, cancelled_by";

    private static readonly string ClaimSql = $"""
        UPDATE {Submissions} SET status = '{SubmissionStatuses.Written}', finished_at = @now
        WHERE id = @id AND status IN ('{SubmissionStatuses.Received}', '{SubmissionStatuses.Processing}', '{SubmissionStatuses.NeedsConfirmation}')
        """;

    private static readonly string InsertRecordSql = $"""
        INSERT INTO {Records}
            (submission_id, object_id, user_id, expense_date, description, amount_kop, currency, vendor, confidence, source_kind, status, written_at)
        VALUES (@submission_id, @object_id, @user_id, @expense_date, @description, @amount_kop, @currency, @vendor, @confidence, @source_kind,
                '{RecordStatuses.Written}', @now)
        RETURNING {Columns}
        """;

    private static readonly string InsertIndexSql = $"""
        INSERT INTO {Index} (object_id, vendor_normalized, amount_kop, expense_date, tg_file_unique_id, record_id, created_at)
        VALUES (@object_id, @vendor, @amount_kop, @expense_date, @tg_file_unique_id, @record_id, @now)
        """;

    private static readonly string FindSql = $"SELECT {Columns} FROM {Records} WHERE id = @id";

    private static readonly string WrittenBetweenSql = $"""
        SELECT {Columns} FROM {Records}
        WHERE user_id = @user_id AND written_at >= @from AND written_at < @to
        ORDER BY written_at DESC, id DESC
        """;

    private static readonly string OfSubmissionSql = $"SELECT {Columns} FROM {Records} WHERE submission_id = @submission_id ORDER BY id";

    private static readonly string CancelSql = $"""
        UPDATE {Records}
        SET status = '{RecordStatuses.Cancelled}', cancelled_at = @now, cancelled_by = @by, cancel_reason = @reason
        WHERE id = @id AND status = '{RecordStatuses.Written}'
        """;

    private static readonly string ByPhotoSql = $"""
        SELECT i.record_id FROM {Index} i JOIN {Records} r ON r.id = i.record_id
        WHERE i.tg_file_unique_id = @unique_id AND r.status = '{RecordStatuses.Written}'
        ORDER BY i.id DESC LIMIT 1
        """;

    private static readonly string SimilarSql = $"""
        SELECT 1 FROM {Index} i JOIN {Records} r ON r.id = i.record_id
        WHERE i.object_id = @object_id AND i.amount_kop = @amount_kop AND i.expense_date = @day
          AND i.vendor_normalized IS NOT DISTINCT FROM @vendor AND r.status = '{RecordStatuses.Written}'
        LIMIT 1
        """;

    private static readonly string PurgeSql = $"DELETE FROM {Index} WHERE created_at < @cutoff";

    public async Task<IReadOnlyList<ExpenseRecord>> WriteAsync(Submission submission, PreparedSubmission prepared, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(submission);
        ArgumentNullException.ThrowIfNull(prepared);

        DateTime utcNow = now.UtcDateTime;
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);

        // Whoever moves the row to `written` first is the one who writes; a second ✅ finds nothing to claim.
        await using (NpgsqlCommand claim = new(ClaimSql, connection, transaction))
        {
            claim.Parameters.AddWithValue("id", submission.Id);
            claim.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, utcNow);
            if (await claim.ExecuteNonQueryAsync(cancellationToken) != 1)
            {
                await transaction.RollbackAsync(cancellationToken);
                return [];
            }
        }

        List<ExpenseRecord> written = [];
        foreach (PreparedItem item in prepared.Items)
        {
            await using NpgsqlCommand insert = new(InsertRecordSql, connection, transaction);
            insert.Parameters.AddWithValue("submission_id", submission.Id);
            insert.Parameters.AddWithValue("object_id", submission.ObjectId);
            insert.Parameters.AddWithValue("user_id", submission.UserId);
            insert.Parameters.AddWithValue("expense_date", NpgsqlDbType.Date, prepared.ExpenseDate);
            insert.Parameters.AddWithValue("description", item.Name.Length > 500 ? item.Name[..500] : item.Name);
            insert.Parameters.AddWithValue("amount_kop", item.AmountKop);
            insert.Parameters.AddWithValue("currency", item.Currency);
            insert.Parameters.AddWithValue("vendor", NpgsqlDbType.Varchar, prepared.Vendor is { Length: > 0 } vendor ? (vendor.Length > 200 ? vendor[..200] : vendor) : DBNull.Value);
            insert.Parameters.AddWithValue("confidence", NpgsqlDbType.Numeric, (decimal)Math.Round(prepared.Confidence, 3));
            insert.Parameters.AddWithValue("source_kind", submission.Kind);
            insert.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, utcNow);
            await using NpgsqlDataReader reader = await insert.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            written.Add(Read(reader));
        }

        // The guard remembers the receipt, not its lines: one row with the total, the vendor, the day and the photo, so
        // "the same amount from the same vendor on the same day" means the same receipt and not any item priced alike.
        if (written.Count > 0)
        {
            await using NpgsqlCommand index = new(InsertIndexSql, connection, transaction);
            index.Parameters.AddWithValue("object_id", submission.ObjectId);
            index.Parameters.AddWithValue("vendor", NpgsqlDbType.Varchar, NormalizeVendor(prepared.Vendor) is { } normalized ? normalized : DBNull.Value);
            index.Parameters.AddWithValue("amount_kop", written.Sum(static record => record.AmountKop));
            index.Parameters.AddWithValue("expense_date", NpgsqlDbType.Date, prepared.ExpenseDate);
            index.Parameters.AddWithValue("tg_file_unique_id", NpgsqlDbType.Varchar, (object?)submission.TgFileUniqueId ?? DBNull.Value);
            index.Parameters.AddWithValue("record_id", written[0].Id);
            index.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, utcNow);
            await index.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return written;
    }

    public async Task<ExpenseRecord?> FindAsync(long id, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(FindSql, connection);
        command.Parameters.AddWithValue("id", id);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async Task<IReadOnlyList<ExpenseRecord>> WrittenBetweenAsync(long userId, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(WrittenBetweenSql, connection);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("from", NpgsqlDbType.TimestampTz, since.UtcDateTime);
        command.Parameters.AddWithValue("to", NpgsqlDbType.TimestampTz, until.UtcDateTime);
        return await ListAsync(command, cancellationToken);
    }

    public async Task<IReadOnlyList<ExpenseRecord>> OfSubmissionAsync(long submissionId, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(OfSubmissionSql, connection);
        command.Parameters.AddWithValue("submission_id", submissionId);
        return await ListAsync(command, cancellationToken);
    }

    public async Task<bool> CancelAsync(long id, long byUserId, string? reason, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(CancelSql, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("by", byUserId);
        command.Parameters.AddWithValue("reason", NpgsqlDbType.Varchar, (object?)reason ?? DBNull.Value);
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, now.UtcDateTime);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<long?> FindByPhotoAsync(string tgFileUniqueId, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(ByPhotoSql, connection);
        command.Parameters.AddWithValue("unique_id", tgFileUniqueId);
        object? found = await command.ExecuteScalarAsync(cancellationToken);
        return found is long id ? id : null;
    }

    public async Task<bool> HasSimilarAsync(long objectId, long amountKop, string? vendorNormalized, DateOnly day, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(SimilarSql, connection);
        command.Parameters.AddWithValue("object_id", objectId);
        command.Parameters.AddWithValue("amount_kop", amountKop);
        command.Parameters.AddWithValue("day", NpgsqlDbType.Date, day);
        command.Parameters.AddWithValue("vendor", NpgsqlDbType.Varchar, (object?)NormalizeVendor(vendorNormalized) ?? DBNull.Value);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async Task<int> PurgeBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(PurgeSql, connection);
        command.Parameters.AddWithValue("cutoff", NpgsqlDbType.TimestampTz, cutoff.UtcDateTime);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Lower case, one space between words, no punctuation — so "Епіцентр К" and "ЕПІЦЕНТР-К" are the same vendor.</summary>
    public static string? NormalizeVendor(string? vendor)
    {
        if (string.IsNullOrWhiteSpace(vendor))
        {
            return null;
        }

        string letters = new([.. vendor.ToLowerInvariant().Select(static character => char.IsLetterOrDigit(character) ? character : ' ')]);
        string normalized = string.Join(' ', letters.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return normalized.Length == 0 ? null : normalized.Length > 200 ? normalized[..200] : normalized;
    }

    private static async Task<IReadOnlyList<ExpenseRecord>> ListAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        List<ExpenseRecord> rows = [];
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(Read(reader));
        }

        return rows;
    }

    private static ExpenseRecord Read(NpgsqlDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetInt64(2),
            reader.GetInt64(3),
            reader.GetFieldValue<DateOnly>(4),
            reader.GetString(5),
            reader.GetInt64(6),
            reader.GetString(7).Trim(),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.GetDecimal(9),
            reader.GetString(10),
            reader.GetString(11),
            reader.GetFieldValue<DateTimeOffset>(12),
            reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13),
            reader.IsDBNull(14) ? null : reader.GetInt64(14));
}
