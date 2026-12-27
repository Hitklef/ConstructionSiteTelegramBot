using IBK.Bots.Core.Abstractions;

namespace IBK.Bots.Core.Readiness;

/// <summary>
/// Lock-free <see cref="IReadinessGate"/>: readers on the <c>/readyz</c> path see one immutable state object,
/// writers replace it atomically. Starts closed with the reason "starting".
/// </summary>
public sealed class ReadinessGate : IReadinessGate
{
    private static readonly State Ready = new(true, null);

    private State _state = new(false, "starting");

    public bool IsReady => Volatile.Read(ref _state).IsReady;

    public string? NotReadyReason => Volatile.Read(ref _state).Reason;

    public void MarkReady() => Volatile.Write(ref _state, Ready);

    public void MarkNotReady(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Volatile.Write(ref _state, new State(false, reason));
    }

    private sealed record State(bool IsReady, string? Reason);
}
