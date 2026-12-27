namespace IBK.Bots.Core.Abstractions;

/// <summary>
/// Whether the process may receive work. <c>/readyz</c> answers 200 only while <see cref="IsReady"/> is true;
/// the start sequence (ARCHITECTURE §2) opens the gate after migrations, cache warm-up and bot start,
/// and closes it again when shutdown begins so that a draining process is taken out of rotation.
/// </summary>
public interface IReadinessGate
{
    bool IsReady { get; }

    /// <summary>Why the process is not ready (startup stage or shutdown); <see langword="null"/> while ready.</summary>
    string? NotReadyReason { get; }

    void MarkReady();

    void MarkNotReady(string reason);
}
