namespace IBK.Bots.Core.Abstractions.Files;

/// <summary>What a row of <c>core.files</c> is (DB_SCHEMA §1.7).</summary>
public static class FileKinds
{
    /// <summary>A photo a person took: a receipt, an invoice page.</summary>
    public const string Photo = "photo";

    /// <summary>A file a person sent as a document — an image sent uncompressed, a PDF.</summary>
    public const string Document = "document";

    public const string ReportPdf = "report_pdf";

    public const string ReportXlsx = "report_xlsx";

    public const string Backup = "backup";

    public static IReadOnlyList<string> All { get; } = [Photo, Document, ReportPdf, ReportXlsx, Backup];

    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind, StringComparer.Ordinal);

    /// <summary>The kinds a person hands in — the ones the disk watchdog refuses when the volume is nearly full.</summary>
    public static bool IsFromAPerson(string kind) => kind is Photo or Document;

    /// <summary>The kinds the platform renders — they go to <c>Звіти/</c>, not to an object's folder.</summary>
    public static bool IsReport(string kind) => kind is ReportPdf or ReportXlsx;
}

/// <summary>Where a file is on its way to Drive (plan/12 §4).</summary>
public static class UploadStatuses
{
    /// <summary>On the local disk, waiting for the upload job.</summary>
    public const string Buffered = "buffered";

    /// <summary>On Drive; the local copy is kept <c>files.buffer_keep_days</c> and then removed.</summary>
    public const string Uploaded = "uploaded";

    /// <summary>The upload job gave up after its last attempt; the local copy stays until somebody re-runs it.</summary>
    public const string Failed = "failed";

    public static IReadOnlyList<string> All { get; } = [Buffered, Uploaded, Failed];

    public static bool IsKnown(string? status) => status is not null && All.Contains(status, StringComparer.Ordinal);
}

/// <summary>The codes <see cref="IFiles"/> answers with; every one has a text a module may show or a log line may carry.</summary>
public static class FileCodes
{
    /// <summary>Less than <c>storage.min_free_mb_for_photos</c> free on the volume of the buffer — photos are refused before they are downloaded (SECURITY §4).</summary>
    public const string DiskFull = "files.disk_full";

    /// <summary>No such row.</summary>
    public const string NotFound = "files.not_found";

    /// <summary>The local copy is gone and there is no Telegram id to fetch it again with.</summary>
    public const string BufferLost = "files.buffer_lost";

    /// <summary>Drive did not answer, or answered 5xx; worth trying again later.</summary>
    public const string DriveUnavailable = "files.drive_unavailable";

    /// <summary>Drive answered 4xx: wrong root folder, a service account without access, a bad key. Trying again changes nothing until the configuration does.</summary>
    public const string DriveRejected = "files.drive_rejected";

    /// <summary><c>Drive:RootFolderId</c> is empty — files stay in the buffer until it is set.</summary>
    public const string DriveNotConfigured = "files.drive_not_configured";

    /// <summary>Whether a failure is the kind that goes away by itself.</summary>
    public static bool IsTransient(string? code) => code == DriveUnavailable;
}

/// <summary>
/// A file a module hands to the platform (plan/12 §4). The module says whose it is and what it is; the platform
/// decides where it lives and what it is called: <c>&lt;YYYY-MM-DD&gt;_&lt;subject&gt;_p&lt;N&gt;.&lt;ext&gt;</c> under
/// <c>&lt;root&gt;/&lt;Модуль&gt;/&lt;Об'єкт код — назва&gt;/&lt;YYYY-MM&gt;/</c>.
/// </summary>
/// <param name="ModuleCode">The module the file belongs to; picks the Drive folder and the budget line.</param>
/// <param name="Kind">One of <see cref="FileKinds"/>.</param>
/// <param name="Mime">The media type as Telegram or the renderer reports it; the extension is derived from it.</param>
/// <param name="SubjectLabel">The human part of the name — <c>exp-000123</c>, <c>РН-4512_Будпостач</c>; sanitised before use.</param>
/// <param name="PageNo">The page within the subject, from 1; 0 for a file that has no pages (a report).</param>
/// <param name="Date">The business date the name and the month folder carry; today in Kyiv when omitted.</param>
/// <param name="ObjectId">The construction object, when the file belongs to one.</param>
/// <param name="SubjectType">The module's word for the thing the file belongs to (<c>submission</c>, <c>delivery</c>).</param>
/// <param name="SubjectId">Its id, so the module can list the files of one thing.</param>
/// <param name="CreatedBy">The platform user who sent it; <see langword="null"/> for a file the platform made.</param>
/// <param name="TelegramFileId">Telegram's <c>file_id</c> — enough to fetch the file again when the buffer is lost.</param>
/// <param name="TelegramFileUniqueId">Telegram's stable id; two registrations with the same one are one file.</param>
/// <param name="CorrelationId">The update this came from.</param>
public sealed record NewFile(
    string ModuleCode,
    string Kind,
    string Mime,
    string SubjectLabel,
    int PageNo = 1,
    DateOnly? Date = null,
    long? ObjectId = null,
    string? SubjectType = null,
    long? SubjectId = null,
    long? CreatedBy = null,
    string? TelegramFileId = null,
    string? TelegramFileUniqueId = null,
    Guid CorrelationId = default);

/// <summary>One row of <c>core.files</c> as a module sees it.</summary>
public sealed record FileRef(
    long Id,
    string ModuleCode,
    long? ObjectId,
    string Kind,
    string? TelegramFileId,
    string? TelegramFileUniqueId,
    string Mime,
    long Bytes,
    string? LocalPath,
    string? DriveFileId,
    string? DriveUrl,
    string UploadStatus,
    DateTimeOffset? UploadedAt,
    string? SubjectType,
    long? SubjectId,
    string SubjectLabel,
    int PageNo,
    DateOnly Date,
    long? CreatedBy,
    DateTimeOffset CreatedAt)
{
    public bool IsUploaded => UploadStatus == UploadStatuses.Uploaded;

    /// <summary>The Drive link when there is one, else <see langword="null"/> — never a path on the container.</summary>
    public string? Link => DriveUrl;
}

/// <summary>What registering gave back: the row, and whether it was made by this call or found by the Telegram id.</summary>
/// <param name="File">The row.</param>
/// <param name="IsNew"><see langword="false"/> when the same Telegram file was registered before; the content was not read then, and the module decides what to say.</param>
public sealed record FileRegistration(FileRef File, bool IsNew);

/// <summary>
/// The one door to binaries (plan/12): registering puts a file on the local disk and a row in <c>core.files</c> —
/// one stream and one insert, which is all a tap may pay — and everything after that (the Drive folder, the name,
/// the upload, the retries, the cleanup of the buffer) is the platform's job and happens later. Modules never see
/// a Google type, a path scheme or a retry policy.
/// </summary>
public interface IFiles
{
    /// <summary>
    /// Whether a photo may be taken in right now — <see cref="FileCodes.DiskFull"/> when the buffer's volume has
    /// less than <c>storage.min_free_mb_for_photos</c> free (SECURITY §4). Cheap: ask before downloading.
    /// </summary>
    Result CheckStorage();

    /// <summary>
    /// Streams <paramref name="content"/> into the buffer, inserts the row as <see cref="UploadStatuses.Buffered"/>
    /// and queues the upload. A <see cref="NewFile.TelegramFileUniqueId"/> that was registered before returns that
    /// row with <see cref="FileRegistration.IsNew"/> false, without reading the stream.
    /// </summary>
    Task<Result<FileRegistration>> RegisterAsync(NewFile file, Stream content, CancellationToken cancellationToken = default);

    /// <summary>
    /// The same for a file that is already on disk — one <c>ITelegramTransport.DownloadAsync</c> put there. It is
    /// moved into the buffer under its own name; the caller's path is not valid afterwards.
    /// </summary>
    Task<Result<FileRegistration>> RegisterAsync(NewFile file, string downloadedPath, CancellationToken cancellationToken = default);

    Task<FileRef?> GetAsync(long id, CancellationToken cancellationToken = default);

    Task<FileRef?> FindByTelegramUniqueIdAsync(string telegramFileUniqueId, CancellationToken cancellationToken = default);

    /// <summary>Every file of one thing, oldest first — the pages of a document.</summary>
    Task<IReadOnlyList<FileRef>> ForSubjectAsync(string subjectType, long subjectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives the file its final name once the module knows it — the invoice number after recognition. Stored at
    /// once; a file already on Drive is renamed there by the upload job, never on the caller's thread.
    /// </summary>
    Task<Result> RenameAsync(long id, string subjectLabel, int? pageNo = null, CancellationToken cancellationToken = default);
}
