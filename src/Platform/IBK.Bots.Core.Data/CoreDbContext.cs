using IBK.Bots.Core.Data.Configurations;
using IBK.Bots.Core.Data.Conventions;
using IBK.Bots.Core.Data.Entities;
using IBK.Bots.Core.Data.Startup;
using Microsoft.EntityFrameworkCore;

namespace IBK.Bots.Core.Data;

/// <summary>
/// Schema <c>core</c> (DB_SCHEMA §1): the platform tables. Part 04 added the registry (<c>modules</c>, <c>bots</c>,
/// <c>bot_modules</c>), part 05 the master data (people, roles, objects, settings, audit); later parts add the
/// conversation, jobs, logging and reports.
/// Migrated first (<see cref="Order"/> 0); module contexts map the core tables they reference as external entities.
/// </summary>
public sealed class CoreDbContext(DbContextOptions<CoreDbContext> options) : DbContext(options), IMigratableContext
{
    public const string SchemaName = "core";

    public static int Order => 0;

    public static string Schema => SchemaName;

    /// <summary>
    /// <c>user_objects</c> is edited by an admin (a foreman leaves a site), so the application may delete there;
    /// the audit trail keeps the history. The purge-only technical tables — <c>tg_updates</c> and
    /// <c>notifications</c> (07), <c>dialog_drafts</c> (08), <c>scheduled_jobs</c>/<c>job_runs</c> (10) — add themselves here.
    /// <c>reminder_deliveries</c> is here for one reason: a claim that could not be turned into a message is given
    /// back by removing it, which is what lets the retry remind the person the job failed to remind (plan/10 §4).
    /// <c>report_runs</c> (19) is history with an expiry date: a run is a cached file and a line in a list, and both
    /// are purged with the file they point at.
    /// </summary>
    public static IReadOnlyList<string> DeletableTables =>
        ["user_objects", "tg_updates", "notifications", "dialog_drafts", "scheduled_jobs", "job_runs", "reminder_deliveries", "report_runs"];

    /// <summary>
    /// No forbid-delete trigger, on purpose (part 24 audits the rest): <c>bot_modules</c> follows configuration and the
    /// seeder removes a row when a bot stops listing a module; <c>app_log</c> is partitioned by day and its old days are
    /// dropped as partitions by the maintenance job, never deleted row by row; <c>report_parameters</c> (19) follows a
    /// module's report definition the same way <c>bot_modules</c> follows configuration — a question the code stopped
    /// asking has to leave, and only the seeder, under the owner, ever removes one.
    /// </summary>
    public static IReadOnlyList<string> UnprotectedTables => ["bot_modules", "app_log", "report_parameters"];

    public DbSet<RegisteredModule> Modules => Set<RegisteredModule>();

    public DbSet<Bot> Bots => Set<Bot>();

    public DbSet<BotModule> BotModules => Set<BotModule>();

    public DbSet<User> Users => Set<User>();

    public DbSet<Role> Roles => Set<Role>();

    public DbSet<UserRole> UserRoles => Set<UserRole>();

    public DbSet<ConstructionObject> Objects => Set<ConstructionObject>();

    public DbSet<UserObject> UserObjects => Set<UserObject>();

    public DbSet<UserModuleStateRow> UserModuleState => Set<UserModuleStateRow>();

    public DbSet<Counter> Counters => Set<Counter>();

    public DbSet<Setting> Settings => Set<Setting>();

    public DbSet<SettingOverride> SettingOverrides => Set<SettingOverride>();

    public DbSet<AuditLogEntry> AuditLog => Set<AuditLogEntry>();

    /// <summary>The dedup and trace table of the dispatcher (part 07).</summary>
    public DbSet<TelegramUpdate> TelegramUpdates => Set<TelegramUpdate>();

    /// <summary>The outbox (part 07); everything the platform says on its own initiative waits here.</summary>
    public DbSet<NotificationRow> Notifications => Set<NotificationRow>();

    /// <summary>What each chat is in the middle of (part 08); one row per chat, deleted when the flow ends.</summary>
    public DbSet<DialogDraft> DialogDrafts => Set<DialogDraft>();

    /// <summary>Work that outlives the message that asked for it (part 10).</summary>
    public DbSet<ScheduledJob> ScheduledJobs => Set<ScheduledJob>();

    public DbSet<JobRun> JobRuns => Set<JobRun>();

    /// <summary>An admin's standing instruction to notice something has not been done (part 10).</summary>
    public DbSet<ReminderRuleRow> ReminderRules => Set<ReminderRuleRow>();

    public DbSet<ReminderDelivery> ReminderDeliveries => Set<ReminderDelivery>();

    /// <summary>Decisions one person owes another (part 25), and the trail of who took them.</summary>
    public DbSet<ApprovalRow> Approvals => Set<ApprovalRow>();

    public DbSet<ApprovalEventRow> ApprovalEvents => Set<ApprovalEventRow>();

    /// <summary>Every model call, made or refused, with what it cost (part 11).</summary>
    public DbSet<AiRunRow> AiRuns => Set<AiRunRow>();

    /// <summary>Every binary the platform holds, on disk and on Drive (part 12).</summary>
    public DbSet<FileRow> Files => Set<FileRow>();

    /// <summary>The reports the modules declare, their questions, and every run of them (part 19).</summary>
    public DbSet<ReportDefinitionRow> Reports => Set<ReportDefinitionRow>();

    public DbSet<ReportParameterRow> ReportParameters => Set<ReportParameterRow>();

    public DbSet<ReportRunRow> ReportRuns => Set<ReportRunRow>();

    /// <summary>Join invitations (part 18); never deleted, because who invited whom is part of a person's history.</summary>
    public DbSet<InviteRow> Invites => Set<InviteRow>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Conventions.Add(static _ => new SnakeCaseNamingConvention());
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(SchemaName);
        modelBuilder.ApplyConfiguration(new RegisteredModuleConfiguration());
        modelBuilder.ApplyConfiguration(new BotConfiguration());
        modelBuilder.ApplyConfiguration(new BotModuleConfiguration());
        modelBuilder.ApplyConfiguration(new UserConfiguration());
        modelBuilder.ApplyConfiguration(new RoleConfiguration());
        modelBuilder.ApplyConfiguration(new UserRoleConfiguration());
        modelBuilder.ApplyConfiguration(new ConstructionObjectConfiguration());
        modelBuilder.ApplyConfiguration(new UserObjectConfiguration());
        modelBuilder.ApplyConfiguration(new UserModuleStateConfiguration());
        modelBuilder.ApplyConfiguration(new CounterConfiguration());
        modelBuilder.ApplyConfiguration(new SettingConfiguration());
        modelBuilder.ApplyConfiguration(new SettingOverrideConfiguration());
        modelBuilder.ApplyConfiguration(new AuditLogConfiguration());
        modelBuilder.ApplyConfiguration(new TelegramUpdateConfiguration());
        modelBuilder.ApplyConfiguration(new NotificationConfiguration());
        modelBuilder.ApplyConfiguration(new DialogDraftConfiguration());
        modelBuilder.ApplyConfiguration(new ScheduledJobConfiguration());
        modelBuilder.ApplyConfiguration(new JobRunConfiguration());
        modelBuilder.ApplyConfiguration(new ReminderRuleConfiguration());
        modelBuilder.ApplyConfiguration(new ReminderDeliveryConfiguration());
        modelBuilder.ApplyConfiguration(new ApprovalConfiguration());
        modelBuilder.ApplyConfiguration(new ApprovalEventConfiguration());
        modelBuilder.ApplyConfiguration(new AiRunConfiguration());
        modelBuilder.ApplyConfiguration(new FileConfiguration());
        modelBuilder.ApplyConfiguration(new ReportConfiguration());
        modelBuilder.ApplyConfiguration(new ReportParameterConfiguration());
        modelBuilder.ApplyConfiguration(new ReportRunConfiguration());
        modelBuilder.ApplyConfiguration(new InviteConfiguration());
    }
}
