namespace IBK.Bots.Core.Abstractions.Incidents;

/// <summary>
/// The property names that become columns of <c>core.app_log</c> (ARCHITECTURE §5). Every module uses these exact
/// names — with <c>ILogger.BeginScope</c>, Serilog's <c>LogContext</c> or as message parameters — so that a search by
/// object, by person or by correlation id finds everything, whoever wrote the line.
/// </summary>
public static class LogProperties
{
    public const string Module = "module_code";
    public const string Bot = "bot_id";
    public const string EventCode = "event_code";
    public const string CorrelationId = "correlation_id";
    public const string TelegramUserId = "tg_user_id";
    public const string UserId = "user_id";
    public const string ObjectId = "object_id";
    public const string SubjectType = "subject_type";
    public const string SubjectId = "subject_id";
    public const string DurationMs = "duration_ms";

    /// <summary>Set by the incident service when the row's id is already known, because the user was shown its code.</summary>
    public const string AppLogId = "app_log_id";

    /// <summary>Everything in this list is a column; anything else the event carries goes into <c>properties</c>.</summary>
    public static IReadOnlyList<string> Promoted { get; } =
    [
        Module, Bot, EventCode, CorrelationId, TelegramUserId, UserId, ObjectId, SubjectType, SubjectId, DurationMs, AppLogId,
    ];
}
