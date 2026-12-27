using IBK.Bots.Core.Abstractions.Files;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Core.Data.Files;

/// <summary>A file of the buffer that may leave the disk: its id and where it is.</summary>
public sealed record BufferedCopy(long Id, string LocalPath);

/// <summary>
/// <c>core.files</c> as the service and the two jobs use it (plan/12 §4). Plain Npgsql like the other hot tables:
/// the dedup question is asked on every photo, the insert must be one statement so that a tap pays for one round
/// trip, and the jobs run long after any <c>DbContext</c> of the update that created the row is gone.
/// </summary>
public sealed class FileStore(IDatabaseConnections connections)
{
    private const string Table = CoreDbContext.SchemaName + ".files";

    private const string Columns =
        "id, module_code, object_id, kind, tg_file_id, tg_file_unique_id, mime, bytes, local_path, drive_file_id, drive_url, " +
        "upload_status, uploaded_at, subject_type, subject_id, subject_label, page_no, file_date, created_by, created_at";

    private static readonly string InsertSql = $"""
        INSERT INTO {Table}
            (module_code, object_id, kind, tg_file_id, tg_file_unique_id, mime, bytes, local_path, upload_status,
             subject_type, subject_id, subject_label, page_no, file_date, created_by, created_at)
        VALUES
            (@module_code, @object_id, @kind, @tg_file_id, @tg_file_unique_id, @mime, @bytes, @local_path, '{UploadStatuses.Buffered}',
             @subject_type, @subject_id, @subject_label, @page_no, @file_date, @created_by, @now)
        ON CONFLICT (tg_file_unique_id) DO NOTHING
        RETURNING id
        """;

    private static readonly string GetSql = $"SELECT {Columns} FROM {Table} WHERE id = @id";

    private static readonly string FindByUniqueIdSql = $"SELECT {Columns} FROM {Table} WHERE tg_file_unique_id = @unique_id";

    private static readonly string ForSubjectSql = $"""
        SELECT {Columns} FROM {Table}
        WHERE subject_type = @subject_type AND subject_id = @subject_id
        ORDER BY page_no, id
        """;

    private static readonly string MarkUploadedSql = $"""
        UPDATE {Table}
        SET upload_status = '{UploadStatuses.Uploaded}', drive_file_id = @drive_file_id, drive_url = @drive_url, uploaded_at = @now
        WHERE id = @id
        """;

    private static readonly string MarkFailedSql = $"UPDATE {Table} SET upload_status = '{UploadStatuses.Failed}' WHERE id = @id AND upload_status <> '{UploadStatuses.Uploaded}'";

    private static readonly string SetLocalPathSql = $"UPDATE {Table} SET local_path = @local_path WHERE id = @id";

    private static readonly string RenameSql = $"UPDATE {Table} SET subject_label = @subject_label, page_no = COALESCE(@page_no, page_no) WHERE id = @id";

    private static readonly string UploadedBufferOlderThanSql = $"""
        SELECT id, local_path FROM {Table}
        WHERE upload_status = '{UploadStatuses.Uploaded}' AND local_path IS NOT NULL AND uploaded_at < @before
        ORDER BY uploaded_at
        LIMIT @limit
        """;

    private static readonly string StuckSql = $"""
        SELECT id FROM {Table}
        WHERE upload_status = '{UploadStatuses.Failed}'
           OR (upload_status = '{UploadStatuses.Buffered}' AND created_at < @before)
        ORDER BY id
        LIMIT @limit
        """;

    private static readonly string CountByStatusSql = $"SELECT count(*) FROM {Table} WHERE upload_status = @status";

    /// <summary>
    /// Inserts the row, or — when another registration of the same Telegram file got there first — returns
    /// <see langword="null"/> so the caller can read that row instead. The unique index decides the race, not the code.
    /// </summary>
    public async Task<long?> InsertAsync(NewFile file, string? localPath, long bytes, DateOnly fileDate, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(InsertSql, connection);
        command.Parameters.AddWithValue("module_code", file.ModuleCode);
        command.Parameters.AddWithValue("object_id", NpgsqlDbType.Bigint, (object?)file.ObjectId ?? DBNull.Value);
        command.Parameters.AddWithValue("kind", file.Kind);
        command.Parameters.AddWithValue("tg_file_id", NpgsqlDbType.Text, (object?)file.TelegramFileId ?? DBNull.Value);
        command.Parameters.AddWithValue("tg_file_unique_id", NpgsqlDbType.Text, (object?)file.TelegramFileUniqueId ?? DBNull.Value);
        command.Parameters.AddWithValue("mime", file.Mime);
        command.Parameters.AddWithValue("bytes", bytes);
        command.Parameters.AddWithValue("local_path", NpgsqlDbType.Text, (object?)localPath ?? DBNull.Value);
        command.Parameters.AddWithValue("subject_type", NpgsqlDbType.Text, (object?)file.SubjectType ?? DBNull.Value);
        command.Parameters.AddWithValue("subject_id", NpgsqlDbType.Bigint, (object?)file.SubjectId ?? DBNull.Value);
        command.Parameters.AddWithValue("subject_label", file.SubjectLabel);
        command.Parameters.AddWithValue("page_no", file.PageNo);
        command.Parameters.AddWithValue("file_date", NpgsqlDbType.Date, fileDate);
        command.Parameters.AddWithValue("created_by", NpgsqlDbType.Bigint, (object?)file.CreatedBy ?? DBNull.Value);
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, now.ToUniversalTime());
        object? id = await command.ExecuteScalarAsync(cancellationToken);
        return id is long value ? value : null;
    }

    public async Task<FileRef?> GetAsync(long id, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(GetSql, connection);
        command.Parameters.AddWithValue("id", id);
        return await ReadOneAsync(command, cancellationToken);
    }

    public async Task<FileRef?> FindByTelegramUniqueIdAsync(string telegramFileUniqueId, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(FindByUniqueIdSql, connection);
        command.Parameters.AddWithValue("unique_id", telegramFileUniqueId);
        return await ReadOneAsync(command, cancellationToken);
    }

    public async Task<IReadOnlyList<FileRef>> ForSubjectAsync(string subjectType, long subjectId, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(ForSubjectSql, connection);
        command.Parameters.AddWithValue("subject_type", subjectType);
        command.Parameters.AddWithValue("subject_id", subjectId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        List<FileRef> files = [];
        while (await reader.ReadAsync(cancellationToken))
        {
            files.Add(Read(reader));
        }

        return files;
    }

    public async Task MarkUploadedAsync(long id, string driveFileId, string driveUrl, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(MarkUploadedSql, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("drive_file_id", driveFileId);
        command.Parameters.AddWithValue("drive_url", driveUrl);
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, now.ToUniversalTime());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Gives up on the upload. A file that is already on Drive is left alone whatever the caller thinks.</summary>
    public async Task MarkFailedAsync(long id, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(MarkFailedSql, connection);
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Records where the local copy is now — a re-download — or that there is none (<see langword="null"/>).</summary>
    public async Task SetLocalPathAsync(long id, string? localPath, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(SetLocalPathSql, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("local_path", NpgsqlDbType.Text, (object?)localPath ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> RenameAsync(long id, string subjectLabel, int? pageNo, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(RenameSql, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("subject_label", subjectLabel);
        command.Parameters.AddWithValue("page_no", NpgsqlDbType.Integer, (object?)pageNo ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    /// <summary>Uploaded files whose local copy is older than <paramref name="before"/> — what the cleanup may remove.</summary>
    public async Task<IReadOnlyList<BufferedCopy>> UploadedBufferOlderThanAsync(DateTimeOffset before, int limit, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(UploadedBufferOlderThanSql, connection);
        command.Parameters.AddWithValue("before", NpgsqlDbType.TimestampTz, before.ToUniversalTime());
        command.Parameters.AddWithValue("limit", limit);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        List<BufferedCopy> copies = [];
        while (await reader.ReadAsync(cancellationToken))
        {
            copies.Add(new BufferedCopy(reader.GetInt64(0), reader.GetString(1)));
        }

        return copies;
    }

    /// <summary>Files that should be on Drive and are not: given up on, or buffered since before <paramref name="before"/>.</summary>
    public async Task<IReadOnlyList<long>> StuckAsync(DateTimeOffset before, int limit, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(StuckSql, connection);
        command.Parameters.AddWithValue("before", NpgsqlDbType.TimestampTz, before.ToUniversalTime());
        command.Parameters.AddWithValue("limit", limit);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        List<long> ids = [];
        while (await reader.ReadAsync(cancellationToken))
        {
            ids.Add(reader.GetInt64(0));
        }

        return ids;
    }

    public async Task<long> CountAsync(string uploadStatus, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(CountByStatusSql, connection);
        command.Parameters.AddWithValue("status", uploadStatus);
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task<FileRef?> ReadOneAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    private static FileRef Read(NpgsqlDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetInt64(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetString(6),
            reader.GetInt64(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.GetString(11),
            reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.IsDBNull(14) ? null : reader.GetInt64(14),
            reader.GetString(15),
            reader.GetInt32(16),
            reader.GetFieldValue<DateOnly>(17),
            reader.IsDBNull(18) ? null : reader.GetInt64(18),
            reader.GetFieldValue<DateTimeOffset>(19));
}
