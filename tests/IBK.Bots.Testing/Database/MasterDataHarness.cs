using System.Collections.Concurrent;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Approvals;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Data;
using IBK.Bots.Core.Data.Approvals;
using IBK.Bots.Core.Data.DependencyInjection;
using IBK.Bots.Core.Data.Dispatch;
using IBK.Bots.Core.Data.Jobs;
using IBK.Bots.Core.Data.Logging;
using IBK.Bots.Core.Data.Reminders;
using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Core.DependencyInjection;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Incidents;
using IBK.Bots.Core.Jobs;
using IBK.Bots.Core.Logging;
using IBK.Bots.Core.MasterData;
using IBK.Bots.Core.Modules;
using IBK.Bots.Core.Notifications;
using IBK.Bots.Core.Reminders;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using Serilog;
using Serilog.Core;
using PlatformTexts = IBK.Bots.Core.Localization.Texts;

namespace IBK.Bots.Testing.Database;

/// <summary>
/// One migrated test database plus the whole master-data graph as the Host registers it
/// (<see cref="CoreServiceCollectionExtensions.AddBotsCore"/>): caches, directories, administration services, seeders.
/// The refresher is not started — a test that wants the <c>LISTEN/NOTIFY</c> path starts it itself, so the other tests
/// observe exactly the reloads their own calls cause.
/// </summary>
public sealed class MasterDataHarness : IAsyncDisposable
{
    /// <summary>
    /// The test doubles' own keys — <see cref="ClarifyingFlow"/>, <see cref="ProbeModule"/>, the derived keys of
    /// <see cref="DemoFlow"/> — are translated to themselves by design, so they are the one thing a missing text
    /// may legitimately be.
    /// </summary>
    private static readonly string[] TestDoubleKeyPrefixes = ["clarify.", "probe.", "expenses.demo."];

    private readonly PostgresTestServer.TestDatabase _database;
    private readonly Setup _setup;
    private readonly ConcurrentDictionary<string, byte> _missingTexts = new(StringComparer.Ordinal);
    private ServiceProvider _provider = null!;
    private Logger? _logger;

    private MasterDataHarness(PostgresTestServer.TestDatabase database, Setup setup)
    {
        _database = database;
        _setup = setup;
        Clock = setup.Clock;
        Transports = setup.Bots.ToDictionary(
            static instance => instance.Name,
            static instance => new FakeTelegramTransport(instance.Name),
            StringComparer.Ordinal);
    }

    public IServiceProvider Services => _provider;

    public MasterDataCache Cache => _provider.GetRequiredService<MasterDataCache>();

    public SettingsCache Settings => _provider.GetRequiredService<SettingsCache>();

    /// <summary>The cache seen as the two directories; <c>All</c> and <c>FindById</c> exist on both, so tests say which.</summary>
    public IUserDirectory UserDirectory => Cache;

    public IObjectDirectory ObjectDirectory => Cache;

    public IUserAdministration Users => _provider.GetRequiredService<IUserAdministration>();

    public IObjectAdministration Objects => _provider.GetRequiredService<IObjectAdministration>();

    public ISettingsAdministration SettingsAdministration => _provider.GetRequiredService<ISettingsAdministration>();

    public IAudit Audit => _provider.GetRequiredService<IAudit>();

    public MigrationState MigrationState => _provider.GetRequiredService<MigrationState>();

    /// <summary>The log table (part 06): the writer, the id blocks and the partition maintenance.</summary>
    public AppLogStore Logs => _provider.GetRequiredService<AppLogStore>();

    public AppLogIds LogIds => _provider.GetRequiredService<AppLogIds>();

    public IIncidentService Incidents => _provider.GetRequiredService<IIncidentService>();

    public IEventCatalog Catalogue => _provider.GetRequiredService<IEventCatalog>();

    public ITexts Texts => _provider.GetRequiredService<ITexts>();

    /// <summary>
    /// What the monitoring group was told; the real sender is replaced so no test needs a bot token. It outlives a
    /// <see cref="RestartAsync"/>, because a restarted process does not un-send what it already sent.
    /// </summary>
    public RecordingMonitoringGroup Monitoring { get; } = new();

    /// <summary>The clock the platform services read, when the test asked for one it can move.</summary>
    public ControllableClock? Clock { get; }

    /// <summary>The database sink, when the test asked for one; everything the platform logs then lands in app_log.</summary>
    public PostgresBatchSink? Sink { get; private set; }

    /// <summary>One fake Telegram per configured bot (part 07); they survive a restart, because Telegram does.</summary>
    public IReadOnlyDictionary<string, FakeTelegramTransport> Transports { get; }

    /// <summary>The fake Telegram of the first configured bot — what a single-bot test means by "Telegram".</summary>
    public FakeTelegramTransport? Transport => Transports.Values.FirstOrDefault();

    /// <summary>The registry of part 09: every module this Host carries.</summary>
    public ModuleRegistry Modules => _provider.GetRequiredService<ModuleRegistry>();

    public MainMenuComposer Menu => _provider.GetRequiredService<MainMenuComposer>();

    public Dispatcher Dispatcher => _provider.GetRequiredService<Dispatcher>();

    public BotRegistry Bots => _provider.GetRequiredService<BotRegistry>();

    public UpdateStore Updates => _provider.GetRequiredService<UpdateStore>();

    public NotificationStore Outbox => _provider.GetRequiredService<NotificationStore>();

    public INotifications Notifications => _provider.GetRequiredService<INotifications>();

    public NotificationsWorker Worker => _provider.GetRequiredService<NotificationsWorker>();

    public IBotSender Sender => _provider.GetRequiredService<IBotSender>();

    public IHeavyOpGate HeavyOps => _provider.GetRequiredService<IHeavyOpGate>();

    /// <summary>The conversation engine (part 08): the platform's one update handler.</summary>
    public ConversationEngine Engine => _provider.GetRequiredService<ConversationEngine>();

    public DraftStore Drafts => _provider.GetRequiredService<DraftStore>();

    /// <summary>The idle sweeper, as the scheduler sees it — one of the job handlers, not a service of its own.</summary>
    public IdleSweeper Sweeper => _provider.GetServices<IJobHandler>().OfType<IdleSweeper>().Single();

    /// <summary>The queue itself (part 10): what a test enqueues into, claims from and reads the history of.</summary>
    public JobStore JobStore => _provider.GetRequiredService<JobStore>();

    public IJobs Jobs => _provider.GetRequiredService<IJobs>();

    /// <summary>The loop, not started; a test calls <c>RunDueAsync</c> so it does not wait for a tick.</summary>
    public SchedulerWorker Scheduler => _provider.GetRequiredService<SchedulerWorker>();

    public RecurringJobs Recurring => _provider.GetRequiredService<RecurringJobs>();

    /// <summary>The reminder tables, for the assertions a rule's public API does not expose.</summary>
    public ReminderStore ReminderStore => _provider.GetRequiredService<ReminderStore>();

    public IReminderRules Reminders => _provider.GetRequiredService<IReminderRules>();

    public ReminderEvaluator ReminderEvaluator => _provider.GetServices<IJobHandler>().OfType<ReminderEvaluator>().Single();

    /// <summary>The approval queue (part 25) and the pieces a test drives directly.</summary>
    public IApprovals Approvals => _provider.GetRequiredService<IApprovals>();

    public ApprovalStore ApprovalStore => _provider.GetRequiredService<ApprovalStore>();

    public ApprovalNotifier ApprovalNotifier => _provider.GetRequiredService<ApprovalNotifier>();

    public StaleApprovalsJob StaleApprovals => _provider.GetServices<IJobHandler>().OfType<StaleApprovalsJob>().Single();

    /// <summary>Telling people what became of what they sent (part 23).</summary>
    public INotifyUser Notify => _provider.GetRequiredService<INotifyUser>();

    public IFlowResults Results => _provider.GetRequiredService<IFlowResults>();

    public IServiceState ServiceState => _provider.GetRequiredService<IServiceState>();

    public ProgressNoticeJob ProgressNotice => _provider.GetServices<IJobHandler>().OfType<ProgressNoticeJob>().Single();

    public DailySummaryJob DailySummary => _provider.GetServices<IJobHandler>().OfType<DailySummaryJob>().Single();

    /// <summary>A migrated, seeded database with both caches loaded — the state a started Host is in.</summary>
    /// <param name="purpose">Names the test database, so a failure says which test left it behind.</param>
    /// <param name="seed">Configures <c>Seed:FirstAdmin</c> before the seeders run.</param>
    /// <param name="clock">A clock the test can move; the platform services use it instead of the system clock.</param>
    /// <param name="logToDatabase">
    /// Wires Serilog with the real database sink, so what the platform logs can be read back out of
    /// <c>core.app_log</c> — the only way to test an incident end to end.
    /// </param>
    /// <param name="bot">
    /// Gives the harness a bot instance served by a <see cref="FakeTelegramTransport"/>, so the dispatcher and the
    /// outbox can be exercised end to end without a token (part 07). The bot is seeded into <c>core.bots</c>.
    /// </param>
    /// <param name="handler">The update handler the dispatcher delivers to; without one it only records and answers.</param>
    /// <param name="tuning">Shortened timings, so a test does not wait real seconds for the outbox or an album.</param>
    /// <param name="callbacks">The callback handlers the router should know about (UI_KIT §3).</param>
    /// <param name="modules">
    /// The modules this Host carries (part 09). Each contributes its flows, buttons and schema through the ordinary
    /// registration; a bot with no modules still has a menu, Help and onboarding.
    /// </param>
    /// <param name="jobs">
    /// Job handlers of the test's own, beside the platform's (part 10). They are registered before
    /// <c>AddBotsCore</c>, so a test can give the scheduler something that fails, or something slow.
    /// </param>
    /// <param name="bots">
    /// Several bot instances and the modules each exposes, for the tests about one Host serving two bots. When it is
    /// omitted and <paramref name="bot"/> is given, that one bot exposes every registered module.
    /// </param>
    /// <param name="services">
    /// The test's own registrations — a fake AI runtime, the AI module (part 11) — made before <c>AddBotsCore</c>, whose
    /// registrations are TryAdd and therefore yield to them.
    /// </param>
    public static async Task<MasterDataHarness> CreateAsync(
        string purpose,
        Action<SeedOptions>? seed = null,
        ControllableClock? clock = null,
        bool logToDatabase = false,
        string? bot = null,
        IUpdateHandler? handler = null,
        DispatchTuning? tuning = null,
        IReadOnlyList<ICallbackHandler>? callbacks = null,
        IReadOnlyList<IBotModule>? modules = null,
        IReadOnlyList<TestBot>? bots = null,
        IReadOnlyList<IJobHandler>? jobs = null,
        Action<IServiceCollection>? services = null)
    {
        IReadOnlyList<IBotModule> registered = modules ?? [];
        IReadOnlyList<TestBot> instances = bots
            ?? (bot is null ? [] : [new TestBot(bot, [.. registered.Select(static module => module.Code)])]);

        PostgresTestServer.TestDatabase database = await PostgresTestServer.CreateDatabaseAsync(purpose);
        MasterDataHarness harness = new(
            database,
            new Setup(seed, clock, logToDatabase, bot, handler, tuning, callbacks ?? [], registered, instances, jobs ?? [], services));
        await harness.StartAsync();
        return harness;
    }

    /// <summary>
    /// Everything in memory is thrown away and built again on the same database — a deployment, or a process that was
    /// killed. Telegram and the clock survive it, because neither of them restarts when the bot does; the caches, the
    /// draft store and every other singleton do not, so what the test sees afterwards came out of the tables.
    /// </summary>
    public async Task RestartAsync()
    {
        await ShutdownAsync();
        await StartAsync();
    }

    /// <summary>Builds the container the Host would build, migrates and loads it.</summary>
    private async Task StartAsync()
    {
        ServiceCollection services = new();
        SerilogFactory factory = new();
        services.AddLogging(builder => builder.AddProvider(factory));
        // Registered before AddBotsCore, whose registrations are TryAdd: the platform then uses these instead.
        services.AddSingleton<IMonitoringGroup>(Monitoring);
        if (Clock is not null)
        {
            services.AddSingleton<IClock>(Clock);
        }

        services.Configure<DatabaseOptions>(options =>
        {
            options.Migrations = _database.Migrations;
            options.App = _database.App;
            options.ReportsReadOnly = _database.ReportsReadOnly;
        });
        services.Configure<SeedOptions>(options => _setup.Seed?.Invoke(options));
        services.AddSingleton<IBotInstanceCatalog>(new TestBotCatalog(_setup.Bots));
        if (Transports.Count > 0)
        {
            services.AddSingleton<ITelegramTransports>(new FakeTelegramTransports([.. Transports.Values]));
        }

        if (_setup.Handler is not null)
        {
            services.AddSingleton(_setup.Handler);
        }

        if (_setup.Tuning is not null)
        {
            services.AddSingleton(_setup.Tuning);
        }

        foreach (ICallbackHandler callback in _setup.Callbacks)
        {
            services.AddSingleton(callback);
        }

        foreach (IJobHandler job in _setup.Jobs)
        {
            services.AddSingleton(job);
        }

        // A test's own registrations — a fake AI runtime, the AI module itself — go in before the platform, whose
        // registrations are TryAdd and therefore yield to them.
        _setup.Services?.Invoke(services);

        // The platform's texts, with every miss remembered: a key nobody wrote a sentence for fails the test at
        // disposal (see DisposeAsync). The Host logs the same miss; a test cannot be expected to read its log.
        PlatformTexts texts = PlatformTexts.CreateDefault();
        texts.Missing = key => _missingTexts.TryAdd(key, 0);
        services.TryAddSingleton<ITexts>(texts);

        services.AddBotsCore();
        IConfiguration configuration = new ConfigurationBuilder().Build();
        foreach (IBotModule module in _setup.Modules)
        {
            services.AddBotModule(module, configuration);
        }

        _provider = services.BuildServiceProvider();
        if (_setup.LogToDatabase)
        {
            Sink = new PostgresBatchSink(_provider);
            _logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(Sink).CreateLogger();
            factory.AddSerilog(_logger);
        }

        // What a composition root does once it has modules. A harness built without any is not one — the dispatcher
        // and outbox tests register a lone callback handler on purpose, and activation would rightly ask which module
        // it belongs to.
        if (_setup.Modules.Count > 0)
        {
            _provider.ActivateModules();
        }
        await _provider.GetRequiredService<DatabaseMigrator>().RunAsync(CancellationToken.None);
        await ReloadAsync();
        if (_setup.Bots.Count > 0)
        {
            await Bots.LoadAsync(CancellationToken.None);
        }
    }

    private async Task ShutdownAsync()
    {
        if (Sink is not null)
        {
            await Sink.DisposeAsync();
            Sink = null;
        }

        _logger?.Dispose();
        _logger = null;
        await _provider.DisposeAsync();
    }

    /// <summary>What the test asked for, kept so that a restart builds the same platform again.</summary>
    private sealed record Setup(
        Action<SeedOptions>? Seed,
        ControllableClock? Clock,
        bool LogToDatabase,
        string? Bot,
        IUpdateHandler? Handler,
        DispatchTuning? Tuning,
        IReadOnlyList<ICallbackHandler> Callbacks,
        IReadOnlyList<IBotModule> Modules,
        IReadOnlyList<TestBot> Bots,
        IReadOnlyList<IJobHandler> Jobs,
        Action<IServiceCollection>? Services);

    public async Task ReloadAsync()
    {
        await Cache.ReloadAsync(CancellationToken.None);
        await Settings.ReloadAsync(CancellationToken.None);
    }

    /// <summary>
    /// The owner connection string itself — what a test hands to something that starts a process rather than opening
    /// a connection (<c>pg_dump</c>, <c>pg_restore</c>: part 21's backups).
    /// </summary>
    public string OwnerConnectionString => _database.Migrations;

    /// <summary>A connection as <c>ibk_owner</c>: what a person with psql does, and the only way business rows are removed.</summary>
    public async Task<NpgsqlConnection> OpenOwnerAsync()
    {
        NpgsqlConnection connection = new(_database.Migrations);
        await connection.OpenAsync(CancellationToken.None);
        return connection;
    }

    /// <summary>
    /// A connection as <c>ibk_reports_ro</c> (part 19): read-only by the server's own setting, with the report
    /// timeout. It is how a report is run, and the only way to prove that one cannot write.
    /// </summary>
    public async Task<NpgsqlConnection> OpenReportsAsync()
    {
        NpgsqlConnection connection = new(_database.ReportsReadOnly);
        await connection.OpenAsync(CancellationToken.None);
        return connection;
    }

    /// <summary>A superuser connection: what the server operator can do — kill a session, read every one of them.</summary>
    public async Task<NpgsqlConnection> OpenSuperuserAsync()
    {
        NpgsqlConnection connection = new(_database.Superuser);
        await connection.OpenAsync(CancellationToken.None);
        return connection;
    }

    public CoreDbContext CreateOwnerContext() =>
        CoreDataServiceCollectionExtensions.CreateOn<CoreDbContext>(
            _provider,
            _provider.GetRequiredService<IDatabaseConnections>().CreateOwner());

    /// <summary>
    /// Tears the platform down — and then fails the test if it ever showed somebody a text key instead of a text.
    /// <see cref="PlatformTexts.Resolve"/> answers a key nobody translated with the key itself, so a screen built on a missing
    /// key still renders, a test's <c>bot.Text(key)</c> returns the same key, and the two match: part 21's review found
    /// 25 such keys — the office's «Поставка вручну» button and every screen behind it — that a passing end-to-end
    /// test had walked through. Checking here, after the assertions, keeps the failure message about the keys.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await ShutdownAsync();
        await _database.DisposeAsync();

        string[] missing =
        [
            .. _missingTexts.Keys
                .Where(static key => !TestDoubleKeyPrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal)))
                .Order(StringComparer.Ordinal),
        ];
        if (missing.Length > 0)
        {
            throw new InvalidOperationException(
                $"The platform was asked for {missing.Length} text key(s) no resource file defines, and showed the person the key itself: "
                + string.Join(", ", missing)
                + ". Add them to the owning module's .resx (neutral, en and ru).");
        }
    }

    /// <summary>Remembers what would have been sent to the monitoring group, so a test can read it back.</summary>
    public sealed class RecordingMonitoringGroup : IMonitoringGroup
    {
        private readonly List<MonitoringMessage> _messages = [];
        private readonly List<string> _lines = [];
        private readonly Lock _gate = new();

        public IReadOnlyList<MonitoringMessage> Messages
        {
            get
            {
                lock (_gate)
                {
                    return [.. _messages];
                }
            }
        }

        /// <summary>The plain lines (the daily digest and other notes).</summary>
        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (_gate)
                {
                    return [.. _lines];
                }
            }
        }

        public Task PostAsync(MonitoringMessage message, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                _messages.Add(message);
            }

            return Task.CompletedTask;
        }

        public Task PostAsync(string text, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                _lines.Add(text);
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// A logger provider that is empty until the sink exists: the sink needs the container, and the container needs a
    /// logging provider, so one of them has to be handed over late.
    /// </summary>
    private sealed class SerilogFactory : ILoggerProvider
    {
        private Serilog.Extensions.Logging.SerilogLoggerProvider? _inner;

        public void AddSerilog(Logger logger) => _inner = new Serilog.Extensions.Logging.SerilogLoggerProvider(logger);

        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) =>
            _inner?.CreateLogger(categoryName) ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public void Dispose() => _inner?.Dispose();
    }

    /// <summary>The configured bots, so the registry seeder writes their rows and the dispatcher has ids to use.</summary>
    private sealed class TestBotCatalog(IReadOnlyList<TestBot> bots) : IBotInstanceCatalog
    {
        private readonly Dictionary<string, BotInstanceOptions> _options = bots.ToDictionary(
            static bot => bot.Name,
            static bot => new BotInstanceOptions { Enabled = true, Token = "0:test", Modules = [.. bot.Modules] },
            StringComparer.Ordinal);

        public IReadOnlyList<string> Names => [.. _options.Keys];

        public BotInstanceOptions Resolve(string name) =>
            _options.TryGetValue(name, out BotInstanceOptions? options) ? options : throw new KeyNotFoundException(name);
    }
}
