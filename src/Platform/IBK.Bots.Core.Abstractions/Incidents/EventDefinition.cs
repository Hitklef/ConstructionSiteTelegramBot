namespace IBK.Bots.Core.Abstractions.Incidents;

/// <summary>
/// One entry of the event catalogue (plan/06 §4, ARCHITECTURE §5): a stable code and the three ways it is rendered —
/// for the person who hit it, for the monitoring group, and as a level in the log. Modules register their own at
/// startup; a test asserts that every registered code has its Ukrainian texts.
/// </summary>
/// <param name="Code">Stable, dotted, <c>&lt;module&gt;.&lt;problem&gt;</c> — <c>expenses.write_failed</c>.</param>
/// <param name="Level">How bad it is; <see cref="ErrorLevel.Error"/> and worse are shown to the person.</param>
/// <param name="ModuleCode">Which module owns the code; decides the incident-code prefix (UI_KIT §3).</param>
/// <param name="UserTextKey">Resource key of what the person is told; <c>&lt;key&gt;.next</c> says what happens now.</param>
/// <param name="MonitoringTextKey">Resource key of the line the monitoring group gets.</param>
/// <param name="NeedsHuman">Whether somebody has to do something about it, or it resolves itself.</param>
public sealed record EventDefinition(
    string Code,
    ErrorLevel Level,
    string ModuleCode,
    string UserTextKey,
    string MonitoringTextKey,
    bool NeedsHuman = false)
{
    /// <summary>Resource key of the "what happens next" line the person gets under an error.</summary>
    public string UserNextKey => UserTextKey + ".next";

    /// <summary>Whether the person ever sees this event at all (plan/06 §4: Error and worse).</summary>
    public bool IsUserFacing => Level >= ErrorLevel.Error;

    /// <summary>Whether it becomes an incident with a code (Warning and worse).</summary>
    public bool IsIncident => Level >= ErrorLevel.Notice;

    /// <summary>The traffic light of the monitoring message (ARCHITECTURE §5).</summary>
    public string Light => Level switch
    {
        ErrorLevel.Critical or ErrorLevel.Error => "🔴",
        ErrorLevel.Notice => "🟡",
        _ => "🟢",
    };
}

/// <summary>The codes every module can rely on (the platform's own; modules add theirs under their own prefix).</summary>
public static class CoreEvents
{
    public const string StartupCompleted = "core.startup_completed";
    public const string ShutdownRequested = "core.shutdown_requested";
    public const string DatabaseUnavailable = "core.database_unavailable";
    public const string LogGap = "core.log_gap";
    public const string UnhandledFailure = "core.unhandled_failure";
    public const string MaintenanceFailed = "core.maintenance_failed";
    public const string DailyDigest = "core.daily_digest";

    // The dispatcher (part 07): what can go wrong between Telegram and a handler.

    /// <summary>A bot's polling loop died and was restarted; normal once, a problem when it repeats.</summary>
    public const string PollingRestarted = "core.polling_restarted";

    /// <summary>A bot cannot talk to Telegram at all — usually a token that is wrong or was revoked.</summary>
    public const string BotUnavailable = "core.bot_unavailable";

    /// <summary>Part 21: Telegram answered 409 — another process is polling this same token right now.</summary>
    public const string BotConflict = "core.bot_conflict";

    /// <summary>The bot is so far behind that waiting updates had to be dropped.</summary>
    public const string UpdateDropped = "core.update_dropped";

    /// <summary>One account has been over the flood limits for three minutes in a row.</summary>
    public const string FloodSuspected = "core.flood_suspected";

    /// <summary>A handler did not finish within its budget and was cancelled.</summary>
    public const string HandlerTimeout = "core.handler_timeout";

    /// <summary>A queued message was given up on after every attempt.</summary>
    public const string NotificationFailed = "core.notification_failed";

    /// <summary>
    /// A button press named a record that exists but is not the caller's to act on (SECURITY §3, part 24): a forwarded
    /// keyboard, or a forged payload. The person gets a toast; the monitoring group gets this line.
    /// </summary>
    public const string CallbackRefused = "core.callback_refused";

    // The scheduler (part 10): background work that outlives the message that asked for it.

    /// <summary>A job failed as often as it is allowed to and was given up on; its code is what an admin quotes.</summary>
    public const string JobFailed = "core.job_failed";

    // AI and vision (part 11): the model is a paid, external, occasionally absent dependency, and these are the four
    // ways that shows.

    /// <summary>A module's month of AI money is spent; calls are refused until the budget is raised or the month turns. Once a month.</summary>
    public const string AiBudgetExceeded = "core.ai_budget_exceeded";

    /// <summary>The Claude Code CLI cannot be started or is not logged in; recognition is off until somebody fixes the container.</summary>
    public const string AiUnavailable = "core.ai_unavailable";

    /// <summary>One call failed after it was made — timeout, a CLI error, an answer the task refused; the module already told the person.</summary>
    public const string AiFailed = "core.ai_failed";

    /// <summary>Tesseract or ImageMagick cannot be started; photos go to the model unread, which costs more and reads worse.</summary>
    public const string VisionToolUnavailable = "core.vision_tool_unavailable";

    // Files and Drive (part 12).

    /// <summary>Drive does not answer, or refuses the service account; uploads wait in the buffer and are retried.</summary>
    public const string DriveUnavailable = "core.drive_unavailable";

    /// <summary>One file could not be put on Drive at all — the buffer is gone and Telegram does not have it either.</summary>
    public const string FileUploadFailed = "core.file_upload_failed";

    /// <summary>The volume of the photo buffer is below <c>storage.min_free_mb_for_photos</c>; photos are being refused.</summary>
    public const string StorageLow = "core.storage_low";

    /// <summary>Part 21: the night's copy exists. Green, and the one line that proves backups are still running.</summary>
    public const string BackupDone = "core.backup_done";

    /// <summary>Part 21: the copy was not taken. Nobody notices a missing backup until the day it is needed.</summary>
    public const string BackupFailed = "core.backup_failed";
}
