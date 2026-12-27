using IBK.Bots.Admin.Infrastructure;
using IBK.Bots.Ai.DependencyInjection;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Configuration;
using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Core.DependencyInjection;
using IBK.Bots.Core.Jobs;
using IBK.Bots.Core.Modules;
using IBK.Bots.Expenses.Infrastructure;
using IBK.Bots.Host.Endpoints;
using IBK.Bots.Host.Logging;
using IBK.Bots.Materials.Infrastructure;
using IBK.Bots.MiniApp;
using IBK.Bots.Office.Infrastructure;
using IBK.Bots.Reporting;
using IBK.Bots.Staffing.Infrastructure;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.Options;
using Serilog;

namespace IBK.Bots.Host;

/// <summary>
/// Composition root of the process (ARCHITECTURE §2). Builds and starts the <see cref="WebApplication"/>
/// exactly the same way for <c>dotnet run</c>, <c>--check-startup</c>, <c>--migrate-only</c> and the tests.
/// </summary>
internal static class HostApplication
{
    public static WebApplication Build(HostApplicationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = [.. options.Args],
            ContentRootPath = AppContext.BaseDirectory,
        });

        AddLocalSettings(builder.Configuration, builder.Environment.EnvironmentName);
        if (options.ConfigurationOverrides.Count > 0)
        {
            builder.Configuration.AddInMemoryCollection(options.ConfigurationOverrides);
        }

        builder.Services.AddSerilog((services, configuration) =>
            HostLogging.Configure(configuration, services, builder.Environment));

        // Every platform section bound and validated on start (plan/03); a missing secret names its key and stops the process.
        builder.Services.AddPlatformOptions(builder.Configuration);

        // The platform: clock, readiness, the database layer of part 04, the master data of part 05, logging (06),
        // the dispatcher and outbox (07) and the conversation engine (08).
        builder.Services.AddBotsCore();

        // The AI module (plan/11): the Claude Code runtime behind IAi, the vision pipeline behind IVision, the ai_runs
        // ledger and the ai.vision job. It is platform, not a bot module — it has no menu and no flows — so it is
        // composed here, once, and every module reaches it through the contracts alone.
        builder.Services.AddBotsAi();

        // The two report renderers (plan/19): the PDF and the spreadsheet, both written by hand in
        // IBK.Bots.Reporting. This is the only place that knows both sides — Core declares IReportRenderer and never
        // references the project, so a change to how a table is drawn cannot reach how a report is run.
        builder.Services.AddBotsReporting();
        // The Mini App's shell (plan/20): the pages come from Core and the modules, the HTTP from here.
        builder.Services.AddBotsMiniApp();

        // The modules this binary carries (plan/09). Registered by name, never scanned for: each contributes its
        // flows, buttons, texts, events and schema through AddBotModule, and which of them a given bot exposes is
        // decided by that bot's own Modules list in configuration. Expenses (13), Staffing (14) and Materials (15)
        // are the ones built so far; a test may add its own through the options.
        builder.Services.AddBotModule<ExpensesModule>(builder.Configuration);
        builder.Services.AddBotModule<StaffingModule>(builder.Configuration);
        builder.Services.AddBotModule<MaterialsModule>(builder.Configuration);
        builder.Services.AddBotModule<OfficeModule>(builder.Configuration);
        builder.Services.AddBotModule<AdminModule>(builder.Configuration);
        options.ConfigureServices?.Invoke(builder.Services);

        WebApplication app = builder.Build();
        app.MapHealthEndpoints();
        app.MapMetricsEndpoint();
        app.MapMiniApp();
        return app;
    }

    /// <summary>
    /// Start sequence (ARCHITECTURE §2): options validated → Kestrel up → <c>/healthz</c> answers → migrations and seeders
    /// under the advisory lock → the grants of the application role proved → readiness gate opened → the caches load,
    /// the workers start and the bots begin polling → <c>/readyz</c> 200 once every probe is satisfied. The gate closes again as soon as shutdown begins, so a draining process
    /// stops receiving work. Shared by the process entry, <c>--check-startup</c> and the test fixture.
    /// </summary>
    public static async Task StartAsync(WebApplication app, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Validate every ValidateOnStart option here, before the generic host does: the host would log the
        // failure with a stack trace, while a configuration problem deserves one plain sentence (HostProgram).
        app.Services.GetService<IStartupValidator>()?.Validate();

        IReadinessGate gate = app.Services.GetRequiredService<IReadinessGate>();
        app.Lifetime.ApplicationStopping.Register(static state => ((IReadinessGate)state!).MarkNotReady("shutting down"), gate);

        // Every module's texts and event codes reach the shared catalogues here, and the registry is built — which is
        // where two modules claiming one callback prefix, or a menu button that starts nothing, stops the process.
        app.Services.ActivateModules();

        // And every schedule is checked against the handlers that exist, before anything can enqueue (plan/10 §4).
        // A kind nobody serves would otherwise be a row claimed every minute, failed, retried and given up on — a
        // scheduler quietly doing nothing, which is the hardest kind of broken to notice.
        app.Services.GetRequiredService<RecurringJobs>().Verify();

        // And every AI task has its versioned prompt file (plan/11 §4) — found now, not by the first photo of the day.
        app.Services.VerifyAiTasks();

        gate.MarkNotReady("running database migrations");

        // Kestrel first: /healthz answers while the migrations run, so an orchestrator sees a live process.
        await app.StartAsync(cancellationToken);
        await MigrateAsync(app.Services, cancellationToken);

        // The gate opens here; /readyz still answers 503 until every readiness probe is happy — since part 07 that
        // includes the bots, which are not ready until Telegram has answered each of them once.
        gate.MarkReady();
    }

    /// <summary>
    /// Migrations, roles, grants and seeders, then the proof that the application role is least-privileged (SECURITY §2).
    /// Used by the start sequence and by <c>--migrate-only</c>.
    /// </summary>
    public static async Task<MigrationRunResult> MigrateAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);

        MigrationRunResult result = await services.GetRequiredService<DatabaseMigrator>().RunAsync(cancellationToken);
        await services.GetRequiredService<GrantsVerifier>().VerifyAsync(cancellationToken);
        return result;
    }

    /// <summary>
    /// <c>appsettings.{Environment}.Local.json</c> — secrets and machine-specific values, git-ignored (README, AGENT_GUIDE §2.8) —
    /// sits right after the committed <c>appsettings.{Environment}.json</c>, so environment variables and
    /// command-line arguments still win over it.
    /// </summary>
    private static void AddLocalSettings(ConfigurationManager configuration, string environmentName)
    {
        IList<IConfigurationSource> sources = configuration.Sources;
        string committed = $"appsettings.{environmentName}.json";
        int index = 0;
        for (int i = 0; i < sources.Count; i++)
        {
            if (sources[i] is JsonConfigurationSource { Path: { } path } && path.Equals(committed, StringComparison.OrdinalIgnoreCase))
            {
                index = i + 1;
            }
        }

        sources.Insert(index == 0 ? sources.Count : index, new JsonConfigurationSource
        {
            Path = $"appsettings.{environmentName}.Local.json",
            Optional = true,
            ReloadOnChange = false,
        });
    }
}
