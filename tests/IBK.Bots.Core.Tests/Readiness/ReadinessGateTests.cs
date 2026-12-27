using IBK.Bots.Core.Readiness;

namespace IBK.Bots.Core.Tests.Readiness;

public sealed class ReadinessGateTests
{
    [Fact]
    public void StartsClosedWithTheStartingReason()
    {
        ReadinessGate gate = new();

        Assert.False(gate.IsReady);
        Assert.Equal("starting", gate.NotReadyReason);
    }

    [Fact]
    public void MarkReadyOpensTheGateAndClearsTheReason()
    {
        ReadinessGate gate = new();

        gate.MarkReady();

        Assert.True(gate.IsReady);
        Assert.Null(gate.NotReadyReason);
    }

    [Fact]
    public void MarkNotReadyClosesTheGateWithTheGivenReason()
    {
        ReadinessGate gate = new();
        gate.MarkReady();

        gate.MarkNotReady("shutting down");

        Assert.False(gate.IsReady);
        Assert.Equal("shutting down", gate.NotReadyReason);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void MarkNotReadyRequiresAReason(string reason)
    {
        ReadinessGate gate = new();

        Assert.Throws<ArgumentException>(() => gate.MarkNotReady(reason));
    }

    [Fact]
    public void MarkNotReadyRejectsNull()
    {
        ReadinessGate gate = new();

        Assert.Throws<ArgumentNullException>(() => gate.MarkNotReady(null!));
    }
}
