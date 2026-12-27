using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Incidents;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Core;
using Serilog.Events;

namespace IBK.Bots.Core.Logging;

/// <summary>
/// Everything that goes wrong reaches the monitoring group, even when nobody wrote code to report it
/// (ARCHITECTURE §5): a plain <c>logger.LogWarning(...)</c> anywhere in the platform becomes a line in the group.
/// Events raised through <see cref="IIncidentService"/> are skipped here — they were already posted with their code,
/// and one failure is one message.
/// </summary>
public sealed class MonitoringGroupSink(IServiceProvider services) : ILogEventSink
{
    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);

        if (logEvent.Level < LogEventLevel.Warning || LogSuppression.IsSuppressed)
        {
            return;
        }

        if (Property(logEvent, LogProperties.AppLogId) is not null)
        {
            // The incident service has already told the group about this one.
            return;
        }

        string? moduleCode = Property(logEvent, LogProperties.Module);
        string? eventCode = Property(logEvent, LogProperties.EventCode);
        string text = Text(logEvent);
        DateTimeOffset at = logEvent.Timestamp;
        LogEventLevel level = logEvent.Level;

        // Fire and forget on purpose: a sink may not block the thread that logged, may not throw at it, and may not
        // resolve services on it either — the logger itself is built inside the container.
        _ = Task.Run(async () =>
        {
            try
            {
                IEventCatalog catalogue = services.GetRequiredService<IEventCatalog>();
                EventDefinition definition = (eventCode is null ? null : catalogue.Find(eventCode))
                    ?? Unclassified(catalogue, level);
                MonitoringMessage message = new(
                    definition,
                    IncidentCode.Prefix(moduleCode) + "-?",
                    new IncidentContext(moduleCode ?? ModuleCodes.Core),
                    text,
                    at);
                await services.GetRequiredService<IMonitoringGroup>().PostAsync(message, CancellationToken.None);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Nothing to do; the record is in the database either way.
            }
        });
    }

    /// <summary>
    /// A line that names no event of the catalogue is still said at its own level: a warning is 🟡 and nobody's call
    /// to make, an error 🔴, a fatal 🔴 and critical. Until part 21's deployment every such line borrowed
    /// core.unhandled_failure whole — its red and its "needs a human" — and a routine warning read as an outage.
    /// </summary>
    internal static EventDefinition Unclassified(IEventCatalog catalogue, LogEventLevel level)
    {
        ArgumentNullException.ThrowIfNull(catalogue);

        EventDefinition failure = catalogue.Find(CoreEvents.UnhandledFailure)!;
        return level switch
        {
            < LogEventLevel.Error => failure with { Level = ErrorLevel.Notice, NeedsHuman = false },
            LogEventLevel.Fatal => failure with { Level = ErrorLevel.Critical },
            _ => failure,
        };
    }

    private static string Text(LogEvent logEvent)
    {
        string message = logEvent.RenderMessage(System.Globalization.CultureInfo.InvariantCulture);
        return logEvent.Exception is null ? message : $"{message}: {logEvent.Exception.Message}";
    }

    private static string? Property(LogEvent logEvent, string name) =>
        logEvent.Properties.TryGetValue(name, out LogEventPropertyValue? value) && value is ScalarValue scalar
            ? scalar.Value?.ToString()
            : null;
}
