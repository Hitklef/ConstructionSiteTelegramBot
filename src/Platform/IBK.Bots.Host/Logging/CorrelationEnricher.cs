using IBK.Bots.Core.Abstractions.Incidents;
using Serilog.Core;
using Serilog.Events;

namespace IBK.Bots.Host.Logging;

/// <summary>
/// Puts the id of the update being handled on every event raised while handling it (plan/06 §4), so that one failure
/// can be told apart from a thousand identical-looking ones and an admin can read the whole chain of what happened.
/// The id is set once per update by the transport (part 07) and flows with the asynchronous work.
/// </summary>
internal sealed class CorrelationEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(propertyFactory);

        if (CorrelationScope.Id is { } correlationId && !logEvent.Properties.ContainsKey(LogProperties.CorrelationId))
        {
            logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty(LogProperties.CorrelationId, correlationId));
        }
    }
}
