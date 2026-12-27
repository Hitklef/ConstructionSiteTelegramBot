using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data.Files;
using IBK.Bots.Core.Jobs;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Files;

/// <summary>
/// The job <c>core.files_cleanup</c> (plan/12 §4), once a night. Two duties: the buffer is not an archive — a local
/// copy whose file has been on Drive for <c>files.buffer_keep_days</c> leaves the disk (the row keeps the Drive link;
/// a <c>buffered</c> or <c>failed</c> copy is never touched, it is the only copy there is); and nothing stays stuck —
/// a file that is <c>failed</c>, or <c>buffered</c> for longer than an hour without reaching Drive, gets its upload
/// queued again, so an outage longer than the scheduler's five attempts still ends with every file on Drive once
/// Drive is back, and a <c>Drive:RootFolderId</c> set weeks after the first photo catches up by itself.
/// </summary>
public sealed partial class FilesCleanupJob(FileStore store, IDrive drive, IJobs jobs, ISettings settings, IClock clock, ILogger<FilesCleanupJob> logger) : IJobHandler
{
    public const string KeepDaysSetting = "files.buffer_keep_days";

    /// <summary>What is used when the setting is missing or nonsense.</summary>
    public const int DefaultKeepDays = 7;

    /// <summary>A <c>buffered</c> file older than this without an upload is stuck: the job that should have taken it is gone.</summary>
    public static readonly TimeSpan StuckAfter = TimeSpan.FromHours(1);

    private const int BatchSize = 500;

    public string Kind => JobKinds.FilesCleanup;

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        int keepDays = settings.Resolve<int>(KeepDaysSetting);
        if (keepDays <= 0)
        {
            keepDays = DefaultKeepDays;
        }

        DateTimeOffset now = clock.UtcNow;
        int removed = await RemoveOldCopiesAsync(now.AddDays(-keepDays), cancellationToken);
        int requeued = drive.IsConfigured ? await RequeueStuckAsync(now, cancellationToken) : 0;
        if (removed > 0 || requeued > 0)
        {
            LogDone(logger, removed, keepDays, requeued);
        }
    }

    /// <summary>Local copies of uploaded files older than <paramref name="before"/>; a copy that is already gone still has its path cleared.</summary>
    private async Task<int> RemoveOldCopiesAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        int removed = 0;
        IReadOnlyList<BufferedCopy> copies = await store.UploadedBufferOlderThanAsync(before, BatchSize, cancellationToken);
        foreach (BufferedCopy copy in copies)
        {
            try
            {
                if (File.Exists(copy.LocalPath))
                {
                    File.Delete(copy.LocalPath);
                }

                await store.SetLocalPathAsync(copy.Id, null, cancellationToken);
                removed++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                LogNotRemoved(logger, exception, copy.Id, copy.LocalPath);
            }
        }

        return removed;
    }

    /// <summary>One new upload job per stuck file, deduplicated per day so a nightly run never doubles a queue that is merely slow.</summary>
    private async Task<int> RequeueStuckAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        IReadOnlyList<long> stuck = await store.StuckAsync(now - StuckAfter, BatchSize, cancellationToken);
        string day = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        foreach (long fileId in stuck)
        {
            await jobs.EnqueueAsync(
                new NewJob(JobKinds.FilesUpload, FileUploadJob.Payload(fileId), null, ModuleCodes.Core, $"{JobKinds.FilesUpload}:{fileId}:sweep:{day}"),
                cancellationToken);
        }

        return stuck.Count;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Files: {Removed} local cop(ies) older than {Days} day(s) removed, {Requeued} stuck upload(s) queued again")]
    private static partial void LogDone(ILogger logger, int removed, int days, int requeued);

    [LoggerMessage(Level = LogLevel.Warning, Message = "File #{FileId}: the local copy {Path} could not be removed")]
    private static partial void LogNotRemoved(ILogger logger, Exception exception, long fileId, string path);
}
