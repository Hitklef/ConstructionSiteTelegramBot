using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Data.Logging;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Incidents;

/// <summary>
/// One failure becomes one incident (plan/06 §5): one record in <c>core.app_log</c>, one message the person can act
/// on, one line in the monitoring group — all carrying the same short code. The id is taken before anything is
/// written, because the person is shown the code straight away and must be able to read it back to an admin who then
/// finds the record and everything else that happened under the same correlation id.
/// </summary>
public sealed partial class IncidentService(
    IEventCatalog catalogue,
    ITexts texts,
    AppLogIds ids,
    AppLogStore store,
    IMonitoringGroup monitoring,
    ILogger<IncidentService> logger,
    IClock clock) : IIncidentService
{
    public async Task<Incident> RecordAsync(AppError failure, IncidentContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentNullException.ThrowIfNull(context);

        EventDefinition definition = catalogue.Find(failure.Code) ?? Unknown(failure, context);
        return await WriteAsync(definition, failure.Detail, failure.Cause, context, cancellationToken);
    }

    public Task<Incident> RecordAsync(Exception exception, IncidentContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(context);

        EventDefinition definition = catalogue.Find(CoreEvents.UnhandledFailure)!;
        return WriteAsync(definition, exception.Message, exception, context, cancellationToken);
    }

    public async Task<IncidentRecord?> ResolveAsync(string code, CancellationToken cancellationToken = default)
    {
        if (IncidentCode.Decode(code) is not { } id)
        {
            return null;
        }

        AppLogRow? row = await store.FindAsync(id, cancellationToken);
        return row is null
            ? null
            : new IncidentRecord(
                row.Id,
                IncidentCode.For(row.ModuleCode, row.Id),
                row.At,
                LevelOf(row.Level),
                row.ModuleCode,
                row.EventCode,
                row.Message,
                row.Exception,
                row.CorrelationId,
                row.UserId,
                row.ObjectId);
    }

    private async Task<Incident> WriteAsync(
        EventDefinition definition,
        string detail,
        Exception? cause,
        IncidentContext context,
        CancellationToken cancellationToken)
    {
        long id = await ids.NextAsync(cancellationToken);
        string code = IncidentCode.For(definition.ModuleCode, id);

        // The row goes through the normal sink: one code, one record, whatever path the event took. The scope is
        // built unconditionally because an incident is always logged — its level is Warning or worse by definition.
        using IDisposable? scope = logger.BeginScope(Scope(definition, context, id));
#pragma warning disable CA1873 // An incident is never filtered out; building its scope is the point.
        Log(logger, LevelOf(definition.Level), definition.Code, detail, code, cause);
#pragma warning restore CA1873

        string userMessage = UserMessage(definition, context.Language, code);
        await monitoring.PostAsync(new MonitoringMessage(definition, code, context, MonitoringText(definition, detail), clock.UtcNow), cancellationToken);
        return new Incident(code, id, userMessage, definition.Level);
    }

    /// <summary>What the person reads: what happened, what happens now, and the code to quote (NOTIFICATIONS §4).</summary>
    private string UserMessage(EventDefinition definition, string language, string code)
    {
        if (!definition.IsUserFacing)
        {
            return texts.Resolve(definition.UserTextKey, language);
        }

        string what = texts.Resolve(definition.UserTextKey, language);
        string next = texts.Has(definition.UserNextKey, language) || texts.Has(definition.UserNextKey, "uk")
            ? texts.Resolve(definition.UserNextKey, language)
            : texts.Resolve("incident.unknown.next", language);
        return $"❌ {what}\n{next}\n{texts.Resolve("incident.code", language, code)}";
    }

    /// <summary>The monitoring group reads Ukrainian; the detail is appended so a developer sees the cause at once.</summary>
    private string MonitoringText(EventDefinition definition, string detail)
    {
        string headline = texts.Resolve(definition.MonitoringTextKey, "uk");
        return string.IsNullOrWhiteSpace(detail) ? headline : $"{headline}: {detail}";
    }

    /// <summary>
    /// The columns of the record, as a logging scope. The dictionary is <c>object</c>, not <c>object?</c>, on purpose:
    /// Serilog only turns a scope into properties when it is exactly <c>IEnumerable&lt;KeyValuePair&lt;string, object&gt;&gt;</c>.
    /// </summary>
    private static Dictionary<string, object> Scope(EventDefinition definition, IncidentContext context, long id)
    {
        Dictionary<string, object> scope = new(StringComparer.Ordinal)
        {
            [LogProperties.AppLogId] = id,
            [LogProperties.EventCode] = definition.Code,
            [LogProperties.Module] = definition.ModuleCode,
        };
        Add(scope, LogProperties.CorrelationId, context.CorrelationId ?? CorrelationScope.Id);
        Add(scope, LogProperties.Bot, context.BotId);
        Add(scope, LogProperties.TelegramUserId, context.TelegramUserId);
        Add(scope, LogProperties.UserId, context.UserId);
        Add(scope, LogProperties.ObjectId, context.ObjectId);
        Add(scope, LogProperties.SubjectType, context.SubjectType);
        Add(scope, LogProperties.SubjectId, context.SubjectId);
        return scope;
    }

    private static void Add(Dictionary<string, object> scope, string name, object? value)
    {
        if (value is not null)
        {
            scope[name] = value;
        }
    }

    /// <summary>A code nobody registered still deserves a record and a code; it is reported as the platform's own failure.</summary>
    private static EventDefinition Unknown(AppError error, IncidentContext context) =>
        new(error.Code, error.Level, context.ModuleCode, "incident.unknown", "monitoring.core.unhandled_failure", NeedsHuman: true);

    private static LogLevel LevelOf(ErrorLevel level) => level switch
    {
        ErrorLevel.Critical => LogLevel.Critical,
        ErrorLevel.Error => LogLevel.Error,
        ErrorLevel.Notice => LogLevel.Warning,
        _ => LogLevel.Information,
    };

    /// <summary>The stored Serilog level read back as the platform's own severity.</summary>
    private static ErrorLevel LevelOf(int storedLevel) => AppLogRow.SeverityOf(storedLevel);

    [LoggerMessage(Message = "{EventCode}: {Detail} [{IncidentCode}]")]
    private static partial void Log(ILogger logger, LogLevel level, string eventCode, string detail, string incidentCode, Exception? exception);

    /// <summary>The level stored in <c>app_log</c> is Serilog's; this maps it back for a reader.</summary>
    public static string Describe(int storedLevel) => storedLevel switch
    {
        0 => "Verbose",
        1 => "Debug",
        2 => "Information",
        3 => "Warning",
        4 => "Error",
        5 => "Fatal",
        _ => storedLevel.ToString(CultureInfo.InvariantCulture),
    };
}
