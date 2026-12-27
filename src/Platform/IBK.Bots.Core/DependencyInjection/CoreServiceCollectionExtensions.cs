using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Approvals;
using IBK.Bots.Core.Backups;
using IBK.Bots.Core.Data.Approvals;
using IBK.Bots.Core.Data.DependencyInjection;
using IBK.Bots.Core.Data.Dispatch;
using IBK.Bots.Core.Data.Files;
using IBK.Bots.Core.Data.Jobs;
using IBK.Bots.Core.Data.MasterData;
using IBK.Bots.Core.Data.Reminders;
using IBK.Bots.Core.Data.Reports;
using IBK.Bots.Core.Data.Seeding;
using IBK.Bots.Core.Diagnostics;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Files;
using IBK.Bots.Core.Incidents;
using IBK.Bots.Core.Jobs;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Logging;
using IBK.Bots.Core.MasterData;
using IBK.Bots.Core.MiniApp;
using IBK.Bots.Core.Modules;
using IBK.Bots.Core.Notifications;
using IBK.Bots.Core.Readiness;
using IBK.Bots.Core.Reminders;
using IBK.Bots.Core.Reports;
using IBK.Bots.Core.Resilience;
using IBK.Bots.Core.Time;
using IBK.Bots.Core.Ui;
using IBK.Bots.Telegram;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using CoreConversation = IBK.Bots.Core.Conversation;

namespace IBK.Bots.Core.DependencyInjection;

/// <summary>
/// Explicit registration of the platform services (AGENT_GUIDE §2.10: no assembly scanning).
/// Every part adds its services here, in the order they depend on each other.
/// </summary>
public static class CoreServiceCollectionExtensions
{
    public static IServiceCollection AddBotsCore(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IClock, SystemClock>();
        // Which build runs (part 21): the image's stamps, read once; Help shows them and so does the first log line.
        services.TryAddSingleton(static _ => BuildInfo.FromEnvironment());
        services.TryAddSingleton<IReadinessGate, ReadinessGate>();
        // The one way the platform starts another program (SECURITY §4, part 11): Tesseract, ImageMagick, the CLI, pg_dump.
        services.TryAddSingleton<IProcessRunner, ProcessRunner>();
        // The platform does not exist without its database: connections, the core context, the migrations runner (04)
        // and the master data that lives on top of them (05) are one graph.
        services.AddCoreData();
        services.AddMasterData();
        services.AddIncidents();
        services.AddDispatch();
        services.AddModules();
        services.AddReports();
        services.AddMiniApp();
        services.AddConversation();
        services.AddJobs();
        services.AddReminders();
        services.AddApprovals();
        services.AddUserNotifications();
        services.AddFiles();
        return services;
    }

    /// <summary>
    /// Files and their way to Drive (plan/12). Registered after the notifications because the upload job reports
    /// through <see cref="IServiceState"/>, and after the jobs because it is two of them.
    /// </summary>
    public static IServiceCollection AddFiles(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<FileStore>();
        services.TryAddSingleton<ObjectStateStore>();
        services.TryAddSingleton<IDrive, DriveClient>();
        services.TryAddSingleton<FolderResolver>();
        services.TryAddSingleton<IFiles, FilesService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, FileUploadJob>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, FilesCleanupJob>());

        // The backups (part 21) live beside the files because that is what they are: the off-site copy goes to Drive
        // through the same upload job as a photo, in the folder FolderResolver already keeps for them.
        services.TryAddSingleton<BackupService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, BackupJob>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, OffsiteBackupJob>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, StorageCheckJob>());
        return services;
    }

    /// <summary>
    /// Telling people what became of what they sent (plan/23 §4). It is registered last because it sits on top of
    /// everything: the outbox carries its messages, the scheduler runs its two jobs, the engine's flows report
    /// through it, and the modules of 13-17 will raise everything it acts on.
    /// </summary>
    public static IServiceCollection AddUserNotifications(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IServiceState, ServiceState>();
        // The breakers of SECURITY §4 (part 24) sit on the service state: a dependency that keeps failing is degraded and left alone for a minute.
        services.TryAddSingleton<Breakers>();
        services.TryAddSingleton<StatusMessageRenderer>();
        services.TryAddSingleton<BlockedUsers>();

        // One object is both: a flow of part 08 reporting a result and a module of part 13 raising one take the same
        // path, which is the only way the rules can be true of both.
        services.TryAddSingleton<UserNotifier>();
        services.TryAddSingleton<IFlowResults>(static provider => provider.GetRequiredService<UserNotifier>());
        services.TryAddSingleton<INotifyUser>(static provider => provider.GetRequiredService<UserNotifier>());
        services.TryAddSingleton(static provider => new Lazy<INotifyUser>(provider.GetRequiredService<INotifyUser>));

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, ProgressNoticeJob>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, DailySummaryJob>());
        return services;
    }

    /// <summary>
    /// Approvals (plan/25 §4): one person's submission confirmed by another. Registered after the reminders because
    /// it uses everything before it — the queue is a table, the cards go through the outbox, the reason is a
    /// conversation, and the stale alert is a job.
    /// </summary>
    public static IServiceCollection AddApprovals(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ApprovalStore>();
        services.TryAddSingleton<ApprovalHandlerRegistry>();
        services.TryAddSingleton<ApprovalNotifier>();
        services.TryAddSingleton<IApprovalNotifier>(static provider => provider.GetRequiredService<ApprovalNotifier>());
        services.TryAddSingleton<IApprovals, ApprovalService>();

        // A module that both asks for approvals and handles them closes a circle around the handler registry
        // (part 15: RequestFlow → RequestService → IApprovals → the registry → RequestApprovalHandler →
        // RequestService). Nothing asks for a decision while the container is still being built, so the service
        // takes the mechanism lazily and the circle is not one — the same answer as MainMenuComposer's in part 13.
        services.TryAddSingleton(static provider => new Lazy<IApprovals>(() => provider.GetRequiredService<IApprovals>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICallbackHandler, ApprovalCallbackHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, StaleApprovalsJob>());

        // Core's own flow: the question "why?" that ❌ opens. It is never in a menu (plan/25 §4, A03).
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IFlow, ApprovalReasonFlow>());
        return services;
    }

    /// <summary>
    /// The reminders (plan/10 §4). They sit on top of everything else — the scheduler runs them, the outbox carries
    /// them, the engine is what their button opens — which is why they are registered last and why a platform with
    /// no rules written behaves exactly as if this were not here.
    /// </summary>
    public static IServiceCollection AddReminders(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ReminderStore>();
        services.TryAddSingleton<ReminderKindRegistry>();
        services.TryAddSingleton<IReminderRules, ReminderRules>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, ReminderEvaluator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICallbackHandler, ReminderCallbackHandler>());
        return services;
    }

    /// <summary>
    /// The scheduler (plan/10). It is registered after the conversation because the handlers it runs are the ones the
    /// earlier parts contributed: the retentions of 06 and 07, the idle sweep of 08, and its own purge.
    /// </summary>
    public static IServiceCollection AddJobs(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<JobStore>();
        services.TryAddSingleton<JobSignal>();
        services.TryAddSingleton<IJobs, Jobs.Jobs>();
        services.TryAddSingleton<RecurringJobs>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, JobsPurgeJob>());

        services.TryAddSingleton<SchedulerWorker>();
        services.AddSingleton<IHostedService>(static provider => provider.GetRequiredService<SchedulerWorker>());
        return services;
    }

    /// <summary>
    /// The module contract (plan/09). The registry and the menu composer exist whether or not any module is
    /// registered: a platform with no modules still has a main menu, and it is the empty one.
    /// </summary>
    public static IServiceCollection AddModules(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ModuleRegistry>();

        // The registry is built from the flows; the menu composer, which the notifier and the engine need, reaches it
        // through Lazy so that a flow may depend on the notifier without the container chasing its own tail (part 13).
        services.TryAddSingleton(static provider => new Lazy<ModuleRegistry>(() => provider.GetRequiredService<ModuleRegistry>()));
        services.TryAddSingleton<MainMenuComposer>();
        services.TryAddSingleton<ModuleOperationsRegistry>();

        // And the same again for the operations registry, for the same reason one level down: a flow that lists
        // what other modules offer (the office's queue, part 17) is itself one of the flows the registry is built
        // from. Nothing asks what is on offer while the container is being built.
        services.TryAddSingleton(static provider => new Lazy<ModuleOperationsRegistry>(() => provider.GetRequiredService<ModuleOperationsRegistry>()));
        return services;
    }

    /// <summary>
    /// The reports engine (plan/19). The catalogue is checked while the container is built, so a report that names a
    /// function outside the <c>reports</c> schema or a question the wizard cannot draw stops the process here rather
    /// than when somebody presses ▶.
    /// </summary>
    public static IServiceCollection AddReports(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Two of the registrations below cannot be expressed as TryAdd — a list of definitions and a flow resolved
        // through its own type — so the whole block is added once and the second call is a no-op.
        if (services.Any(static descriptor => descriptor.ServiceType == typeof(ReportCatalog)))
        {
            return services;
        }

        // The platform's own three reports (plan/19 §4); a module's arrive through IBotModule.Reports.
        foreach (ReportDefinition definition in CoreReports.All)
        {
            services.AddSingleton(definition);
        }

        services.TryAddSingleton<ReportCatalog>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDataSeeder, ReportRegistry>());

        services.TryAddSingleton<IReports, ReportStore>();
        services.TryAddSingleton<IReportExecutor, ReportExecutor>();
        services.TryAddSingleton<ReportCards>();
        services.TryAddSingleton<ReportService>();
        services.TryAddSingleton<ReportRenderService>();
        // Registered twice on purpose: as one of the engine's flows, and as itself, so that a module's screen can
        // offer it as an operation (the office's 📈, part 19) without knowing how to build it.
        services.TryAddSingleton<ReportsFlow>();
        services.AddSingleton<IFlow>(static provider => provider.GetRequiredService<ReportsFlow>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICallbackHandler, ReportCallbackHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, ReportRenderJob>());
        return services;
    }

    /// <summary>
    /// The Mini App's catalogue, its links and the two pages the platform itself contributes (plan/20). Nothing here
    /// is HTTP: the shell that serves these lives in <c>IBK.Bots.MiniApp</c> and the Host puts the two together, the
    /// same arrangement as the report renderers of part 19.
    /// </summary>
    public static IServiceCollection AddMiniApp(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<MiniAppCatalog>();
        services.TryAddSingleton(static provider => new Lazy<MiniAppCatalog>(provider.GetRequiredService<MiniAppCatalog>));
        services.TryAddSingleton<IMiniAppLinks, MiniAppLinks>();
        services.TryAddSingleton<MiniAppTickets>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMiniAppPageProvider, HomePage>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMiniAppPageProvider, ReportTablePage>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMiniAppPageProvider, ReportsListPage>());
        return services;
    }

    /// <summary>
    /// Logging, the event catalogue and the monitoring group (plan/06): the sinks themselves are created by the host's
    /// Serilog configuration, because Serilog owns their lifetime; everything they need is registered here.
    /// </summary>
    public static IServiceCollection AddIncidents(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ITexts>(static provider =>
        {
            Texts texts = Texts.CreateDefault();
            // A key nobody wrote a sentence for is shown to the person as it is, and a warning reaches the monitoring
            // group through the ordinary sink (ARCHITECTURE §5) — once per key per process, which is enough to be fixed.
            ILogger<Texts> logger = provider.GetRequiredService<ILogger<Texts>>();
            texts.Missing = key => TextsLog.Missing(logger, key);
            return texts;
        });
        services.TryAddSingleton<IEventCatalog>(static _ => EventCatalog.CreateDefault());
        // Serilog disposes the database sink after the container is gone; this lets the container close it first,
        // while the id allocator and the connections still work (part 21: the last batch of every process was lost).
        services.TryAddSingleton<LogDrain>();
        services.TryAddSingleton<IOperationTimer, OperationTimer>();
        services.TryAddSingleton<MonitoringAggregator>();
        services.TryAddSingleton(static provider => new MonitoringFormatter(
            provider.GetRequiredService<ITexts>(),
            provider.GetRequiredService<IUserDirectory>(),
            provider.GetRequiredService<IObjectDirectory>(),
            MonitoringFormatter.ResolveTimeZone(null)));

        services.TryAddSingleton<MonitoringGroupNotifier>();
        services.TryAddSingleton<IMonitoringGroup>(static provider => provider.GetRequiredService<MonitoringGroupNotifier>());
        services.TryAddSingleton<IIncidentService, IncidentService>();

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, PartitionMaintenanceJob>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, LogRetentionJob>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, DailyDigestJob>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, MonitoringFlushJob>());
        return services;
    }

    /// <summary>
    /// The transport, the dispatcher and the outbox (plan/07). The order in the file is the order they depend on each
    /// other: the transports of the configured bots, the two ways out, the limits that protect the process, the
    /// dispatcher that ties them together, and the two background services that drive it.
    /// </summary>
    public static IServiceCollection AddDispatch(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<DispatchTuning>();

        // The transport is a project of its own (ARCHITECTURE §1): it knows Telegram, and nothing else does.
        services.TryAddSingleton<TelegramClientFactory>();
        services.TryAddSingleton<TelegramTransports>();
        services.TryAddSingleton<ITelegramTransports>(static provider => provider.GetRequiredService<TelegramTransports>());

        services.TryAddSingleton<BotRegistry>();
        services.TryAddSingleton<IBotSender, BotSender>();
        services.TryAddSingleton<INotifications, NotificationsSender>();

        services.TryAddSingleton<FloodGuard>();
        services.TryAddSingleton<HandlerLimits>();
        services.TryAddSingleton<IHeavyOpGate, HeavyOpGate>();
        services.TryAddSingleton<CallbackRouter>();

        // The update handler is optional: until part 08 there may be none at all, and a platform with no handler is
        // still a platform that dedups, records and answers callbacks.
        services.TryAddSingleton(static provider => new Dispatcher(
            provider.GetService<IUpdateHandler>(),
            provider.GetRequiredService<CallbackRouter>(),
            provider.GetRequiredService<UpdateStore>(),
            provider.GetRequiredService<FloodGuard>(),
            provider.GetRequiredService<HandlerLimits>(),
            provider.GetRequiredService<BotRegistry>(),
            provider.GetRequiredService<IBotSender>(),
            provider.GetRequiredService<IIncidentService>(),
            provider.GetRequiredService<IOperationTimer>(),
            provider.GetRequiredService<IUserDirectory>(),
            provider.GetRequiredService<ITexts>(),
            provider.GetRequiredService<DispatchTuning>(),
            provider.GetRequiredService<ILoggerFactory>()));

        services.TryAddSingleton<BotHealth>();
        services.AddSingleton<IReadinessProbe>(static provider => provider.GetRequiredService<BotHealth>());
        services.TryAddSingleton<NotificationsWorker>();
        services.AddSingleton<IHostedService>(static provider => provider.GetRequiredService<NotificationsWorker>());
        services.TryAddSingleton<PollingSupervisor>();
        services.AddSingleton<IHostedService>(static provider => provider.GetRequiredService<PollingSupervisor>());

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, UpdateRetentionJob>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, NotificationRetentionJob>());
        return services;
    }

    /// <summary>
    /// The conversation (plan/08): the engine is the platform's one update handler, and everything else here exists
    /// so that a module can write a flow as steps and never touch Telegram, state or localisation itself.
    /// </summary>
    public static IServiceCollection AddConversation(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<CoreConversation.ScreenRenderer>();
        services.TryAddSingleton<Screens>();
        services.TryAddSingleton<CoreConversation.InputReader>();
        services.TryAddSingleton<CoreConversation.PolicyGate>();
        services.TryAddSingleton<CoreConversation.DraftStore>();
        services.TryAddSingleton<CoreConversation.Onboarding>();
        // Flows are contributed by modules; a bot with none still has a menu, Help and onboarding.
        services.TryAddSingleton(static provider => new CoreConversation.FlowRegistry(provider.GetServices<IFlow>()));

        services.TryAddSingleton<CoreConversation.ConversationEngine>();
        services.TryAddSingleton<IUpdateHandler>(static provider => provider.GetRequiredService<CoreConversation.ConversationEngine>());
        services.TryAddSingleton<IDraftAdministration>(static provider => provider.GetRequiredService<CoreConversation.ConversationEngine>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICallbackHandler, CoreConversation.CoreCallbackHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, CoreConversation.IdleSweeper>());
        return services;
    }

    /// <summary>
    /// The shared master data (plan/05): the two caches and the refresher that keeps them true, the read-only
    /// directories every handler uses, the administration services an admin screen calls, and the seeders that put
    /// the roles, the settings catalogue and the first administrator into a fresh database.
    /// </summary>
    public static IServiceCollection AddMasterData(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<MasterDataCache>();
        services.TryAddSingleton<SettingsCache>();
        services.TryAddSingleton<IUserDirectory>(static provider => provider.GetRequiredService<MasterDataCache>());
        services.TryAddSingleton<IObjectDirectory>(static provider => provider.GetRequiredService<MasterDataCache>());
        services.TryAddSingleton<ISettings>(static provider => provider.GetRequiredService<SettingsCache>());

        services.TryAddSingleton<MasterDataRefresher>();
        services.AddSingleton<IHostedService>(static provider => provider.GetRequiredService<MasterDataRefresher>());
        services.AddSingleton<IReadinessProbe>(static provider => provider.GetRequiredService<MasterDataRefresher>());

        services.TryAddSingleton<IAudit, AuditWriter>();
        services.TryAddSingleton<IUserAdministration, UserAdministration>();
        services.TryAddSingleton<IObjectAdministration, ObjectAdministration>();
        services.TryAddSingleton<ISettingsAdministration, SettingsAdministration>();
        // Join invitations (part 18): the table, and the answer part 08 left declared for it.
        services.TryAddSingleton(static provider => new Lazy<IJobs>(provider.GetRequiredService<IJobs>));
        services.TryAddSingleton<IInvites, InviteStore>();
        services.TryAddSingleton<IInviteResolver, InviteResolver>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobHandler, MonitoringInviteJob>());
        services.TryAddSingleton<IUserModuleState, UserModuleStateStore>();
        services.TryAddSingleton<ICounters, CountersStore>();

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDataSeeder, RolesSeeder>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDataSeeder, SettingsSeeder>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDataSeeder, FirstAdminSeeder>());
        return services;
    }
}
