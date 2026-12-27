using IBK.Bots.Core.Abstractions;

namespace IBK.Bots.Core.Incidents;

/// <summary>
/// Keeps the group readable when something breaks in a loop (plan/06 §4): the first of a kind is sent at once, the
/// ones that follow within <see cref="WindowDuration"/> are counted, and when the window closes one line says how many there
/// were. Twelve identical failures are one message with <c>×12</c>, not twelve messages nobody reads.
/// </summary>
public sealed class MonitoringAggregator(IClock clock)
{
    /// <summary>How long the same code is folded into one message.</summary>
    public static readonly TimeSpan WindowDuration = TimeSpan.FromMinutes(5);

    private readonly Dictionary<string, AggregationWindow> _open = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>
    /// What to do with a message: send it now, or hold it. A held message is reported later by
    /// <see cref="Due"/>, once, with the number of times it happened.
    /// </summary>
    public bool ShouldSendNow(MonitoringMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        lock (_gate)
        {
            DateTimeOffset now = clock.UtcNow;
            if (_open.TryGetValue(message.AggregationKey, out AggregationWindow? window) && now - window.OpenedAt < WindowDuration)
            {
                window.Count++;
                window.Last = message;
                return false;
            }

            _open[message.AggregationKey] = new AggregationWindow(now, message);
            return true;
        }
    }

    /// <summary>
    /// The windows that have closed: one entry per code that repeated, with how many times it did (the first one was
    /// already sent, so a count of 1 reports nothing). Called by the sender on a timer.
    /// </summary>
    public IReadOnlyList<(MonitoringMessage Message, int Repeated)> Due()
    {
        lock (_gate)
        {
            DateTimeOffset now = clock.UtcNow;
            List<(MonitoringMessage, int)> due = [];
            foreach (string key in _open.Keys.ToList())
            {
                AggregationWindow window = _open[key];
                if (now - window.OpenedAt < WindowDuration)
                {
                    continue;
                }

                _open.Remove(key);
                if (window.Count > 1)
                {
                    due.Add((window.Last, window.Count));
                }
            }

            return due;
        }
    }

    /// <summary>How many codes are currently being folded; the metrics endpoint shows it.</summary>
    public int OpenWindows
    {
        get
        {
            lock (_gate)
            {
                return _open.Count;
            }
        }
    }

    private sealed class AggregationWindow(DateTimeOffset openedAt, MonitoringMessage first)
    {
        public DateTimeOffset OpenedAt { get; } = openedAt;

        public int Count { get; set; } = 1;

        public MonitoringMessage Last { get; set; } = first;
    }
}
