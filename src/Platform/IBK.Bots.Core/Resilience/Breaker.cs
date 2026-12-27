using System.Collections.Concurrent;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Notifications;

namespace IBK.Bots.Core.Resilience;

/// <summary>
/// The circuit breaker of SECURITY §4 for one dependency — Drive, the AI runtime, Telegram sending. Closed, it lets
/// everything through and counts consecutive failures; at <see cref="Threshold"/> of them it opens for
/// <see cref="OpenFor"/>, during which callers are told to wait instead of hammering a dependency that is down; when
/// the time is up it lets one call through (half-open) and closes on its success or opens again on its failure.
/// Every failure also marks the dependency degraded in <see cref="IServiceState"/> — the first one already, because an
/// acknowledgement that promises an upload the platform has just seen fail is not honest — and the first success
/// restores it. Thread-safe; the callers are jobs on several threads.
/// </summary>
public sealed class Breaker(string dependency, IClock clock, IServiceState? state = null, int threshold = Breaker.DefaultThreshold, TimeSpan? openFor = null)
{
    /// <summary>SECURITY §4: "after N consecutive failures" — five.</summary>
    public const int DefaultThreshold = 5;

    /// <summary>SECURITY §4: "degraded for 60 s".</summary>
    public static readonly TimeSpan DefaultOpenFor = TimeSpan.FromSeconds(60);

    private readonly Lock _gate = new();
    private readonly TimeSpan _openFor = openFor ?? DefaultOpenFor;
    private int _consecutiveFailures;
    private DateTimeOffset? _openUntil;
    private DateTimeOffset? _trialStartedAt;

    public string Dependency { get; } = dependency;

    public int Threshold { get; } = threshold;

    public TimeSpan OpenFor => _openFor;

    /// <summary>Failures in a row since the last success.</summary>
    public int ConsecutiveFailures
    {
        get
        {
            lock (_gate)
            {
                return _consecutiveFailures;
            }
        }
    }

    /// <summary>Whether callers are being told to wait right now.</summary>
    public bool IsOpen
    {
        get
        {
            lock (_gate)
            {
                return _openUntil is { } until && clock.UtcNow < until;
            }
        }
    }

    /// <summary>How long callers still have to wait; zero when the breaker lets calls through.</summary>
    public TimeSpan RemainingOpen
    {
        get
        {
            lock (_gate)
            {
                return _openUntil is { } until && clock.UtcNow < until ? until - clock.UtcNow : TimeSpan.Zero;
            }
        }
    }

    /// <summary>
    /// Asks permission for one call. <see langword="false"/> while open; after the open period one caller gets a
    /// <see langword="true"/> (the trial) and the others keep waiting until that trial has reported. A trial nobody
    /// reports on — the caller found nothing to send, threw, or was cancelled — is forgotten after another
    /// <see cref="OpenFor"/>, so the next caller gets a trial of its own: until 2026-10-02 such a trial held the
    /// breaker shut for the life of the process, and an outbox that had claimed nothing on its one trial pass never
    /// sent again.
    /// </summary>
    public bool Allow()
    {
        lock (_gate)
        {
            if (_openUntil is null)
            {
                return true;
            }

            DateTimeOffset now = clock.UtcNow;
            if (now < _openUntil.Value)
            {
                return false;
            }

            if (_trialStartedAt is { } started && now < started + _openFor)
            {
                return false;
            }

            _trialStartedAt = now;
            return true;
        }
    }

    /// <summary>
    /// The caller that was given the trial had nothing to try (the outbox claimed no row): the trial goes back, so the
    /// next caller with something to send gets it at once instead of after <see cref="OpenFor"/>.
    /// </summary>
    public void Release()
    {
        lock (_gate)
        {
            _trialStartedAt = null;
        }
    }

    public void Succeeded()
    {
        lock (_gate)
        {
            _consecutiveFailures = 0;
            _openUntil = null;
            _trialStartedAt = null;
        }

        state?.Restore(Dependency);
    }

    /// <summary>Records one failure; returns <see langword="true"/> when this one opened the breaker.</summary>
    public bool Failed()
    {
        bool opened;
        lock (_gate)
        {
            _consecutiveFailures++;
            _trialStartedAt = null;
            opened = _consecutiveFailures >= Threshold && (_openUntil is null || clock.UtcNow >= _openUntil.Value);
            if (_consecutiveFailures >= Threshold)
            {
                _openUntil = clock.UtcNow + _openFor;
            }
        }

        state?.Degrade(Dependency, Dependencies.TextKey(Dependency));
        return opened;
    }
}

/// <summary>One breaker per dependency, shared by everything that talks to it (a job, a worker, an executor).</summary>
public sealed class Breakers(IClock clock, IServiceState state)
{
    private readonly ConcurrentDictionary<string, Breaker> _breakers = new(StringComparer.Ordinal);

    public Breaker For(string dependency)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dependency);
        return _breakers.GetOrAdd(dependency, code => new Breaker(code, clock, state));
    }

    /// <summary>Every breaker that has been asked for, for <c>/metrics</c> and the digest.</summary>
    public IReadOnlyList<Breaker> All => [.. _breakers.Values.OrderBy(static breaker => breaker.Dependency, StringComparer.Ordinal)];
}
