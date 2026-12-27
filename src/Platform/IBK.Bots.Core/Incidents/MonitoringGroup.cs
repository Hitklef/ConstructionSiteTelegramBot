using IBK.Bots.Core.Abstractions.Incidents;

namespace IBK.Bots.Core.Incidents;

/// <summary>
/// The developers' group chat (ARCHITECTURE §5): one place where a person who runs the system sees what the bot is
/// doing and what went wrong, without opening a terminal. Part 07 puts the outbox behind this interface; until then it
/// sends directly, and the interface does not change.
/// </summary>
public interface IMonitoringGroup
{
    Task PostAsync(MonitoringMessage message, CancellationToken cancellationToken = default);

    /// <summary>Sends a line that is not an incident — the daily digest, a maintenance note.</summary>
    Task PostAsync(string text, CancellationToken cancellationToken = default);
}

/// <summary>What the group is told about one event.</summary>
/// <param name="Definition">The catalogue entry: its level decides the colour and whether it is sent at all.</param>
/// <param name="Code">The incident code, so a developer can ask an admin to look the record up.</param>
/// <param name="Context">Who and what it happened to.</param>
/// <param name="Text">One human line, in Ukrainian.</param>
/// <param name="At">When it happened.</param>
public sealed record MonitoringMessage(
    EventDefinition Definition,
    string Code,
    IncidentContext Context,
    string Text,
    DateTimeOffset At)
{
    /// <summary>Two messages are "the same event" when the module and the code match (plan/06 §4: aggregation).</summary>
    public string AggregationKey => $"{Definition.ModuleCode}|{Definition.Code}";
}
