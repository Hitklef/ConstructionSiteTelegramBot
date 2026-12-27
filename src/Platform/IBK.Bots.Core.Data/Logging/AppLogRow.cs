using IBK.Bots.Core.Abstractions;

namespace IBK.Bots.Core.Data.Logging;

/// <summary>
/// One row of <c>core.app_log</c> (DB_SCHEMA §1.7) as the application builds it. The id is assigned before the write
/// (plan/06 §4), because the incident code the user is shown is derived from it and must exist the moment the message
/// is composed — the row itself lands with the next flush, milliseconds later.
/// </summary>
/// <param name="Id">Primary key, taken from the id block of <see cref="AppLogIds"/>.</param>
/// <param name="At">When the event happened (UTC).</param>
/// <param name="Level">Serilog level as a number: Verbose 0 … Fatal 5.</param>
/// <param name="ModuleCode">Which module the event belongs to; <c>core</c> for the platform.</param>
/// <param name="EventCode">Catalogue code (<c>expenses.write_failed</c>), when the event has one.</param>
/// <param name="Message">The rendered message, bounded to <see cref="MessageLength"/> characters.</param>
/// <param name="Exception">The exception text, bounded to <see cref="ExceptionLength"/> characters.</param>
/// <param name="CorrelationId">The update this happened while handling.</param>
/// <param name="BotId">Which bot the event belongs to, when it belongs to one.</param>
/// <param name="TelegramUserId">The Telegram account involved, before the person is known.</param>
/// <param name="UserId">The person involved, once resolved.</param>
/// <param name="ObjectId">The construction object the event concerned.</param>
/// <param name="SubjectType">What the event was about (<c>submission</c>, <c>report</c>, …).</param>
/// <param name="SubjectId">The id of that subject.</param>
/// <param name="DurationMs">How long the measured operation took.</param>
/// <param name="Properties">Everything else the event carried, as JSON.</param>
public sealed record AppLogRow(
    long Id,
    DateTimeOffset At,
    int Level,
    string? ModuleCode,
    long? BotId,
    string? EventCode,
    string Message,
    string? Exception,
    Guid? CorrelationId,
    long? TelegramUserId,
    long? UserId,
    long? ObjectId,
    string? SubjectType,
    long? SubjectId,
    int? DurationMs,
    string? Properties)
{
    /// <summary>A log message is a sentence, not a payload: anything longer is truncated before it reaches the database.</summary>
    public const int MessageLength = 4000;

    public const int ExceptionLength = 16000;

    public const int ModuleCodeLength = 32;

    public const int EventCodeLength = 64;

    public const int SubjectTypeLength = 32;

    /// <summary>
    /// The stored level read back as the platform's own severity. <see cref="Level"/> is Serilog's scale and
    /// <see cref="ErrorLevel"/> is the platform's; they are two different numberings of the same idea, so every
    /// reader of a row goes through here rather than casting one to the other.
    /// </summary>
    public static ErrorLevel SeverityOf(int storedLevel) => storedLevel switch
    {
        >= 5 => ErrorLevel.Critical,
        4 => ErrorLevel.Error,
        3 => ErrorLevel.Notice,
        2 => ErrorLevel.Info,
        _ => ErrorLevel.Success,
    };

    /// <summary>The other direction: a severity as the number a <c>level</c> filter compares against.</summary>
    public static int StoredLevelOf(ErrorLevel severity) => severity switch
    {
        ErrorLevel.Critical => 5,
        ErrorLevel.Error => 4,
        ErrorLevel.Notice => 3,
        ErrorLevel.Info => 2,
        _ => 0,
    };

    /// <summary>The columns of the <c>COPY</c>, in the order the writer sends them.</summary>
    public static IReadOnlyList<string> Columns { get; } =
    [
        "id", "at", "level", "module_code", "bot_id", "event_code", "message", "exception",
        "correlation_id", "tg_user_id", "user_id", "object_id", "subject_type", "subject_id", "duration_ms", "properties",
    ];

    /// <summary>Cuts every text to the length its column allows; a log write must never fail on a long value.</summary>
    public AppLogRow Bounded() => this with
    {
        ModuleCode = Cut(ModuleCode, ModuleCodeLength),
        EventCode = Cut(EventCode, EventCodeLength),
        Message = Cut(Message, MessageLength) ?? string.Empty,
        Exception = Cut(Exception, ExceptionLength),
        SubjectType = Cut(SubjectType, SubjectTypeLength),
    };

    private static string? Cut(string? value, int length) =>
        value is null || value.Length <= length ? value : value[..length];
}

/// <summary>
/// What the administrator asked the log for (plan/18 §4). Every filter is optional; the period is not, because a
/// search over a daily-partitioned table without one is a search over every day there has ever been.
/// </summary>
/// <param name="From">Inclusive.</param>
/// <param name="To">Exclusive.</param>
/// <param name="MinimumLevel">The lowest <see cref="AppLogRow.Level"/> to return.</param>
/// <param name="ModuleCode">One module, or every one.</param>
/// <param name="UserId">One person, or everybody.</param>
/// <param name="ObjectId">One object, or all of them.</param>
/// <param name="Text">A fragment of the message; matched case-insensitively, wildcards escaped.</param>
/// <param name="Limit">How many rows; capped at <see cref="MaximumRows"/>.</param>
/// <param name="Offset">How many to skip — the Mini App's paging.</param>
public sealed record AppLogQuery(
    DateTimeOffset From,
    DateTimeOffset To,
    int MinimumLevel = 0,
    string? ModuleCode = null,
    long? UserId = null,
    long? ObjectId = null,
    string? Text = null,
    int Limit = 50,
    int Offset = 0)
{
    /// <summary>The most any one query returns: a screen, not an export.</summary>
    public const int MaximumRows = 500;
}
