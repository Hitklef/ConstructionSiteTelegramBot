namespace IBK.Bots.Core.Abstractions;

/// <summary>
/// One condition of <c>/readyz</c> besides the <see cref="IReadinessGate"/> (ARCHITECTURE §11): the database answers (part 04),
/// every enabled bot is polling (part 07). The endpoint asks every registered probe on each request, so a probe must be cheap —
/// cache the expensive part and refresh it at most every second.
/// </summary>
public interface IReadinessProbe
{
    /// <summary>Short name shown in the <c>/readyz</c> reason, e.g. <c>database</c>.</summary>
    string Name { get; }

    /// <summary><see langword="null"/> when healthy; otherwise one sentence saying what is wrong.</summary>
    ValueTask<string?> CheckAsync(CancellationToken cancellationToken);
}
