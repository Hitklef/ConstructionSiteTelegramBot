using IBK.Bots.Core.Time;
using IBK.Bots.Testing;

namespace IBK.Bots.Core.Tests.Time;

public sealed class ClockTests
{
    [Fact]
    public void SystemClockReportsUtc()
    {
        SystemClock clock = new();

        DateTimeOffset before = DateTimeOffset.UtcNow;
        DateTimeOffset now = clock.UtcNow;
        DateTimeOffset after = DateTimeOffset.UtcNow;

        Assert.Equal(TimeSpan.Zero, now.Offset);
        Assert.InRange(now, before, after);
    }

    [Fact]
    public void ControllableClockMovesOnlyByHand()
    {
        ControllableClock clock = new(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.FromHours(2)));

        Assert.Equal(new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero), clock.UtcNow);

        clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal(new DateTimeOffset(2026, 3, 1, 10, 30, 0, TimeSpan.Zero), clock.UtcNow);

        clock.Set(new DateTimeOffset(2026, 3, 2, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(new DateTimeOffset(2026, 3, 2, 0, 0, 0, TimeSpan.Zero), clock.UtcNow);
    }
}
