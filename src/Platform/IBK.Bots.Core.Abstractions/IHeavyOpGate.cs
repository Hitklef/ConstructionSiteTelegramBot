namespace IBK.Bots.Core.Abstractions;

/// <summary>
/// The door in front of work that costs real resources — vision, an AI call, a Drive upload, a report render
/// (SECURITY §4). It does two different jobs with one call: it keeps a module from running more of them at once than
/// <c>module.max_heavy_ops</c> allows, by making the caller wait; and it refuses outright when one person already has
/// <c>flood.pending_heavy_per_user</c> of them in flight, because a person who sends thirty photos should be told to
/// wait for the first one rather than be served slowly at everyone else's expense.
/// Lives here, in the contracts, so that <c>IBK.Bots.Ai</c> can use it without knowing the platform (ARCHITECTURE §1).
/// </summary>
public interface IHeavyOpGate
{
    /// <summary>
    /// Waits for a slot of <paramref name="moduleCode"/> and takes it. Returns <see langword="null"/> at once — without
    /// waiting — when this person already has too many pending; the caller then tells them so in their own words.
    /// <see cref="HeavyOpCallers.Platform"/> as the person means the platform's own background work (an upload, a
    /// render): it takes a slot like everybody else and has no per-person cap, because there is no person to protect.
    /// Dispose the returned handle to give the slot back; forgetting to is a leak the gate cannot repair.
    /// </summary>
    Task<IDisposable?> TryAcquireAsync(string moduleCode, long telegramUserId, CancellationToken cancellationToken = default);

    /// <summary>How many heavy operations are running right now, for <c>/metrics</c> and the digest.</summary>
    int InFlight { get; }
}

/// <summary>The Telegram user ids that mean "nobody in particular" to the gate.</summary>
public static class HeavyOpCallers
{
    /// <summary>The platform itself — a job that nobody's tap started; Telegram never issues the id 0 to a person.</summary>
    public const long Platform = 0;
}
