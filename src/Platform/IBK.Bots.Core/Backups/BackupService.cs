using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace IBK.Bots.Core.Backups;

/// <summary>What one nightly run did, for the monitoring line and the tests.</summary>
/// <param name="Path">Where the copy is, encrypted when there is a key.</param>
/// <param name="Bytes">Its size on disk.</param>
/// <param name="Elapsed">How long the whole run took, dump and encryption together.</param>
/// <param name="Encrypted">Whether it is encrypted; <see langword="false"/> means <c>Backup:Key</c> is not set.</param>
/// <param name="Pruned">How many old copies left the disk in the same run.</param>
public sealed record BackupOutcome(string Path, long Bytes, TimeSpan Elapsed, bool Encrypted, int Pruned);

/// <summary>
/// The nightly copy of the database (plan/21 §4): <c>pg_dump -Fc</c> under the migrations role, encrypted with
/// <c>Backup:Key</c>, kept <c>Backup:KeepDays</c> days under <c>Storage:DataDirectory/backups</c>.
/// <para>
/// Two deliberate choices. The dump runs as <c>ibk_owner</c> and not the runtime role, because the runtime role
/// cannot read everything by design (SECURITY §2) and a backup that quietly misses a table is worse than none. And
/// the password never appears in the command line — it goes in the environment, where <c>ps</c> on a shared server
/// does not show it.
/// </para>
/// <para>
/// Without a key the dump is still taken and still pruned, and the run says so in the monitoring line. The
/// alternative — refusing to back up until somebody sets a key — trades a readable copy on the server's own disk
/// for no copy at all, which is the wrong way round for the failure this exists to survive.
/// </para>
/// </summary>
public sealed partial class BackupService(
    IOptionsMonitor<BackupOptions> backup,
    IOptionsMonitor<StorageOptions> storage,
    IOptionsMonitor<DatabaseOptions> database,
    IProcessRunner processes,
    IClock clock,
    ILogger<BackupService> logger)
{
    /// <summary>A dump has to finish inside the night, not inside a request; beyond this something is wrong.</summary>
    public static readonly TimeSpan DumpTimeout = TimeSpan.FromMinutes(30);

    /// <summary>The directory the copies live in, made on first use.</summary>
    public string Directory => System.IO.Path.Combine(storage.CurrentValue.DataDirectory, BackupNames.Directory);

    /// <summary>Takes today's copy and prunes the old ones. Throws when the dump fails — the job turns that into an incident.</summary>
    public async Task<BackupOutcome> CreateAsync(CancellationToken cancellationToken = default)
    {
        DateTimeOffset started = clock.UtcNow;
        DateOnly day = DateOnly.FromDateTime(Formats.Local(started).DateTime);
        System.IO.Directory.CreateDirectory(Directory);

        string dumpPath = System.IO.Path.Combine(Directory, BackupNames.Dump(day));
        await DumpAsync(dumpPath, cancellationToken).ConfigureAwait(false);

        string keyBase64 = backup.CurrentValue.Key;
        bool encrypt = BackupArchive.IsKeyUsable(keyBase64);
        string finalPath = dumpPath;
        if (encrypt)
        {
            finalPath = dumpPath + BackupArchive.Extension;
            await EncryptAsync(dumpPath, finalPath, keyBase64, cancellationToken).ConfigureAwait(false);

            // The plain dump goes as soon as the encrypted one is whole: a readable copy of every phone number in
            // the business is not something to leave lying beside its encrypted twin.
            File.Delete(dumpPath);
        }
        else
        {
            LogNoKey(logger);
        }

        int pruned = Prune(day);
        long bytes = new FileInfo(finalPath).Length;
        BackupOutcome outcome = new(finalPath, bytes, clock.UtcNow - started, encrypt, pruned);
        LogDone(logger, outcome.Path, bytes, (long)outcome.Elapsed.TotalMilliseconds, pruned);
        return outcome;
    }

    /// <summary>The newest copy on disk, or <see langword="null"/> when there is none — what the offsite job sends.</summary>
    public FileInfo? Newest()
    {
        DirectoryInfo directory = new(Directory);
        return directory.Exists
            ? directory.EnumerateFiles().Where(file => BackupNames.DayOf(file.Name) is not null).MaxBy(file => file.Name, StringComparer.Ordinal)
            : null;
    }

    private async Task DumpAsync(string path, CancellationToken cancellationToken)
    {
        NpgsqlConnectionStringBuilder connection = new(database.CurrentValue.Migrations);
        ProcessResult result = await processes.RunAsync(
            new ProcessRequest(
                "pg_dump",
                [
                    "--format=custom",
                    "--no-owner",
                    "--no-acl",
                    "--file=" + path,
                    "--host=" + connection.Host,
                    "--port=" + connection.Port.ToString(CultureInfo.InvariantCulture),
                    "--username=" + connection.Username,
                    connection.Database ?? string.Empty,
                ],
                DumpTimeout,
                // The password by environment, never as an argument: arguments are world-readable in `ps`.
                Environment: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["PGPASSWORD"] = connection.Password ?? string.Empty,
                }),
            cancellationToken)
            .ConfigureAwait(false);

        if (!result.Succeeded)
        {
            // A half-written dump must not be mistaken for a copy by tomorrow's prune or by a person in a hurry.
            File.Delete(path);
            throw new InvalidOperationException($"pg_dump failed: {result.FailureDetail}");
        }
    }

    private static async Task EncryptAsync(string source, string destination, string keyBase64, CancellationToken cancellationToken)
    {
        await using (FileStream input = File.OpenRead(source))
        await using (FileStream output = File.Create(destination))
        {
            await BackupArchive.EncryptAsync(input, output, keyBase64, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Copies older than <c>Backup:KeepDays</c> leave; the day comes from the name, never from the mtime.</summary>
    private int Prune(DateOnly today)
    {
        int keepDays = Math.Max(1, backup.CurrentValue.KeepDays);
        DateOnly cutoff = today.AddDays(-keepDays);
        int pruned = 0;
        foreach (FileInfo file in new DirectoryInfo(Directory).EnumerateFiles())
        {
            if (BackupNames.DayOf(file.Name) is { } day && day < cutoff)
            {
                file.Delete();
                pruned++;
            }
        }

        return pruned;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Backup {File} written: {Bytes} bytes in {ElapsedMs} ms; {Pruned} old copy(ies) removed")]
    private static partial void LogDone(ILogger logger, string file, long bytes, long elapsedMs, int pruned);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Backup:Key is not set — the copy stays on this server's disk unencrypted and is never sent off-site")]
    private static partial void LogNoKey(ILogger logger);
}
