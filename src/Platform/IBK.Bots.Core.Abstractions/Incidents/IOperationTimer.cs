namespace IBK.Bots.Core.Abstractions.Incidents;

/// <summary>
/// How long the things people wait for actually take (plan/06 §4). Measurements live in memory only — a ring per
/// operation, read by <c>/metrics</c> and by the daily digest — because a timing is worth a percentile, not a row.
/// </summary>
public interface IOperationTimer
{
    /// <summary>Measures until the returned handle is disposed: <c>using var _ = timer.Track("expenses.write");</c></summary>
    IDisposable Track(string operation);

    /// <summary>Records a duration somebody measured another way.</summary>
    void Record(string operation, TimeSpan duration);

    /// <summary>What has been measured since the process started, worst p95 first.</summary>
    IReadOnlyList<OperationStatistics> Snapshot();
}

/// <summary>One operation's timings.</summary>
/// <param name="Operation">Dotted name, <c>&lt;module&gt;.&lt;operation&gt;</c>.</param>
/// <param name="Count">How many measurements the ring currently holds.</param>
/// <param name="AverageMs">Mean of what it holds.</param>
/// <param name="P95Ms">95th percentile — the number that says whether people are waiting.</param>
/// <param name="MaxMs">The worst one seen in the ring.</param>
public sealed record OperationStatistics(string Operation, int Count, double AverageMs, double P95Ms, double MaxMs);
