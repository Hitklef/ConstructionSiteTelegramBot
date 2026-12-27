using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Resilience;
using IBK.Bots.Testing;

namespace IBK.Bots.Security.Tests.Resilience;

/// <summary>The circuit breaker of SECURITY §4 on its own: five failures open it for a minute, one trial closes or re-opens it, and the service state follows.</summary>
public sealed class BreakerTests
{
    [Fact]
    public void FiveFailuresOpenItForAMinuteAndTheFirstAlreadyDegrades()
    {
        ControllableClock clock = new();
        RecordingState state = new();
        Breaker breaker = new("drive", clock, state);

        for (int failure = 1; failure <= 4; failure++)
        {
            Assert.False(breaker.Failed(), $"failure {failure} must not open the breaker");
            Assert.True(breaker.Allow(), $"after {failure} failure(s) calls still go through");
        }

        Assert.Equal(["drive"], state.Degraded);
        Assert.True(breaker.Failed(), "the fifth failure opens it");
        Assert.True(breaker.IsOpen);
        Assert.False(breaker.Allow());
        Assert.Equal(Breaker.DefaultOpenFor, breaker.RemainingOpen);

        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.False(breaker.Allow());
        Assert.Equal(TimeSpan.FromSeconds(1), breaker.RemainingOpen);
    }

    [Fact]
    public void AfterTheMinuteOneTrialGoesThroughAndItsOutcomeDecides()
    {
        ControllableClock clock = new();
        RecordingState state = new();
        Breaker breaker = new("drive", clock, state);
        for (int failure = 0; failure < Breaker.DefaultThreshold; failure++)
        {
            breaker.Failed();
        }

        clock.Advance(Breaker.DefaultOpenFor);
        Assert.True(breaker.Allow(), "the first caller after the minute is the trial");
        Assert.False(breaker.Allow(), "everybody else waits for the trial's verdict");

        // The trial fails: open again for another minute, still degraded.
        Assert.True(breaker.Failed());
        Assert.False(breaker.Allow());
        Assert.False(state.IsHealthy("drive"));

        clock.Advance(Breaker.DefaultOpenFor);
        Assert.True(breaker.Allow());
        breaker.Succeeded();

        // Closed and restored: everything goes through, the count starts over.
        Assert.True(breaker.Allow());
        Assert.True(breaker.Allow());
        Assert.Equal(0, breaker.ConsecutiveFailures);
        Assert.True(state.IsHealthy("drive"));
        Assert.Equal(["drive"], state.Restored);
    }

    /// <summary>
    /// A trial nobody reports on — the caller found nothing to send, threw, was cancelled — used to hold the breaker
    /// shut for the life of the process. It is forgotten after another open period, and a caller may give it back at once.
    /// </summary>
    [Fact]
    public void ATrialNobodyReportsOnExpiresAndCanBeGivenBack()
    {
        ControllableClock clock = new();
        Breaker breaker = new("telegram", clock, new RecordingState());
        for (int failure = 0; failure < Breaker.DefaultThreshold; failure++)
        {
            breaker.Failed();
        }

        clock.Advance(Breaker.DefaultOpenFor);
        Assert.True(breaker.Allow(), "the trial");
        Assert.False(breaker.Allow(), "held while the trial is out");

        // Nobody reports. Another open period later the next caller gets a trial of its own.
        clock.Advance(Breaker.DefaultOpenFor - TimeSpan.FromSeconds(1));
        Assert.False(breaker.Allow());
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(breaker.Allow(), "the forgotten trial is replaced");

        // And a caller with nothing to try gives the trial back without waiting.
        breaker.Release();
        Assert.True(breaker.Allow(), "released, the next caller tries at once");
        breaker.Succeeded();
        Assert.False(breaker.IsOpen);
    }

    [Fact]
    public void ASuccessBetweenFailuresStartsTheCountOver()
    {
        Breaker breaker = new("ai", new ControllableClock(), threshold: 3);

        breaker.Failed();
        breaker.Failed();
        breaker.Succeeded();
        breaker.Failed();
        breaker.Failed();

        Assert.False(breaker.IsOpen);
        Assert.Equal(2, breaker.ConsecutiveFailures);
    }

    [Fact]
    public void TheRegistryHandsOutOneBreakerPerDependency()
    {
        Breakers breakers = new(new ControllableClock(), new RecordingState());

        Assert.Same(breakers.For(Dependencies.Drive), breakers.For(Dependencies.Drive));
        Assert.NotSame(breakers.For(Dependencies.Drive), breakers.For(Dependencies.Ai));
        Assert.Equal([Dependencies.Ai, Dependencies.Drive], breakers.All.Select(static breaker => breaker.Dependency));
    }

    private sealed class RecordingState : IServiceState
    {
        private readonly Dictionary<string, DegradedDependency> _degraded = [];

        public List<string> Degraded { get; } = [];

        public List<string> Restored { get; } = [];

        IReadOnlyList<DegradedDependency> IServiceState.Degraded => [.. _degraded.Values];

        public void Degrade(string code, string textKey)
        {
            if (_degraded.TryAdd(code, new DegradedDependency(code, textKey, DateTimeOffset.UtcNow)))
            {
                Degraded.Add(code);
            }
        }

        public void Restore(string code)
        {
            if (_degraded.Remove(code))
            {
                Restored.Add(code);
            }
        }

        public bool IsHealthy(string code) => !_degraded.ContainsKey(code);
    }
}
