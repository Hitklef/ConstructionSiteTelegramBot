using IBK.Bots.Core.Data;
using IBK.Bots.Expenses.Application.Abstractions;
using IBK.Bots.Expenses.Application.Prepared;
using IBK.Bots.Expenses.Infrastructure.Persistence.Entities;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Expenses.Infrastructure.Persistence;

/// <summary>
/// <c>expenses.submissions</c> over Npgsql (DB_SCHEMA §2), in the shape core's own stores have: every statement is
/// parameterised text, every status change names the statuses it moves between, and nothing is ever deleted.
/// </summary>
internal sealed class SubmissionStore(IDatabaseConnections connections) : ISubmissionStore
{
    private const string Table = "expenses.submissions";

    private const string Columns =
        "id, bot_id, chat_id, message_id, user_id, object_id, kind, raw_text, tg_file_id, tg_file_unique_id, file_id, " +
        "status, ai_run_id, ocr_summary::text, prepared::text, failure_code, card_message_id, received_at, finished_at, correlation_id";

    private static readonly string InsertSql = $"""
        INSERT INTO {Table}
            (bot_id, chat_id, message_id, user_id, object_id, kind, raw_text, tg_file_id, tg_file_unique_id, status, received_at, correlation_id)
        VALUES (@bot_id, @chat_id, @message_id, @user_id, @object_id, @kind, @raw_text, @tg_file_id, @tg_file_unique_id,
                '{SubmissionStatuses.Received}', @now, @correlation_id)
        ON CONFLICT (bot_id, chat_id, message_id) DO NOTHING
        RETURNING {Columns}
        """;

    private static readonly string ByMessageSql = $"SELECT {Columns} FROM {Table} WHERE bot_id = @bot_id AND chat_id = @chat_id AND message_id = @message_id";

    private static readonly string FindSql = $"SELECT {Columns} FROM {Table} WHERE id = @id";

    private static readonly string SetCardSql = $"UPDATE {Table} SET card_message_id = @message_id WHERE id = @id";

    private static readonly string SetFileSql = $"UPDATE {Table} SET file_id = @file_id WHERE id = @id";

    private static readonly string MarkProcessingSql = $"""
        UPDATE {Table} SET status = '{SubmissionStatuses.Processing}'
        WHERE id = @id AND status IN ('{SubmissionStatuses.Received}', '{SubmissionStatuses.Processing}', '{SubmissionStatuses.NeedsConfirmation}')
        """;

    private static readonly string SavePreparedSql = $"""
        UPDATE {Table}
        SET prepared = @prepared, ai_run_id = coalesce(@ai_run_id, ai_run_id), ocr_summary = coalesce(@ocr_summary, ocr_summary), status = @status, failure_code = NULL
        WHERE id = @id AND status IN ('{SubmissionStatuses.Received}', '{SubmissionStatuses.Processing}', '{SubmissionStatuses.NeedsConfirmation}')
        """;

    private static readonly string FinishSql = $"""
        UPDATE {Table} SET status = @status, failure_code = @failure_code, finished_at = @now
        WHERE id = @id AND status IN ('{SubmissionStatuses.Received}', '{SubmissionStatuses.Processing}', '{SubmissionStatuses.NeedsConfirmation}')
        """;

    private static readonly string ReplacePhotoSql = $"""
        UPDATE {Table}
        SET tg_file_id = @tg_file_id, tg_file_unique_id = @tg_file_unique_id, file_id = NULL, raw_text = coalesce(@caption, raw_text),
            status = '{SubmissionStatuses.Received}', failure_code = NULL, finished_at = NULL
        WHERE id = @id AND status IN ('{SubmissionStatuses.Received}', '{SubmissionStatuses.Processing}', '{SubmissionStatuses.NeedsConfirmation}')
        """;

    private static readonly string OpenPhotoSql = $"""
        SELECT 1 FROM {Table}
        WHERE tg_file_unique_id = @tg_file_unique_id
          AND status IN ('{SubmissionStatuses.Received}', '{SubmissionStatuses.Processing}', '{SubmissionStatuses.NeedsConfirmation}')
        LIMIT 1
        """;

    private static readonly string OpenSinceSql = $"""
        SELECT {Columns} FROM {Table}
        WHERE user_id = @user_id AND received_at >= @since
          AND status IN ('{SubmissionStatuses.Received}', '{SubmissionStatuses.Processing}', '{SubmissionStatuses.NeedsConfirmation}')
        ORDER BY received_at DESC, id DESC
        """;

    public async Task<(Submission Submission, bool IsNew)> CreateAsync(NewSubmission submission, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(submission);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using (NpgsqlCommand insert = new(InsertSql, connection))
        {
            insert.Parameters.AddWithValue("bot_id", submission.BotId);
            insert.Parameters.AddWithValue("chat_id", submission.ChatId);
            insert.Parameters.AddWithValue("message_id", submission.MessageId);
            insert.Parameters.AddWithValue("user_id", submission.UserId);
            insert.Parameters.AddWithValue("object_id", submission.ObjectId);
            insert.Parameters.AddWithValue("kind", submission.Kind);
            insert.Parameters.AddWithValue("raw_text", NpgsqlDbType.Varchar, (object?)submission.RawText ?? DBNull.Value);
            insert.Parameters.AddWithValue("tg_file_id", NpgsqlDbType.Varchar, (object?)submission.TgFileId ?? DBNull.Value);
            insert.Parameters.AddWithValue("tg_file_unique_id", NpgsqlDbType.Varchar, (object?)submission.TgFileUniqueId ?? DBNull.Value);
            insert.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, now.ToUniversalTime());
            insert.Parameters.AddWithValue("correlation_id", NpgsqlDbType.Uuid, submission.CorrelationId);
            await using NpgsqlDataReader reader = await insert.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                return (Read(reader), true);
            }
        }

        await using NpgsqlCommand existing = new(ByMessageSql, connection);
        existing.Parameters.AddWithValue("bot_id", submission.BotId);
        existing.Parameters.AddWithValue("chat_id", submission.ChatId);
        existing.Parameters.AddWithValue("message_id", submission.MessageId);
        return ((await SingleAsync(existing, cancellationToken))!, false);
    }

    public async Task<Submission?> FindAsync(long id, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(FindSql, connection);
        command.Parameters.AddWithValue("id", id);
        return await SingleAsync(command, cancellationToken);
    }

    public async Task SetCardAsync(long id, int messageId, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(SetCardSql, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("message_id", messageId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task SetFileAsync(long id, long fileId, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(SetFileSql, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("file_id", fileId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> MarkProcessingAsync(long id, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(MarkProcessingSql, connection);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<bool> SavePreparedAsync(long id, PreparedSubmission prepared, long? aiRunId, string? ocrSummary, string status, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(SavePreparedSql, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("prepared", NpgsqlDbType.Jsonb, prepared.ToJson());
        command.Parameters.AddWithValue("ai_run_id", NpgsqlDbType.Bigint, (object?)aiRunId ?? DBNull.Value);
        command.Parameters.AddWithValue("ocr_summary", NpgsqlDbType.Jsonb, ocrSummary is null ? DBNull.Value : System.Text.Json.JsonSerializer.Serialize(ocrSummary));
        command.Parameters.AddWithValue("status", status);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<bool> FinishAsync(long id, string status, string? failureCode, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(FinishSql, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("failure_code", NpgsqlDbType.Varchar, (object?)failureCode ?? DBNull.Value);
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, now.ToUniversalTime());
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<bool> ReplacePhotoAsync(long id, string tgFileId, string tgFileUniqueId, string? caption, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(ReplacePhotoSql, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("tg_file_id", tgFileId);
        command.Parameters.AddWithValue("tg_file_unique_id", tgFileUniqueId);
        command.Parameters.AddWithValue("caption", NpgsqlDbType.Varchar, (object?)caption ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<bool> HasOpenPhotoAsync(string tgFileUniqueId, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(OpenPhotoSql, connection);
        command.Parameters.AddWithValue("tg_file_unique_id", tgFileUniqueId);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async Task<IReadOnlyList<Submission>> OpenSinceAsync(long userId, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(OpenSinceSql, connection);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("since", NpgsqlDbType.TimestampTz, since.ToUniversalTime());
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        List<Submission> rows = [];
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(Read(reader));
        }

        return rows;
    }

    private static async Task<Submission?> SingleAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    private static Submission Read(NpgsqlDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetInt64(2),
            reader.GetInt64(3),
            reader.GetInt64(4),
            reader.GetInt64(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetInt64(10),
            reader.GetString(11),
            reader.IsDBNull(12) ? null : reader.GetInt64(12),
            reader.IsDBNull(13) ? null : ReadSummary(reader.GetString(13)),
            reader.IsDBNull(14) ? null : PreparedSubmission.Parse(reader.GetString(14)),
            reader.IsDBNull(15) ? null : reader.GetString(15),
            reader.IsDBNull(16) ? null : reader.GetInt32(16),
            reader.GetFieldValue<DateTimeOffset>(17),
            reader.IsDBNull(18) ? null : reader.GetFieldValue<DateTimeOffset>(18),
            reader.GetGuid(19));

    /// <summary>The OCR summary is stored as a JSON string; it is read back as the sentence it was.</summary>
    private static string ReadSummary(string json)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<string>(json) ?? json;
        }
        catch (System.Text.Json.JsonException)
        {
            return json;
        }
    }
}
