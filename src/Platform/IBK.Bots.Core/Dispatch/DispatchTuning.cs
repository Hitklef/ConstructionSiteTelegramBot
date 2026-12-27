namespace IBK.Bots.Core.Dispatch;

/// <summary>
/// The dispatcher's timings, in one place. They are not settings — an admin has no business changing how long the
/// polling loop waits before restarting — and they are not constants either, because a test that has to wait a real
/// second for every assertion is a test nobody runs. One record, registered as a singleton, replaced in tests.
/// </summary>
public sealed record DispatchTuning
{
    /// <summary>How often the outbox worker takes a pass; also the per-chat spacing, because a pass takes one row per chat.</summary>
    public TimeSpan NotificationPass { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long an album is collected before it is delivered as one update (plan/07 §4).</summary>
    public TimeSpan MediaGroupWindow { get; init; } = MediaGroupCollector.DefaultWindow;

    /// <summary>The first wait after a polling loop fails; it doubles up to <see cref="PollingMaximumRetry"/>.</summary>
    public TimeSpan PollingFirstRetry { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait between restarts of a polling loop (plan/07 §4).</summary>
    public TimeSpan PollingMaximumRetry { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How often the flood guard forgets accounts that have gone quiet.</summary>
    public TimeSpan Sweep { get; init; } = TimeSpan.FromMinutes(1);
}
