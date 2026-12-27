using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Incidents;

namespace IBK.Bots.Core.Tests.Logging;

/// <summary>
/// The timings behind <c>/metrics</c> and the daily digest (plan/06 §4): a ring per operation, read as percentiles.
/// </summary>
public sealed class OperationTimerTests
{
    [Fact]
    public void ThePercentileIsTakenFromWhatWasMeasured()
    {
        OperationTimer timer = new();
        for (int milliseconds = 1; milliseconds <= 100; milliseconds++)
        {
            timer.Record("expenses.write", TimeSpan.FromMilliseconds(milliseconds));
        }

        OperationStatistics statistics = Assert.Single(timer.Snapshot());

        Assert.Equal("expenses.write", statistics.Operation);
        Assert.Equal(100, statistics.Count);
        Assert.Equal(50.5, statistics.AverageMs, 1);
        Assert.Equal(95, statistics.P95Ms, 0);
        Assert.Equal(100, statistics.MaxMs, 0);
    }

    /// <summary>The ring forgets the oldest measurements instead of growing; a long-running bot keeps a bounded cost.</summary>
    [Fact]
    public void TheRingKeepsTheLastMeasurementsOnly()
    {
        OperationTimer timer = new();
        for (int i = 0; i < OperationTimer.RingSize * 2; i++)
        {
            timer.Record("core.tick", TimeSpan.FromMilliseconds(i));
        }

        OperationStatistics statistics = Assert.Single(timer.Snapshot());

        Assert.Equal(OperationTimer.RingSize, statistics.Count);
        Assert.True(statistics.AverageMs > OperationTimer.RingSize, "the ring kept the oldest values instead of the newest");
    }

    [Fact]
    public void TrackMeasuresUntilItIsDisposed()
    {
        OperationTimer timer = new();

        using (timer.Track("core.sleep"))
        {
            Thread.Sleep(15);
        }

        OperationStatistics statistics = Assert.Single(timer.Snapshot());
        Assert.Equal(1, statistics.Count);
        Assert.True(statistics.MaxMs >= 10, $"the measurement was {statistics.MaxMs} ms");
    }

    /// <summary>The slowest operation is first: that is the one somebody is waiting for.</summary>
    [Fact]
    public void TheSnapshotIsOrderedByWhatPeopleWaitFor()
    {
        OperationTimer timer = new();
        timer.Record("fast", TimeSpan.FromMilliseconds(5));
        timer.Record("slow", TimeSpan.FromMilliseconds(500));
        timer.Record("middling", TimeSpan.FromMilliseconds(50));

        Assert.Equal(["slow", "middling", "fast"], timer.Snapshot().Select(static operation => operation.Operation));
    }

    [Fact]
    public void AnOperationNobodyMeasuredIsNotReported() => Assert.Empty(new OperationTimer().Snapshot());
}
