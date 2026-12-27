using System.Diagnostics;
using IBK.Bots.Testing.Database;
using Xunit.Abstractions;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// <c>--check-startup</c> and <c>--migrate-only</c> are exercised as real child processes (the Host binary is copied next
/// to the tests), exactly as the deploy runbook runs them.
/// </summary>
public sealed class StartupCheckTests(StartupCheckTests.HostProcessFixture database, ITestOutputHelper output) : IClassFixture<StartupCheckTests.HostProcessFixture>
{
    private static readonly TimeSpan ProcessBudget = TimeSpan.FromSeconds(90);

    /// <summary>
    /// The external tools are switched off here: whether a machine has Tesseract, ImageMagick and the Claude CLI is a
    /// fact about the machine, not about the start, and their absence is a true warning on a server. With them on,
    /// "a clean start warns about nothing" fails on every machine that lacks one of them.
    /// </summary>
    [DatabaseFact]
    public async Task CheckStartupExitsWithZeroWhenTheHostStartsWithoutTheBotAsync()
    {
        (int exitCode, string log) = await RunHostAsync(WithDatabase(["--check-startup", "--Bots:Instances:main:Enabled=false", .. WithoutExternalTools]));

        Assert.Equal(0, exitCode);
        Assert.Contains("Startup check passed", log, StringComparison.Ordinal);
        Assert.Contains("/readyz 200", log, StringComparison.Ordinal);
        Assert.Contains("Bot main: disabled, modules [expenses, staffing, materials, office, admin]", log, StringComparison.Ordinal);
        // parts 13, 14 and 15: every module is built into the binary — flows, prefix, schema — and every migration ran.
        Assert.Contains("expenses (ex): flows [expenses.record, expenses.fix_name, expenses.fix_date, expenses.fix_photo, expenses.answer], schema expenses", log, StringComparison.Ordinal);
        Assert.Contains("staffing (st): flows [staffing.report], schema staffing", log, StringComparison.Ordinal);
        Assert.Contains("ExpensesDbContext (schema expenses)", log, StringComparison.Ordinal);
        Assert.Contains("materials (mt): flows [materials.request, materials.request_decision, materials.delivery_correction, materials.import_sheet, materials.import_act, materials.report, materials.manual_delivery, materials.close_request, materials.request_limit], schema materials", log, StringComparison.Ordinal);
        Assert.Contains("StaffingDbContext (schema staffing)", log, StringComparison.Ordinal);
        Assert.Contains("MaterialsDbContext (schema materials)", log, StringComparison.Ordinal);

        // The office is the first module with no schema of its own: it is a viewer of other modules' rows.
        Assert.Contains("office (of): flows [office.review], schema none", log, StringComparison.Ordinal);
        Assert.Contains("admin (ad): flows [admin.panel], schema none", log, StringComparison.Ordinal);
        Assert.DoesNotContain("not built into this binary", log, StringComparison.Ordinal);

        // Part 21: the other direction. A module the binary has and no bot lists is unreachable, and the admin panel
        // shipped that way — so the summary says it, and this proves the line is absent when everything is wired.
        Assert.DoesNotContain("nobody can reach it", log, StringComparison.Ordinal);
        Assert.Contains("Storage:DataDirectory = data", log, StringComparison.Ordinal); // the effective configuration is printed…
        Assert.Contains("Bots:Instances:main:Token = (empty)", log, StringComparison.Ordinal); // …with secrets masked
        Assert.Contains("Database:App = ***", log, StringComparison.Ordinal); // …connection strings included
        // plan/04: the database is migrated before readiness and the run is reported.
        Assert.Contains($"as {IBK.Bots.Core.Data.Startup.DatabaseRoles.Runtime}", log, StringComparison.Ordinal);
        Assert.Contains("CoreDbContext (schema core)", log, StringComparison.Ordinal);
        Assert.Contains("Grants verified", log, StringComparison.Ordinal);

        // A clean start warns about nothing: every warning here is a yellow line in the monitoring group on every
        // deployment (ARCHITECTURE §5), and there was one — EF's split-query advice on the users cache — until
        // part 21's review read the log.
        Assert.DoesNotContain(" WRN] ", log, StringComparison.Ordinal);
        Assert.DoesNotContain(" ERR] ", log, StringComparison.Ordinal);
    }

    /// <summary>plan/03 §7 and plan/04: without secrets the Host exits 1 and names every missing key, the database included.</summary>
    [Fact]
    public async Task CheckStartupExitsWithOneAndNamesTheMissingSecretsAsync()
    {
        (int exitCode, string log) = await RunHostAsync(["--check-startup"]);

        Assert.Equal(1, exitCode);
        Assert.Contains("The host did not start", log, StringComparison.Ordinal);
        Assert.Contains("Bots:Instances:main:Token is empty", log, StringComparison.Ordinal);
        Assert.Contains("Bots__Instances__main__Token", log, StringComparison.Ordinal);
        Assert.Contains("Bots:Instances:main:MonitoringChatId is empty", log, StringComparison.Ordinal);
        Assert.Contains("Database:Migrations is empty", log, StringComparison.Ordinal);
        Assert.Contains("Database:App is empty", log, StringComparison.Ordinal);
        Assert.Contains("Database:ReportsReadOnly is empty", log, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckStartupExitsWithOneAndExplainsWhenConfigurationIsInvalidAsync()
    {
        (int exitCode, string log) = await RunHostAsync(["--check-startup", "--Bots:Instances:main:Enabled=false", "--Storage:DataDirectory="]);

        Assert.Equal(1, exitCode);
        Assert.Contains("The host did not start", log, StringComparison.Ordinal);
        Assert.Contains("Storage:DataDirectory", log, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", log, StringComparison.Ordinal); // no stack trace for a configuration problem
    }

    /// <summary>plan/04 §5: an unreachable database is not a crash — one sentence and exit code 2, so compose can restart.</summary>
    [Fact]
    public async Task AnUnreachableDatabaseExitsWithTwoAndOneSentenceAsync()
    {
        (int exitCode, string log) = await RunHostAsync([
            "--check-startup",
            "--Bots:Instances:main:Enabled=false",
            "--Database:Migrations=Host=127.0.0.1;Port=1;Database=ibk_bots;Username=ibk_owner;Password=none;Timeout=2",
            "--Database:App=Host=127.0.0.1;Port=1;Database=ibk_bots;Username=ibk_runtime;Password=none;Timeout=2",
            "--Database:ReportsReadOnly=Host=127.0.0.1;Port=1;Database=ibk_bots;Username=ibk_reports_ro;Password=none;Timeout=2",
        ]);

        Assert.Equal(2, exitCode);
        Assert.Contains("Cannot connect to PostgreSQL", log, StringComparison.Ordinal);
        Assert.Contains("Database:Migrations", log, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", log, StringComparison.Ordinal);
    }

    /// <summary>
    /// plan/04 §7 (A02): a second process started while another one migrates waits on the advisory lock, then exits 0.
    /// The lock is let go once the child says it is waiting for it, not after a fixed pause: under the whole suite's
    /// load a child once took longer than the three seconds this test used to allow just to get that far, found the
    /// lock already free, and the test failed although the waiting itself was never wrong (2026-09-28).
    /// </summary>
    [DatabaseFact]
    public async Task MigrateOnlyWaitsForTheAdvisoryLockAndThenFindsNothingPendingAsync()
    {
        const string waiting = "Another process holds the migration lock";
        await using Npgsql.NpgsqlDataSource owner = Npgsql.NpgsqlDataSource.Create(database.Database.Migrations);
        await using Npgsql.NpgsqlConnection holder = await owner.OpenConnectionAsync();
        await using (Npgsql.NpgsqlCommand hold = new($"SELECT pg_advisory_lock(hashtext('{IBK.Bots.Core.Data.Startup.DatabaseMigrator.LockName}'))", holder))
        {
            await hold.ExecuteNonQueryAsync();
        }

        using Process process = Process.Start(StartInfo(WithDatabase("--migrate-only", "--Bots:Instances:main:Enabled=false"), "Development"))
            ?? throw new InvalidOperationException("The host process did not start.");
        System.Text.StringBuilder log = new();
        TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void Read(object sender, DataReceivedEventArgs line)
        {
            if (line.Data is null)
            {
                return;
            }

            lock (log)
            {
                log.AppendLine(line.Data);
            }

            if (line.Data.Contains(waiting, StringComparison.Ordinal))
            {
                asked.TrySetResult();
            }
        }

        process.OutputDataReceived += Read;
        process.ErrorDataReceived += Read;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            // Either it says it waits, or it ends without waiting — which is the failure this test exists to catch.
            await Task.WhenAny(asked.Task, process.WaitForExitAsync()).WaitAsync(ProcessBudget);
            Assert.True(asked.Task.IsCompleted, "--migrate-only did not wait for the advisory lock.");
            await Task.Delay(TimeSpan.FromSeconds(1));
            Assert.False(process.HasExited, "--migrate-only did not keep waiting while the lock was held.");

            await using (Npgsql.NpgsqlCommand release = new($"SELECT pg_advisory_unlock(hashtext('{IBK.Bots.Core.Data.Startup.DatabaseMigrator.LockName}'))", holder))
            {
                await release.ExecuteNonQueryAsync();
            }

            using CancellationTokenSource timeout = new(ProcessBudget);
            await process.WaitForExitAsync(timeout.Token);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }

        string text;
        lock (log)
        {
            text = log.ToString();
        }

        output.WriteLine(text);
        Assert.Equal(0, process.ExitCode);
        Assert.Contains("nothing pending", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// Production's console is quiet by design, and it still carries the Host's own lines: an update migrates with
    /// <c>--migrate-only</c> in a Production container (runbook §5), and whoever runs it reads there what was applied.
    /// Until part 21's deployment the console let errors only through.
    /// The same run proves the other end of the process: its last lines reach <c>core.app_log</c> as well, where
    /// until then the last batch of every run was lost to a disposed id allocator and said so on the console.
    /// </summary>
    [DatabaseFact]
    public async Task InProductionTheConsoleStillCarriesTheHostsOwnReportAsync()
    {
        const string finished = "Migrate-only finished: ";
        long before = await CountLogRowsAsync(finished);

        (int exitCode, string log) = await RunHostAsync(WithDatabase(["--migrate-only", "--Bots:Instances:main:Enabled=false"]), environment: "Production");

        Assert.Equal(0, exitCode);
        Assert.Contains(finished, log, StringComparison.Ordinal); // "nothing pending" or "N applied", by the order the tests run in
        Assert.Contains("\"@t\"", log, StringComparison.Ordinal); // compact JSON, as Production writes it
        Assert.DoesNotContain("Command execution completed", log, StringComparison.Ordinal); // and not what ILogger writes

        Assert.DoesNotContain("the last log batch", log, StringComparison.Ordinal);
        Assert.Equal(before + 1, await CountLogRowsAsync(finished));
    }

    /// <summary>
    /// An ordinary start says which version started and what it carries, so that after a deployment
    /// <c>docker compose logs app</c> answers the question without a guess (part 21). The process is stopped once
    /// the summary is out; the lines are what is under test, not the run.
    /// </summary>
    [DatabaseFact]
    public async Task AnOrdinaryStartSaysWhichVersionStartedAndWhatItCarriesAsync()
    {
        string log = await RunUntilAsync(
            WithDatabase(["--urls", "http://127.0.0.1:0", "--Bots:Instances:main:Enabled=false", .. WithoutExternalTools]),
            "Migrations and seeders finished",
            new Dictionary<string, string>(StringComparer.Ordinal) { ["IBK_VERSION"] = "1.0.99", ["IBK_REVISION"] = "0123abc" });

        // An image carries the version and the commit it was stamped with (Dockerfile); a build without stamps says "local".
        Assert.Contains("IBK.Bots.Host 0123abc started (Development), version 1.0.99", log, StringComparison.Ordinal);
        Assert.Contains("Bot main: disabled, modules [expenses, staffing, materials, office, admin]", log, StringComparison.Ordinal);
        Assert.Contains("admin (ad): flows [admin.panel], schema none", log, StringComparison.Ordinal);
        Assert.DoesNotContain("Configuration validated", log, StringComparison.Ordinal); // the full dump is --check-startup's
    }

    /// <summary>The three external tools, switched off: nothing on this machine is started and nothing is missing.</summary>
    private static readonly string[] WithoutExternalTools = ["--Ai:ExecutablePath=", "--Ai:Vision:TesseractPath=", "--Ai:Vision:ImageMagickPath="];

    private string[] WithDatabase(params string[] args) => [.. args, .. database.CommandLineArguments()];

    /// <summary>How many rows of <c>core.app_log</c> start with <paramref name="prefix"/>; none before the first migration made the table.</summary>
    private async Task<long> CountLogRowsAsync(string prefix)
    {
        await using Npgsql.NpgsqlDataSource owner = Npgsql.NpgsqlDataSource.Create(database.Database.Migrations);
        await using Npgsql.NpgsqlCommand exists = owner.CreateCommand("SELECT to_regclass('core.app_log') IS NOT NULL");
        if (await exists.ExecuteScalarAsync() is not true)
        {
            return 0;
        }

        await using Npgsql.NpgsqlCommand count = owner.CreateCommand("SELECT count(*) FROM core.app_log WHERE starts_with(message, $1)");
        count.Parameters.Add(new Npgsql.NpgsqlParameter { Value = prefix });
        return (long)(await count.ExecuteScalarAsync())!;
    }

    /// <summary>
    /// Runs the Host, with the image's <paramref name="stamps"/> in its environment, until a line containing
    /// <paramref name="until"/> is written, then stops it and returns what it wrote.
    /// </summary>
    private async Task<string> RunUntilAsync(string[] args, string until, IReadOnlyDictionary<string, string> stamps)
    {
        ProcessStartInfo start = StartInfo(args, "Development");
        foreach ((string name, string value) in stamps)
        {
            start.Environment[name] = value;
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("The host process did not start.");
        System.Text.StringBuilder log = new();
        TaskCompletionSource seen = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void Read(object sender, DataReceivedEventArgs line)
        {
            if (line.Data is null)
            {
                return;
            }

            lock (log)
            {
                log.AppendLine(line.Data);
            }

            if (line.Data.Contains(until, StringComparison.Ordinal))
            {
                seen.TrySetResult();
            }
        }

        // Both streams are drained: a full stderr pipe would stall the Host before it reaches the line.
        process.OutputDataReceived += Read;
        process.ErrorDataReceived += Read;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await seen.Task.WaitAsync(ProcessBudget);
        }
        finally
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }

        string text;
        lock (log)
        {
            text = log.ToString();
        }

        output.WriteLine(text);
        return text;
    }

    private static ProcessStartInfo StartInfo(string[] args, string environment)
    {
        ProcessStartInfo start = new(DotNetHost())
        {
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "IBK.Bots.Host.dll"));
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        // The child reads its configuration from the environment as the server does, so the runner's own must not
        // reach it: where Database__* is set, "names the missing secrets" would find the database not missing.
        // Every Section__Key variable goes.
        foreach (string key in start.Environment.Keys.Where(static key => key.Contains("__", StringComparison.Ordinal)).ToList())
        {
            start.Environment.Remove(key);
        }

        start.Environment["ASPNETCORE_ENVIRONMENT"] = environment;
        return start;
    }

    private async Task<(int ExitCode, string Log)> RunHostAsync(string[] args, string environment = "Development")
    {
        using Process process = Process.Start(StartInfo(args, environment)) ?? throw new InvalidOperationException("The host process did not start.");
        using CancellationTokenSource timeout = new(ProcessBudget);
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        Task<string> stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        string log = await stdout + await stderr;
        output.WriteLine(log);
        return (process.ExitCode, log);
    }

    /// <summary>The muxer that runs this test host, or <c>dotnet</c> from PATH.</summary>
    private static string DotNetHost() =>
        Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } hostPath && File.Exists(hostPath)
            ? hostPath
            : "dotnet";

    /// <summary>A database the child processes of this class share.</summary>
    public sealed class HostProcessFixture : PostgresDatabaseFixture;
}
