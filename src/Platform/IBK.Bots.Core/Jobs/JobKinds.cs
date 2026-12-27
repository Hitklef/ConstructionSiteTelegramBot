using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Modules;

namespace IBK.Bots.Core.Jobs;

/// <summary>
/// Every job the platform itself runs, and when (plan/10 §4). One list, because "what does this bot do when nobody is
/// looking?" is a question an operator asks at three in the morning and deserves one file as the answer.
/// <para>
/// The schedules are Kyiv time and deliberately unglamorous: the retentions run in the small hours, the partitions
/// run before them so tomorrow's is always ready, and the two things people notice — the reminders and the digest —
/// run on the minute because a minute late is late.
/// </para>
/// </summary>
public static class JobKinds
{
    /// <summary>Keeps a week of <c>app_log</c> partitions ahead of today (part 06).</summary>
    public const string LogPartitions = "core.app_log_partitions";

    /// <summary>Drops log days past <c>log.retention_days</c> (part 06).</summary>
    public const string LogRetention = "core.app_log_retention";

    /// <summary>One monitoring message a day, at <c>monitoring.digest_time</c> (part 06).</summary>
    public const string MonitoringDigest = "core.daily_digest";

    /// <summary>Turns "and it happened twelve times" into one line (part 06); the aggregator's flush.</summary>
    public const string MonitoringFlush = "core.monitoring_flush";

    /// <summary>Drops the update trace past <c>tg_updates.retention_days</c> (part 07).</summary>
    public const string UpdateRetention = "core.tg_updates_retention";

    /// <summary>Drops sent notifications past <c>notifications.retention_days</c> (part 07).</summary>
    public const string NotificationRetention = "core.notifications_retention";

    /// <summary>Discards abandoned drafts and asks a waiting question once more (part 08).</summary>
    public const string DraftIdleSweep = "core.draft_idle";

    /// <summary>Works out who has not done what today, and tells them once (part 10).</summary>
    public const string RemindersEvaluate = "core.reminders_evaluate";

    /// <summary>Drops finished jobs and their history past <c>jobs.retention_days</c> (part 10).</summary>
    public const string JobsPurge = "core.jobs_purge";

    /// <summary>Lists the decisions nobody has taken past <c>approvals.stale_hours</c> (part 25).</summary>
    public const string ApprovalsStale = "core.approvals_stale";

    /// <summary>"Ще хвилинку" — once, when something acknowledged has not answered in time (part 23).</summary>
    public const string NotifyProgress = "core.notify_progress";

    /// <summary>What somebody sent today, for whoever asked to be told (part 23); off by default.</summary>
    public const string NotifyDailySummary = "core.notify_daily_summary";

    /// <summary>One file from the buffer to Drive (part 12); the payload names the row.</summary>
    public const string FilesUpload = "core.files_upload";

    /// <summary>Daily: local copies of uploaded files older than <c>files.buffer_keep_days</c> leave the disk; stuck uploads are queued again (part 12).</summary>
    public const string FilesCleanup = "core.files_cleanup";

    /// <summary>Part 18: a new administrator's single-use way into the monitoring group.</summary>
    public const string MonitoringInvite = "core.monitoring_invite";

    /// <summary>One report into one document and out to the chat that asked for it (part 19); the payload names the run.</summary>
    public const string ReportsRender = "core.reports_render";

    /// <summary>Part 21: the night's copy of the database, encrypted, with the old ones pruned.</summary>
    public const string BackupDaily = "backup.daily";

    /// <summary>Part 21: the newest encrypted copy to Drive, once a week — the copy that survives the server.</summary>
    public const string BackupOffsite = "backup.weekly_offsite";

    /// <summary>Part 21: asks the disk how much room is left before somebody's photo does.</summary>
    public const string StorageCheck = "storage.check";

    /// <summary>
    /// What the platform schedules for itself. A module adds its own through <c>IBotModule.RecurringJobs</c>, and the
    /// startup check refuses any kind — Core's or a module's — that no handler serves.
    /// </summary>
    public static IReadOnlyList<JobDefinition> Recurring { get; } =
    [
        // Before the retention, so the day it might drop is never the day something still needs. It is also the one
        // job that runs the moment a fresh database sees it: a process started on a day the partitions ran out has
        // nowhere to write its log, and waiting until 03:05 for that is not a schedule, it is an outage.
        Core(LogPartitions, "5 3 * * *", runAtStart: true),
        Core(LogRetention, "20 3 * * *"),
        Core(UpdateRetention, "35 3 * * *"),
        Core(NotificationRetention, "40 3 * * *"),
        Core(JobsPurge, "45 3 * * *"),
        Core(FilesCleanup, "50 3 * * *"),

        // Once, in the morning, when somebody is there to act on it — not at three, into an empty group.
        Core(ApprovalsStale, "0 9 * * *"),

        // Its cron is the default of notify.daily_summary_time; the handler moves it when an admin changes it.
        Core(NotifyDailySummary, "0 18 * * *"),

        // The three that people would notice stopping.
        Core(DraftIdleSweep, "* * * * *"),
        Core(RemindersEvaluate, "* * * * *"),
        Core(MonitoringFlush, "* * * * *"),

        // Its cron is the default of monitoring.digest_time; the handler moves it when an admin changes the setting.
        Core(MonitoringDigest, "0 20 * * *"),

        // The copy, before the retentions touch anything and long before anybody is awake to be bothered by the load.
        Core(BackupDaily, "30 2 * * *"),

        // Sunday, after the night's copy exists — the weekly off-site one is last week's Sunday, not a fresh dump.
        Core(BackupOffsite, "0 4 * * 0"),

        // Often enough that a disk filling up is caught while there is still room to act.
        Core(StorageCheck, "15 * * * *"),
    ];

    private static JobDefinition Core(string kind, string cron, bool runAtStart = false) =>
        new() { Kind = kind, ModuleCode = ModuleCodes.Core, Cron = cron, RunAtStart = runAtStart };
}
