using System.Collections.Concurrent;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Notifications;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Notifications;

/// <summary>
/// What is unwell right now (plan/23 §4, NOTIFICATIONS §3.7). It exists for one sentence: the one an acknowledgement
/// adds when the platform already knows it cannot do what it is about to promise — "фото збережено, розпізнавання
/// тимчасово недоступне, офіс внесе вручну". A person told that at the moment of sending waits differently from a
/// person told nothing and then told nothing again.
/// <para>
/// It is deliberately in memory and per process. A degraded dependency is a fact about now, not a record: a restarted
/// container should discover the world afresh rather than inherit somebody's stale pessimism, and the thing that
/// noticed the problem — the AI runtime of 11, the Drive of 12, the breakers of 24 — notices again within a call or
/// two.
/// </para>
/// </summary>
public sealed partial class ServiceState(IClock clock, ILogger<ServiceState> logger) : IServiceState
{
    private readonly ConcurrentDictionary<string, DegradedDependency> _degraded = new(StringComparer.Ordinal);

    public IReadOnlyList<DegradedDependency> Degraded => [.. _degraded.Values.OrderBy(static entry => entry.Code, StringComparer.Ordinal)];

    public void Degrade(string code, string textKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(textKey);

        // The first report wins its timestamp: "down since 14:02" is the useful number, not "down since a moment ago".
        if (_degraded.TryAdd(code, new DegradedDependency(code, textKey, clock.UtcNow)))
        {
            LogDegraded(logger, code);
        }
    }

    public void DegradeByConfiguration(string code, string textKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(textKey);

        if (_degraded.TryAdd(code, new DegradedDependency(code, textKey, clock.UtcNow)))
        {
            LogAbsentByConfiguration(logger, code);
        }
    }

    public void Restore(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);

        if (_degraded.TryRemove(code, out DegradedDependency? was))
        {
            LogRestored(logger, code, (long)(clock.UtcNow - was.Since).TotalSeconds);
        }
    }

    public bool IsHealthy(string code) => !_degraded.ContainsKey(code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Service {Code} is degraded; acknowledgements will say so")]
    private static partial void LogDegraded(ILogger logger, string code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Service {Code} is switched off by configuration; acknowledgements will say so")]
    private static partial void LogAbsentByConfiguration(ILogger logger, string code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Service {Code} works again after {Seconds}s")]
    private static partial void LogRestored(ILogger logger, string code, long seconds);
}
