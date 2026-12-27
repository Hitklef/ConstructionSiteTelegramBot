using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Backups;
using IBK.Bots.Core.Resilience;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace IBK.Bots.Core.Tests.Backups;

/// <summary>
/// The nightly copy against a real database and a real <c>pg_dump</c> (plan/21 §4/§7). A backup is the one feature
/// whose fake is worthless: what has to be true is that the bytes this writes can be turned back into a database by
/// <c>pg_restore</c>, and only the real tools can say that. The restore drill of §7 is the last test here, run
/// against a database made for it.
/// </summary>
public sealed class BackupServiceTests
{
    /// <summary>
    /// Whether the real tools are here: they come with <c>postgresql-client-17</c>. On a machine without it
    /// these tests have nothing to prove and say so by returning — an xUnit 2 test cannot skip itself at run time.
    /// </summary>
    private static readonly bool PgDumpOnPath = OnPath("pg_dump") && OnPath("pg_restore");

    [DatabaseFact]
    public async Task ADumpIsTakenEncryptedAndTheOldOnesArePrunedAsync()
    {
        if (!PgDumpOnPath)
        {
            return; // pg_dump/pg_restore are not installed here (postgresql-client-17 has them); the drill cannot run without them.
        }

        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(ADumpIsTakenEncryptedAndTheOldOnesArePrunedAsync), clock: new ControllableClock());
        using Workspace workspace = new();
        string key = BackupArchive.NewKey();
        BackupService service = workspace.Service(harness, key, keepDays: 14);

        // Something old enough to go, and something inside the window that must stay.
        DateOnly today = DateOnly.FromDateTime(harness.Clock!.UtcNow.UtcDateTime);
        workspace.Touch(BackupNames.Encrypted(today.AddDays(-20)));
        workspace.Touch(BackupNames.Encrypted(today.AddDays(-3)));

        BackupOutcome outcome = await service.CreateAsync(CancellationToken.None);

        Assert.True(outcome.Encrypted);
        Assert.True(outcome.Bytes > 0);
        Assert.Equal(1, outcome.Pruned);
        Assert.EndsWith(BackupArchive.Extension, outcome.Path, StringComparison.Ordinal);

        // The readable dump does not survive beside its encrypted twin.
        Assert.False(File.Exists(Path.Combine(workspace.Backups, BackupNames.Dump(today))));
        Assert.False(File.Exists(Path.Combine(workspace.Backups, BackupNames.Encrypted(today.AddDays(-20)))));
        Assert.True(File.Exists(Path.Combine(workspace.Backups, BackupNames.Encrypted(today.AddDays(-3)))));
    }

    /// <summary>Without a key the copy is still taken — an unencrypted copy on the server beats no copy at all.</summary>
    [DatabaseFact]
    public async Task WithoutAKeyTheCopyIsStillTakenAndSaysSoAsync()
    {
        if (!PgDumpOnPath)
        {
            return; // pg_dump/pg_restore are not installed here (postgresql-client-17 has them); the drill cannot run without them.
        }

        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(WithoutAKeyTheCopyIsStillTakenAndSaysSoAsync), clock: new ControllableClock());
        using Workspace workspace = new();
        BackupService service = workspace.Service(harness, key: string.Empty, keepDays: 14);

        BackupOutcome outcome = await service.CreateAsync(CancellationToken.None);

        Assert.False(outcome.Encrypted);
        Assert.True(File.Exists(outcome.Path));
        Assert.DoesNotContain(BackupArchive.Extension, outcome.Path, StringComparison.Ordinal);
        Assert.Contains("БЕЗ ШИФРУВАННЯ", BackupJob.Line(outcome), StringComparison.Ordinal);
    }

    /// <summary>
    /// plan/21 §7, the drill: the encrypted copy is decrypted with the shipped command's own code and restored by
    /// <c>pg_restore</c> into a database that has never seen this data, and the rows are there afterwards. This is
    /// the assertion the whole feature exists for; everything above it is detail.
    /// </summary>
    [DatabaseFact]
    public async Task ThePlatformsOwnCopyRestoresIntoAFreshDatabaseAsync()
    {
        if (!PgDumpOnPath)
        {
            return; // pg_dump/pg_restore are not installed here (postgresql-client-17 has them); the drill cannot run without them.
        }

        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(ThePlatformsOwnCopyRestoresIntoAFreshDatabaseAsync), clock: new ControllableClock());
        await harness.Objects.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: null);
        await harness.Users.CreateAsync(
            new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman),
            actorUserId: null);

        using Workspace workspace = new();
        string key = BackupArchive.NewKey();
        BackupOutcome outcome = await workspace.Service(harness, key, keepDays: 14).CreateAsync(CancellationToken.None);

        // Decrypt with the same code the --decrypt-backup command runs on the server.
        string restored = Path.Combine(workspace.Root, "restored.dump");
        await using (FileStream input = File.OpenRead(outcome.Path))
        await using (FileStream output = File.Create(restored))
        {
            await BackupArchive.DecryptAsync(input, output, key, CancellationToken.None);
        }

        NpgsqlConnectionStringBuilder owner = new(harness.OwnerConnectionString);
        string target = "ibk_drill_" + Guid.NewGuid().ToString("N")[..8];
        await RunSqlAsync(owner, "postgres", $"CREATE DATABASE \"{target}\" OWNER \"{owner.Username}\"");
        try
        {
            ProcessResult result = await new ProcessRunner(NullLogger<ProcessRunner>.Instance).RunAsync(
                new ProcessRequest(
                    "pg_restore",
                    [
                        "--clean",
                        "--if-exists",
                        "--no-owner",
                        "--host=" + owner.Host,
                        "--port=" + owner.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        "--username=" + owner.Username,
                        "--dbname=" + target,
                        restored,
                    ],
                    TimeSpan.FromMinutes(5),
                    Environment: new Dictionary<string, string>(StringComparer.Ordinal) { ["PGPASSWORD"] = owner.Password ?? string.Empty }),
                CancellationToken.None);

            // pg_restore warns about things a --clean run cannot drop on an empty database; the rows are the verdict.
            Assert.True(result.ExitCode is 0 or 1, result.FailureDetail);
            Assert.Equal("Соняшник", await ScalarAsync(owner, target, "SELECT name FROM core.objects WHERE code = 'SON'"));
            Assert.Equal("Петро Прораб", await ScalarAsync(owner, target, "SELECT full_name FROM core.users WHERE phone = '+380501234567'"));
        }
        finally
        {
            await RunSqlAsync(owner, "postgres", $"DROP DATABASE IF EXISTS \"{target}\" WITH (FORCE)");
        }
    }

    /// <summary>
    /// Runbook §4 as written: the copy restored over the live database (<c>--clean</c>) as <c>ibk_owner</c>, and the
    /// platform started on it again, reading as the application reads. The owner is the point: restored as the
    /// superuser, every table belongs to postgres, the migrations runner may no longer touch the schema and the Host
    /// does not start ("permission denied for schema core") — which is what the runbook said to do until part 21
    /// rehearsed it on a database made the way the server makes one.
    /// </summary>
    [DatabaseFact]
    public async Task TheCopyRestoresOverTheLiveDatabaseAndThePlatformStartsOnItAsync()
    {
        if (!PgDumpOnPath)
        {
            return; // pg_dump/pg_restore are not installed here (postgresql-client-17 has them); the drill cannot run without them.
        }

        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(TheCopyRestoresOverTheLiveDatabaseAndThePlatformStartsOnItAsync), clock: new ControllableClock());
        await harness.Objects.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: null);
        using Workspace workspace = new();
        BackupOutcome outcome = await workspace.Service(harness, key: string.Empty, keepDays: 14).CreateAsync(CancellationToken.None);

        // Written after the copy, so the restore takes it away.
        await harness.Objects.CreateAsync(new NewObject("BER", "Береза"), actorUserId: null);

        NpgsqlConnectionStringBuilder owner = new(harness.OwnerConnectionString);
        ProcessResult result = await new ProcessRunner(NullLogger<ProcessRunner>.Instance).RunAsync(
            new ProcessRequest(
                "pg_restore",
                [
                    "--clean",
                    "--if-exists",
                    "--no-owner",
                    "--host=" + owner.Host,
                    "--port=" + owner.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "--username=" + owner.Username,
                    "--dbname=" + owner.Database,
                    outcome.Path,
                ],
                TimeSpan.FromMinutes(5),
                Environment: new Dictionary<string, string>(StringComparer.Ordinal) { ["PGPASSWORD"] = owner.Password ?? string.Empty }),
            CancellationToken.None);

        // Over a live database --clean cannot drop the day partitions' inherited keys and says so (exit code 1); the
        // tables go with their parent and come back from the copy. The state afterwards is the verdict.
        Assert.True(result.ExitCode is 0 or 1, result.FailureDetail);
        Assert.Equal("0", await ScalarAsync(
            owner,
            owner.Database!,
            "SELECT count(*)::text FROM pg_tables WHERE schemaname = 'core' AND tableowner <> current_user"));

        // The next start migrates, grants and loads as ever, and the application reads the copy.
        await harness.RestartAsync();
        Assert.Equal("Соняшник", harness.ObjectDirectory.FindByCode("SON")?.Name);
        Assert.Null(harness.ObjectDirectory.FindByCode("BER"));
    }

    private static async Task RunSqlAsync(NpgsqlConnectionStringBuilder builder, string database, string sql)
    {
        NpgsqlConnectionStringBuilder target = new(builder.ConnectionString) { Database = database };
        await using NpgsqlConnection connection = new(target.ConnectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = new(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string?> ScalarAsync(NpgsqlConnectionStringBuilder builder, string database, string sql)
    {
        NpgsqlConnectionStringBuilder target = new(builder.ConnectionString) { Database = database };
        await using NpgsqlConnection connection = new(target.ConnectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = new(sql, connection);
        return await command.ExecuteScalarAsync() as string;
    }

    /// <summary>A directory of its own per test, so one run's copies are never another's to prune.</summary>
    private static bool OnPath(string tool)
    {
        string name = OperatingSystem.IsWindows() ? tool + ".exe" : tool;
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(directory => File.Exists(Path.Combine(directory, name)));
    }

    private sealed class Workspace : IDisposable
    {
        public Workspace() => Directory.CreateDirectory(Backups);

        public string Root { get; } = Path.Combine(Path.GetTempPath(), "ibk-backup-tests", Guid.NewGuid().ToString("N"));

        public string Backups => Path.Combine(Root, BackupNames.Directory);

        public BackupService Service(MasterDataHarness harness, string key, int keepDays) =>
            new(
                new StaticOptions<BackupOptions>(new BackupOptions { Key = key, KeepDays = keepDays }),
                new StaticOptions<StorageOptions>(new StorageOptions { DataDirectory = Root }),
                new StaticOptions<DatabaseOptions>(new DatabaseOptions { Migrations = harness.OwnerConnectionString }),
                new ProcessRunner(NullLogger<ProcessRunner>.Instance),
                harness.Clock!,
                NullLogger<BackupService>.Instance);

        public void Touch(string name) => File.WriteAllText(Path.Combine(Backups, name), "old");

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
                // Nothing was written; nothing to tidy.
            }
        }
    }

    private sealed class StaticOptions<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
