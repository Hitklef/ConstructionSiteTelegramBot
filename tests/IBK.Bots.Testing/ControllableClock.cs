using IBK.Bots.Core.Abstractions;

namespace IBK.Bots.Testing;

/// <summary>An <see cref="IClock"/> the test moves by hand.</summary>
public sealed class ControllableClock : IClock
{
    private DateTimeOffset _utcNow;

    /// <summary>Starts at 2026-01-15 09:00 UTC unless told otherwise — a weekday, no DST edge, easy to read in assertions.</summary>
    public ControllableClock()
        : this(new DateTimeOffset(2026, 1, 15, 9, 0, 0, TimeSpan.Zero))
    {
    }

    public ControllableClock(DateTimeOffset utcNow)
    {
        _utcNow = utcNow.ToUniversalTime();
    }

    public DateTimeOffset UtcNow => _utcNow;

    public void Set(DateTimeOffset utcNow) => _utcNow = utcNow.ToUniversalTime();

    public void Advance(TimeSpan by) => _utcNow += by;
}
