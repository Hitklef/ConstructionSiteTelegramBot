using System.Text.Json;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Data.Files;
using IBK.Bots.Core.Jobs;
using IBK.Bots.Core.Resilience;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Files;

/// <summary>
/// The job <c>core.files_upload</c> (plan/12 §4): one file from the buffer to its Drive folder, under its Drive name.
/// It runs behind the platform's heavy-operation gate (two at a time, whoever the sender), inside the 120-second
/// budget of SECURITY §4, and it fails by throwing — the scheduler's 1 → 5 → 30 minute backoff is the retry policy
/// (plan/10 §4), the fifth failure marks the row <c>failed</c>. A buffer that is gone is fetched from Telegram
/// again (Telegram is the backup of the buffer, not the other way round). Failures go to the
/// Drive <see cref="Breaker"/> (SECURITY §4, part 24): the first one degrades <c>drive</c> and tells the monitoring
/// group once, the fifth in a row opens the breaker for a minute during which upload jobs fail fast without a call,
/// and the first success restores everything.
/// </summary>
public sealed partial class FileUploadJob(
    FileStore store,
    IDrive drive,
    FolderResolver folders,
    IHeavyOpGate gate,
    Breakers breakers,
    IIncidentService incidents,
    ITelegramTransports transports,
    IClock clock,
    ILogger<FileUploadJob> logger) : IJobHandler
{
    /// <summary>How long a job waits between two attempts to take a slot of the gate.</summary>
    public static readonly TimeSpan GateRetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>SECURITY §4: the Drive upload budget.</summary>
    public static readonly TimeSpan Budget = DriveClient.RequestTimeout;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private int _outageReported;
    private int _driveOffLogged;

    public string Kind => JobKinds.FilesUpload;

    /// <summary>The payload of one job: which row, and whether it is only the name that changed.</summary>
    public static string Payload(long fileId, bool rename = false) => JsonSerializer.Serialize(new UploadPayload(fileId, rename), Json);

    internal static UploadPayload? ReadPayload(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<UploadPayload>(payload, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        UploadPayload payload = ReadPayload(context.Payload)
            ?? throw new InvalidOperationException($"Upload job #{context.JobId} has no readable payload.");

        FileRef? file = await store.GetAsync(payload.FileId, cancellationToken);
        if (file is null)
        {
            LogGone(logger, payload.FileId, context.JobId);
            return;
        }

        if (!drive.IsConfigured)
        {
            if (Interlocked.Exchange(ref _driveOffLogged, 1) == 0)
            {
                LogDriveOff(logger);
            }

            return;
        }

        if (file.IsUploaded && !payload.Rename)
        {
            return;
        }

        Breaker circuit = breakers.For(Dependencies.Drive);
        if (!circuit.Allow())
        {
            // The breaker is open (SECURITY §4): Drive failed five times in a row and is left alone for a minute; the scheduler's backoff is the wait.
            throw new InvalidOperationException($"Drive is degraded; waiting {circuit.RemainingOpen.TotalSeconds:0} s before trying again.");
        }

        using IDisposable slot = await AcquireAsync(cancellationToken);
        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(Budget);
        try
        {
            await UploadAsync(context, file, payload.Rename, budget.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await FailAsync(context, file, new AppError(FileCodes.DriveUnavailable, ErrorLevel.Error, $"the upload of file #{file.Id} did not finish within {Budget.TotalSeconds:0} s"), cancellationToken);
        }
    }

    private async Task UploadAsync(JobContext context, FileRef file, bool rename, CancellationToken cancellationToken)
    {
        string name = FileNaming.DriveName(file.Date, file.SubjectLabel, file.PageNo, file.Mime);
        if (rename && file.IsUploaded)
        {
            Result renamed = await drive.RenameAsync(file.DriveFileId!, name, cancellationToken);
            if (!renamed.IsSuccess)
            {
                await FailAsync(context, file, renamed.Error!, cancellationToken);
            }

            Recovered();
            LogRenamed(logger, file.Id, name);
            return;
        }

        string? path = await LocalCopyAsync(file, cancellationToken);
        if (path is null)
        {
            await store.MarkFailedAsync(file.Id, cancellationToken);
            await incidents.RecordAsync(
                new AppError(CoreEvents.FileUploadFailed, ErrorLevel.Notice, $"file #{file.Id} ({file.ModuleCode}, {file.Kind}): the local copy is gone and Telegram does not give it again"),
                new IncidentContext(file.ModuleCode, CorrelationId: context.CorrelationId, ObjectId: file.ObjectId),
                cancellationToken);
            return;
        }

        Result<string> folder = await folders.ResolveAsync(file, cancellationToken);
        if (!folder.IsSuccess)
        {
            await FailAsync(context, file, folder.Error!, cancellationToken);
        }

        Result<DriveUploadResult> uploaded;
        await using (FileStream content = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 81920, useAsync: true))
        {
            uploaded = await drive.UploadAsync(new DriveUploadRequest(content, content.Length, name, file.Mime, folder.Value), cancellationToken);
        }

        if (!uploaded.IsSuccess)
        {
            await FailAsync(context, file, uploaded.Error!, cancellationToken);
        }

        await store.MarkUploadedAsync(file.Id, uploaded.Value.FileId, uploaded.Value.Url, clock.UtcNow, cancellationToken);
        Recovered();
        LogUploaded(logger, file.Id, name, file.Bytes, context.Attempt);
    }

    /// <summary>The local copy, fetched from Telegram again when the buffer lost it; <see langword="null"/> when there is no way to get one.</summary>
    private async Task<string?> LocalCopyAsync(FileRef file, CancellationToken cancellationToken)
    {
        if (file.LocalPath is { } path && File.Exists(path))
        {
            return path;
        }

        if (file.TelegramFileId is not { Length: > 0 } fileId)
        {
            return null;
        }

        string directory = Path.GetDirectoryName(file.LocalPath ?? string.Empty) is { Length: > 0 } known
            ? known
            : Path.Combine(Path.GetTempPath(), "ibk-inbox");
        Directory.CreateDirectory(directory);
        foreach (string bot in transports.Names)
        {
            if (transports.Find(bot) is not { } transport)
            {
                continue;
            }

            DownloadedFile? downloaded = await transport.DownloadAsync(fileId, directory, cancellationToken);
            if (downloaded is null)
            {
                continue;
            }

            string target = Path.Combine(directory, FileNaming.BufferName(file.TelegramFileUniqueId, file.Mime));
            if (!string.Equals(Path.GetFullPath(downloaded.Path), Path.GetFullPath(target), StringComparison.Ordinal))
            {
                File.Move(downloaded.Path, target, overwrite: true);
            }

            await store.SetLocalPathAsync(file.Id, target, cancellationToken);
            LogRefetched(logger, file.Id, bot);
            return target;
        }

        return null;
    }

    /// <summary>Bookkeeping of a failure, then the throw the scheduler expects.</summary>
    private async Task FailAsync(JobContext context, FileRef file, AppError error, CancellationToken cancellationToken)
    {
        Breaker circuit = breakers.For(Dependencies.Drive);
        if (circuit.Failed())
        {
            LogBreakerOpened(logger, circuit.Threshold, circuit.OpenFor.TotalSeconds);
        }

        if (Interlocked.Exchange(ref _outageReported, 1) == 0)
        {
            await incidents.RecordAsync(
                new AppError(CoreEvents.DriveUnavailable, ErrorLevel.Error, error.Detail),
                new IncidentContext(file.ModuleCode, CorrelationId: context.CorrelationId, ObjectId: file.ObjectId),
                CancellationToken.None);
        }

        if (context.Attempt >= JobRetries.MaximumAttempts)
        {
            await store.MarkFailedAsync(file.Id, CancellationToken.None);
        }

        LogFailed(logger, file.Id, context.Attempt, error.Code, error.Detail);
        throw new InvalidOperationException(error.Detail);
    }

    private void Recovered()
    {
        breakers.For(Dependencies.Drive).Succeeded();
        if (Interlocked.Exchange(ref _outageReported, 0) == 1)
        {
            LogRecovered(logger);
        }
    }

    /// <summary>A slot of the platform's gate, however long it takes: the file was accepted, so the job waits rather than fails.</summary>
    private async Task<IDisposable> AcquireAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            if (await gate.TryAcquireAsync(ModuleCodes.Core, HeavyOpCallers.Platform, cancellationToken) is { } slot)
            {
                return slot;
            }

            await Task.Delay(GateRetryDelay, cancellationToken);
        }
    }

    internal sealed record UploadPayload(long FileId, bool Rename);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Upload job #{JobId}: file #{FileId} does not exist any more")]
    private static partial void LogGone(ILogger logger, long fileId, long jobId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Drive:RootFolderId is empty — files stay in the buffer until it is set")]
    private static partial void LogDriveOff(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "File #{FileId} → Drive as \"{Name}\" ({Bytes} bytes, attempt {Attempt})")]
    private static partial void LogUploaded(ILogger logger, long fileId, string name, long bytes, int attempt);

    [LoggerMessage(Level = LogLevel.Information, Message = "File #{FileId} renamed on Drive to \"{Name}\"")]
    private static partial void LogRenamed(ILogger logger, long fileId, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "File #{FileId}: the buffer copy was gone; fetched from Telegram again through {Bot}")]
    private static partial void LogRefetched(ILogger logger, long fileId, string bot);

    [LoggerMessage(Level = LogLevel.Warning, Message = "File #{FileId}: upload attempt {Attempt} failed with {Code}: {Detail}")]
    private static partial void LogFailed(ILogger logger, long fileId, int attempt, string code, string detail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Drive failed {Threshold} times in a row; uploads wait {Seconds} s before the next try")]
    private static partial void LogBreakerOpened(ILogger logger, int threshold, double seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Drive answers again; uploads resume")]
    private static partial void LogRecovered(ILogger logger);
}
