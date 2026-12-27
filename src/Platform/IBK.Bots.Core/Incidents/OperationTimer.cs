using System.Collections.Concurrent;
using System.Diagnostics;
using IBK.Bots.Core.Abstractions.Incidents;

namespace IBK.Bots.Core.Incidents;

/// <summary>
/// How long the things people wait for take (plan/06 §4). Each operation keeps the last <see cref="RingSize"/>
/// durations in memory and nothing else: percentiles are what tell you whether a foreman is waiting, and a row per
/// measurement would cost more than the answer is worth. Read by <c>/metrics</c> and by the daily digest.
/// </summary>
public sealed class OperationTimer : IOperationTimer
{
    /// <summary>How many measurements one operation remembers.</summary>
    public const int RingSize = 512;

    private readonly ConcurrentDictionary<string, Ring> _rings = new(StringComparer.Ordinal);

    public IDisposable Track(string operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return new Measurement(this, operation);
    }

    public void Record(string operation, TimeSpan duration)
    {
        ArgumentNullException.ThrowIfNull(operation);
        _rings.GetOrAdd(operation, static _ => new Ring()).Add(duration.TotalMilliseconds);
    }

    public IReadOnlyList<OperationStatistics> Snapshot() =>
        [.. _rings
            .Select(entry => entry.Value.Describe(entry.Key))
            .Where(static statistics => statistics.Count > 0)
            .OrderByDescending(static statistics => statistics.P95Ms)];

    private sealed class Ring
    {
        private readonly double[] _values = new double[RingSize];
        private readonly Lock _gate = new();
        private int _count;
        private int _next;

        public void Add(double milliseconds)
        {
            lock (_gate)
            {
                _values[_next] = milliseconds;
                _next = (_next + 1) % RingSize;
                _count = Math.Min(_count + 1, RingSize);
            }
        }

        public OperationStatistics Describe(string operation)
        {
            double[] values;
            lock (_gate)
            {
                values = _values[.._count];
            }

            if (values.Length == 0)
            {
                return new OperationStatistics(operation, 0, 0, 0, 0);
            }

            double[] sorted = [.. values.Order()];
            int index = (int)Math.Ceiling(sorted.Length * 0.95) - 1;
            return new OperationStatistics(
                operation,
                sorted.Length,
                Math.Round(sorted.Average(), 1),
                Math.Round(sorted[Math.Clamp(index, 0, sorted.Length - 1)], 1),
                Math.Round(sorted[^1], 1));
        }
    }

    private sealed class Measurement(OperationTimer timer, string operation) : IDisposable
    {
        private readonly long _startedAt = Stopwatch.GetTimestamp();
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                timer.Record(operation, Stopwatch.GetElapsedTime(_startedAt));
                _disposed = true;
            }
        }
    }
}
