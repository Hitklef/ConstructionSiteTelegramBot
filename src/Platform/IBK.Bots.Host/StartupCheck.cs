using System.Diagnostics;
using System.Net;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Configuration;
using IBK.Bots.Core.Data;
using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Core.Diagnostics;
using IBK.Bots.Core.MiniApp;
using IBK.Bots.Core.Modules;
using IBK.Bots.Host.Endpoints;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;
using Serilog;

namespace IBK.Bots.Host;

/// <summary>
/// <c>--check-startup</c>: run the real start sequence on a random loopback port — migrations and seeders included (plan/04) —
/// print the effective configuration with secrets masked, the bot instances (plan/03 §5) and what the database run did, prove
/// that <c>/healthz</c> answers 200 and <c>/readyz</c> reaches 200 within the budget (which since part 07 means every
/// configured bot has had one answer from Telegram), stop, and exit 0 — how the runbook (§3.1, §7) checks a configuration before anything serves.
/// </summary>
internal static class StartupCheck
{
    public const string Argument = "--check-startup";

    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan ReadinessPollInterval = TimeSpan.FromMilliseconds(250);

    public static bool IsRequested(IEnumerable<string> args) =>
        args.Contains(Argument, StringComparer.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(IReadOnlyList<string> args)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        using CancellationTokenSource budget = new(Budget);

        // Never fight a running instance for its port: the check always binds a free loopback port.
        List<string> checkArgs = [.. args.Where(a => !a.Equals(Argument, StringComparison.OrdinalIgnoreCase)), "--urls", "http://127.0.0.1:0"];
        await using WebApplication app = HostApplication.Build(new HostApplicationOptions(checkArgs));
        await HostApplication.StartAsync(app, budget.Token);
        ReportConfiguration(app);

        string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault()
            ?? throw new StartupException("Kestrel started but reported no listening address.");

        using HttpClient client = new() { BaseAddress = new Uri(address), Timeout = Budget };
        HttpStatusCode health = await ProbeAsync(client, HealthEndpoints.HealthPath, budget.Token);
        HttpStatusCode ready = await ProbeUntilReadyAsync(client, budget.Token);
        await app.StopAsync(budget.Token);

        long elapsedMs = stopwatch.ElapsedMilliseconds;
        if (health == HttpStatusCode.OK && ready == HttpStatusCode.OK)
        {
            Log.Information("Startup check passed: {HealthPath:l} {HealthStatus}, {ReadyPath:l} {ReadyStatus}, {ElapsedMs} ms",
                HealthEndpoints.HealthPath, (int)health, HealthEndpoints.ReadyPath, (int)ready, elapsedMs);
            return 0;
        }

        Log.Fatal("Startup check failed: {HealthPath:l} {HealthStatus}, {ReadyPath:l} {ReadyStatus}, {ElapsedMs} ms",
            HealthEndpoints.HealthPath, (int)health, HealthEndpoints.ReadyPath, (int)ready, elapsedMs);
        return 1;
    }

    /// <summary>
    /// What an ordinary start tells the console (part 21's deployment): the version, the bots and what they carry,
    /// the Mini App and what the migration run did — the part of <see cref="ReportConfiguration"/> an operator reads
    /// after a deploy, without the dump of every configuration value.
    /// </summary>
    public static void ReportStart(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // The first line of every start names the build — the commit the image was stamped with (IBK_REVISION), then the
        // version — so after a deployment `docker compose logs app` answers "which build runs" without a guess.
        BuildInfo build = app.Services.GetRequiredService<BuildInfo>();
        Log.Information(
            "IBK.Bots.Host {Revision:l} started ({Environment:l}), version {Version:l}",
            build.Revision, app.Environment.EnvironmentName, build.Version);
        ReportBots(app);
        ReportMiniApp(app);
        ReportDatabase(app);
    }

    /// <summary>Validation passed (the host started), so print what the process runs with — every value except the secrets.</summary>
    private static void ReportConfiguration(WebApplication app)
    {
        BuildInfo build = app.Services.GetRequiredService<BuildInfo>();
        Log.Information("IBK.Bots.Host {Revision:l} ({Environment:l}), version {Version:l}", build.Revision, app.Environment.EnvironmentName, build.Version);
        ReportBots(app);
        ReportMiniApp(app);
        ReportDatabase(app);

        Log.Information("Configuration validated; effective values (secrets masked):");
        foreach (string line in ConfigurationReport.Render(app.Configuration))
        {
            Log.Information("  {ConfigurationLine:l}", line);
        }
    }

    /// <summary>Each bot, what its configuration names and what it actually carries, and the modules nobody serves.</summary>
    private static void ReportBots(WebApplication app)
    {
        IBotInstanceCatalog bots = app.Services.GetRequiredService<IBotInstanceCatalog>();
        ModuleRegistry modules = app.Services.GetRequiredService<ModuleRegistry>();
        MainMenuComposer menu = app.Services.GetRequiredService<MainMenuComposer>();
        foreach (string name in bots.Names)
        {
            BotInstanceOptions bot = bots.Resolve(name);
            Log.Information("Bot {Name:l}: {State:l}, modules [{Modules:l}], polling {TimeoutSeconds}s, monitoring chat {MonitoringChatId}",
                name, bot.Enabled ? "enabled" : "disabled", string.Join(", ", bot.Modules), bot.Polling.TimeoutSeconds, bot.MonitoringChatId);
            if (bot.Enabled && !bot.HasMonitoringChat)
            {
                Log.Warning(
                    "  monitoring chat not configured yet ({MonitoringChatId}): nothing reaches the group until Bots:Instances:{Name:l}:MonitoringChatId " +
                    "holds the id /chatid answers in that group (deploy/runbook.md §1.2)",
                    bot.MonitoringChatId, name);
            }

            // What this bot actually carries, as opposed to what its configuration names: a module listed here but not
            // built into this binary is the difference an operator needs to see before a deployment, not after it.
            foreach (IBotModule module in menu.Exposed(name))
            {
                Log.Information("  {ModuleCode:l} ({Prefix:l}): flows [{Flows:l}], schema {Schema:l}",
                    module.Code,
                    module.CallbackPrefix,
                    string.Join(", ", modules.Flows.Where(flow => flow.ModuleCode == module.Code).Select(static flow => flow.Code)),
                    module.DbContextType is null ? "none" : module.Code);
            }

            foreach (string missing in bot.Modules.Where(code => modules.Find(code) is null))
            {
                Log.Warning("  {ModuleCode:l}: listed in configuration, not built into this binary", missing);
            }
        }

        // And the other direction, which is the one that hides: a module compiled in, migrated and registered, that
        // no bot lists serves nobody — its menu button never appears and its flows are unreachable. That is how the
        // admin panel of part 18 shipped invisible. Core is not a bot module and never appears in the list.
        foreach (IBotModule orphan in modules.All.Where(module =>
            module.Code != ModuleCodes.Core && !bots.Names.Any(name => bots.Resolve(name).Modules.Contains(module.Code, StringComparer.Ordinal))))
        {
            Log.Warning(
                "  {ModuleCode:l}: built into this binary and registered, but no bot lists it — nobody can reach it. " +
                "Add it to Bots:Instances:<bot>:Modules.",
                orphan.Code);
        }
    }

    /// <summary>
    /// The Mini App (plan/20). Worth a line of its own because the interesting state is the quiet one: with no base
    /// address the pages are all there and served on the internal port, and nothing in Telegram offers a way in — so
    /// an operator who expects buttons and sees none should be able to read why here rather than guess.
    /// </summary>
    private static void ReportMiniApp(WebApplication app)
    {
        MiniAppOptions options = app.Services.GetRequiredService<IOptionsMonitor<MiniAppOptions>>().CurrentValue;
        if (!options.Enabled)
        {
            Log.Information("Mini App: switched off; /app is not served");
            return;
        }

        MiniAppCatalog catalog = app.Services.GetRequiredService<MiniAppCatalog>();
        Log.Information(
            "Mini App: {State:l}, pages [{Pages:l}]",
            options.BaseUrl.Length == 0
                ? "served on the internal port, no way in until MiniApp:BaseUrl is set"
                : "published at " + options.BaseUrl,
            string.Join(", ", catalog.All.Select(static page => page.Route.Length == 0 ? "/" : page.Route)));
    }

    /// <summary>What the migration run did (plan/04 §5): where the database is, which migrations were applied and how long it took.</summary>
    private static void ReportDatabase(WebApplication app)
    {
        IDatabaseConnections connections = app.Services.GetRequiredService<IDatabaseConnections>();
        MigrationState migrations = app.Services.GetRequiredService<MigrationState>();
        Log.Information("Database: {Connection:l}", connections.Describe(connections.Runtime.ConnectionString));
        if (migrations.LastRun is not { } run)
        {
            return;
        }

        foreach (ContextMigrationResult context in run.Contexts)
        {
            Log.Information("  {Context:l} (schema {Schema:l}): {Applied} migration(s) applied now, {Total} in total",
                context.Name, context.Schema, context.Applied.Count, context.Total);
        }

        Log.Information("Migrations and seeders finished in {ElapsedMs} ms", (long)run.Elapsed.TotalMilliseconds);
        if (run.WaitedForLock)
        {
            Log.Information("Another process was migrating; this one waited for the advisory lock.");
        }
    }

    private static async Task<HttpStatusCode> ProbeAsync(HttpClient client, string path, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await client.GetAsync(new Uri(path, UriKind.Relative), cancellationToken);
        return response.StatusCode;
    }

    /// <summary>Polls <c>/readyz</c> until it answers 200 or the budget runs out; returns the last status seen.</summary>
    private static async Task<HttpStatusCode> ProbeUntilReadyAsync(HttpClient client, CancellationToken cancellationToken)
    {
        while (true)
        {
            HttpStatusCode ready = await ProbeAsync(client, HealthEndpoints.ReadyPath, cancellationToken);
            if (ready == HttpStatusCode.OK)
            {
                return ready;
            }

            try
            {
                await Task.Delay(ReadinessPollInterval, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return ready;
            }
        }
    }
}
