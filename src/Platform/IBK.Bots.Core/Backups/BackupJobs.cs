using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Files;
using IBK.Bots.Core.Incidents;
using IBK.Bots.Core.Jobs;
using IBK.Bots.Core.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Core.Backups;

/// <summary>
/// <c>backup.daily</c> (plan/21 §4): the copy, every night. The job is thin on purpose — <see cref="BackupService"/>
/// does the work, and what belongs here is the one thing an operator sees, which is the monitoring line that says the
/// copy exists, how big it is and how long it took. A failure is an incident with a code, because a backup that
/// stopped running is the kind of thing nobody notices until the day it is needed.
/// </summary>
public sealed class BackupJob(
    BackupService backups,
    IIncidentService incidents,
    IMonitoringGroup monitoring,
    IEventCatalog events,
    IClock clock) : IJobHandler
{
    public string Kind => JobKinds.BackupDaily;

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        BackupOutcome outcome;
        try
        {
            outcome = await backups.CreateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            await incidents.RecordAsync(
                new AppError(CoreEvents.BackupFailed, ErrorLevel.Critical, exception.Message) { Cause = exception },
                new IncidentContext(),
                cancellationToken)
                .ConfigureAwait(false);
            throw;
        }

        await monitoring.PostAsync(
            new MonitoringMessage(
                events.Find(CoreEvents.BackupDone)!,
                string.Empty,
                new IncidentContext(),
                Line(outcome),
                clock.UtcNow),
            cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>What the monitoring group reads: the file, its size, how long it took, and the one warning that matters.</summary>
    internal static string Line(BackupOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        string size = Megabytes(outcome.Bytes);
        string seconds = outcome.Elapsed.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture);
        string line = $"{Path.GetFileName(outcome.Path)} · {size} МБ · {seconds} с";
        return outcome.Encrypted ? line : line + " · БЕЗ ШИФРУВАННЯ (Backup:Key не задано)";
    }

    internal static string Megabytes(long bytes) => (bytes / 1024d / 1024d).ToString("F1", CultureInfo.InvariantCulture);
}

/// <summary>
/// <c>backup.weekly_offsite</c> (plan/21 §4): once a week the newest encrypted copy is handed to the platform's own
/// file service, which puts it in Drive's <c>Backups/</c> folder through the upload job that every other file uses.
/// <para>
/// Off-site means encrypted, so a run without <c>Backup:Key</c> does nothing and says why: sending a readable dump of
/// every phone number in the business to a cloud folder is not a backup strategy, it is a leak with a schedule.
/// </para>
/// </summary>
public sealed partial class OffsiteBackupJob(
    BackupService backups,
    IFiles files,
    IDrive drive,
    IOptionsMonitor<BackupOptions> options,
    IClock clock,
    ILogger<OffsiteBackupJob> logger) : IJobHandler
{
    public string Kind => JobKinds.BackupOffsite;

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        if (!BackupArchive.IsKeyUsable(options.CurrentValue.Key))
        {
            LogSkipped(logger, "Backup:Key is not set");
            return;
        }

        if (!drive.IsConfigured)
        {
            LogSkipped(logger, "Drive:RootFolderId is not set");
            return;
        }

        if (backups.Newest() is not { } newest || !newest.Name.EndsWith(BackupArchive.Extension, StringComparison.Ordinal))
        {
            LogSkipped(logger, "there is no encrypted copy on disk yet");
            return;
        }

        // Copied rather than moved: the local retention owns the local copies, and this job must not shorten it.
        string staged = Path.Combine(Path.GetTempPath(), newest.Name);
        File.Copy(newest.FullName, staged, overwrite: true);

        DateOnly day = BackupNames.DayOf(newest.Name) ?? DateOnly.FromDateTime(Formats.Local(clock.UtcNow).DateTime);
        Result<FileRegistration> registered = await files.RegisterAsync(
            new NewFile(
                ModuleCodes.Core,
                FileKinds.Backup,
                "application/octet-stream",
                Path.GetFileNameWithoutExtension(newest.Name),
                Date: day),
            staged,
            cancellationToken)
            .ConfigureAwait(false);

        if (!registered.IsSuccess)
        {
            LogSkipped(logger, registered.Error!.Detail);
            return;
        }

        LogQueued(logger, newest.Name, newest.Length);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Off-site backup skipped: {Reason}")]
    private static partial void LogSkipped(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Off-site backup {File} ({Bytes} bytes) queued for Drive")]
    private static partial void LogQueued(ILogger logger, string file, long bytes);
}

/// <summary>
/// <c>storage.check</c> (plan/21 §4). The platform already refuses photos when the buffer's volume runs low, but it
/// only finds out when somebody sends one — which means the first person to hear about a full disk is a foreman
/// standing in the rain. This asks the disk on a schedule instead, so the monitoring group hears it first.
/// </summary>
public sealed class StorageCheckJob(IFiles files) : IJobHandler
{
    public string Kind => JobKinds.StorageCheck;

    /// <summary><c>CheckStorage</c> raises <c>core.storage_low</c> and feeds the service state; the job only asks.</summary>
    public Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        _ = files.CheckStorage();
        return Task.CompletedTask;
    }
}
