using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Data.Files;
using IBK.Bots.Core.Jobs;
using IBK.Bots.Core.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Core.Files;

/// <summary>
/// <see cref="IFiles"/> (plan/12 §4). Registering is the whole of what happens on a person's thread: the bytes are
/// streamed to <c>&lt;Storage:DataDirectory&gt;/inbox/&lt;unique_id&gt;.&lt;ext&gt;</c> (SECURITY §4: to disk, never held
/// whole), one row goes into <c>core.files</c> as <c>buffered</c>, one job is queued. The same Telegram file twice
/// is one row — the unique index decides, so two containers agree. Before a photo is taken in, the volume is asked
/// whether it has <c>storage.min_free_mb_for_photos</c> left; when it has not, the photo is refused with
/// <see cref="FileCodes.DiskFull"/> and the monitoring group hears about it, once an hour at most.
/// </summary>
public sealed partial class FilesService(
    FileStore store,
    IJobs jobs,
    ISettings settings,
    IClock clock,
    IOptions<StorageOptions> storage,
    IIncidentService incidents,
    IServiceState serviceState,
    ILogger<FilesService> logger) : IFiles
{
    public const string MinFreeSetting = "storage.min_free_mb_for_photos";

    /// <summary>The folder under the data directory the buffer lives in (plan/12 §4: <c>/data/inbox</c> on the server).</summary>
    public const string InboxFolderName = "inbox";

    /// <summary>How long the monitoring group is left alone after one "disk is full" incident.</summary>
    public static readonly TimeSpan StorageIncidentInterval = TimeSpan.FromHours(1);

    private DateTimeOffset _storageReportedAt = DateTimeOffset.MinValue;

    /// <summary>Where the local copies are.</summary>
    public string InboxDirectory => Path.GetFullPath(Path.Combine(storage.Value.DataDirectory, InboxFolderName));

    public Result CheckStorage()
    {
        long minimumFree = Math.Max(0, settings.Resolve<int>(MinFreeSetting)) * 1024L * 1024L;
        if (minimumFree == 0)
        {
            return Result.Ok();
        }

        long? free = FreeBytes(InboxDirectory);
        if (free is not { } bytes || bytes >= minimumFree)
        {
            // The disk watchdog feeds the service state (SECURITY §4, part 24): acknowledgements stop mentioning the disk the moment there is room again.
            serviceState.Restore(Dependencies.Storage);
            return Result.Ok();
        }

        AppError refusal = new(FileCodes.DiskFull, ErrorLevel.Error, $"{bytes / (1024 * 1024)} MB free on the volume of {InboxDirectory}, {minimumFree / (1024 * 1024)} MB required for photos.");
        serviceState.Degrade(Dependencies.Storage, Dependencies.TextKey(Dependencies.Storage));
        ReportStorage(refusal);
        return refusal;
    }

    public async Task<Result<FileRegistration>> RegisterAsync(NewFile file, Stream content, CancellationToken cancellationToken = default)
    {
        Validate(file);
        ArgumentNullException.ThrowIfNull(content);

        if (await ExistingAsync(file, cancellationToken) is { } existing)
        {
            return new FileRegistration(existing, IsNew: false);
        }

        if (FileKinds.IsFromAPerson(file.Kind))
        {
            Result room = CheckStorage();
            if (!room.IsSuccess)
            {
                return room.Error!;
            }
        }

        Directory.CreateDirectory(InboxDirectory);
        string path = Path.Combine(InboxDirectory, FileNaming.BufferName(file.TelegramFileUniqueId, file.Mime));
        long bytes;
        try
        {
            await using FileStream target = new(path, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 81920, useAsync: true);
            await content.CopyToAsync(target, cancellationToken);
            bytes = target.Length;
        }
        catch (IOException) when (file.TelegramFileUniqueId is not null)
        {
            // Two registrations of one Telegram file at once: the other one holds the file and wins the row.
            if (await ExistingAsync(file, cancellationToken) is { } raced)
            {
                return new FileRegistration(raced, IsNew: false);
            }

            throw;
        }

        return await InsertAsync(file, path, bytes, cancellationToken);
    }

    public async Task<Result<FileRegistration>> RegisterAsync(NewFile file, string downloadedPath, CancellationToken cancellationToken = default)
    {
        Validate(file);
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadedPath);

        if (await ExistingAsync(file, cancellationToken) is { } existing)
        {
            return new FileRegistration(existing, IsNew: false);
        }

        if (!File.Exists(downloadedPath))
        {
            return new AppError(FileCodes.BufferLost, ErrorLevel.Error, $"{downloadedPath} does not exist.");
        }

        Directory.CreateDirectory(InboxDirectory);
        string path = Path.Combine(InboxDirectory, FileNaming.BufferName(file.TelegramFileUniqueId, file.Mime));
        if (!string.Equals(Path.GetFullPath(downloadedPath), path, StringComparison.Ordinal))
        {
            File.Move(downloadedPath, path, overwrite: true);
        }

        return await InsertAsync(file, path, new FileInfo(path).Length, cancellationToken);
    }

    public Task<FileRef?> GetAsync(long id, CancellationToken cancellationToken = default) => store.GetAsync(id, cancellationToken);

    public Task<FileRef?> FindByTelegramUniqueIdAsync(string telegramFileUniqueId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(telegramFileUniqueId);
        return store.FindByTelegramUniqueIdAsync(telegramFileUniqueId, cancellationToken);
    }

    public Task<IReadOnlyList<FileRef>> ForSubjectAsync(string subjectType, long subjectId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subjectType);
        return store.ForSubjectAsync(subjectType, subjectId, cancellationToken);
    }

    public async Task<Result> RenameAsync(long id, string subjectLabel, int? pageNo = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subjectLabel);

        FileRef? file = await store.GetAsync(id, cancellationToken);
        if (file is null)
        {
            return new AppError(FileCodes.NotFound, ErrorLevel.Error, $"File #{id} does not exist.");
        }

        await store.RenameAsync(id, FileNaming.Subject(subjectLabel, 200), pageNo, cancellationToken);
        if (file.IsUploaded)
        {
            // The name on Drive follows through the job, never through the caller's thread.
            await jobs.EnqueueAsync(
                new NewJob(JobKinds.FilesUpload, FileUploadJob.Payload(id, rename: true), null, file.ModuleCode, $"{JobKinds.FilesUpload}:{id}:rename:{clock.UtcNow.ToUnixTimeSeconds()}"),
                cancellationToken);
        }

        return Result.Ok();
    }

    private async Task<FileRef?> ExistingAsync(NewFile file, CancellationToken cancellationToken) =>
        file.TelegramFileUniqueId is { Length: > 0 } uniqueId
            ? await store.FindByTelegramUniqueIdAsync(uniqueId, cancellationToken)
            : null;

    private async Task<Result<FileRegistration>> InsertAsync(NewFile file, string path, long bytes, CancellationToken cancellationToken)
    {
        DateOnly date = file.Date ?? Formats.Today(clock);
        long? id = await store.InsertAsync(file with { SubjectLabel = FileNaming.Subject(file.SubjectLabel, 200) }, path, bytes, date, clock.UtcNow, cancellationToken);
        if (id is null)
        {
            // The unique index said no: another registration of the same Telegram file was inserted between the lookup and the insert.
            FileRef raced = await store.FindByTelegramUniqueIdAsync(file.TelegramFileUniqueId!, cancellationToken)
                ?? throw new InvalidOperationException($"The Telegram file {file.TelegramFileUniqueId} was inserted by another registration but cannot be read back.");
            return new FileRegistration(raced, IsNew: false);
        }

        FileRef row = await store.GetAsync(id.Value, cancellationToken)
            ?? throw new InvalidOperationException($"File #{id} was inserted but cannot be read back.");
        await jobs.EnqueueAsync(
            new NewJob(JobKinds.FilesUpload, FileUploadJob.Payload(id.Value), null, file.ModuleCode, $"{JobKinds.FilesUpload}:{id.Value}", file.CorrelationId),
            cancellationToken);
        LogRegistered(logger, id.Value, file.ModuleCode, file.Kind, bytes);
        return new FileRegistration(row, IsNew: true);
    }

    private void ReportStorage(AppError refusal)
    {
        DateTimeOffset now = clock.UtcNow;
        if (now - _storageReportedAt < StorageIncidentInterval)
        {
            return;
        }

        _storageReportedAt = now;
        LogDiskFull(logger, refusal.Detail);
        _ = incidents.RecordAsync(new AppError(CoreEvents.StorageLow, ErrorLevel.Error, refusal.Detail), new IncidentContext(), CancellationToken.None);
    }

    private static void Validate(NewFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!ModuleCodes.IsKnown(file.ModuleCode))
        {
            throw new ArgumentException($"\"{file.ModuleCode}\" is not a module code.", nameof(file));
        }

        if (!FileKinds.IsKnown(file.Kind))
        {
            throw new ArgumentException($"\"{file.Kind}\" is not a file kind.", nameof(file));
        }

        if (string.IsNullOrWhiteSpace(file.Mime))
        {
            throw new ArgumentException("A file needs a media type.", nameof(file));
        }

        if (file.PageNo < 0)
        {
            throw new ArgumentException("A page number is 0 or more.", nameof(file));
        }
    }

    /// <summary>Free space on the volume the buffer is on; <see langword="null"/> when the platform cannot say.</summary>
    internal static long? FreeBytes(string directory)
    {
        try
        {
            string probe = Directory.Exists(directory) ? directory : Path.GetPathRoot(directory) ?? directory;
            return new DriveInfo(probe).AvailableFreeSpace;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "File #{FileId} registered for {Module} ({Kind}, {Bytes} bytes); upload queued")]
    private static partial void LogRegistered(ILogger logger, long fileId, string module, string kind, long bytes);

    [LoggerMessage(Level = LogLevel.Error, Message = "Photos refused: {Detail}")]
    private static partial void LogDiskFull(ILogger logger, string detail);
}
