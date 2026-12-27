namespace IBK.Bots.Core.Abstractions.MasterData;

/// <summary>
/// "Where this person left off" per module (DB_SCHEMA §1.2 <c>core.user_module_state</c>): the last object they used —
/// offered as the first button so a foreman taps once instead of searching (UI_KIT) — and small per-user module
/// preferences (the last report parameters live under <see cref="ModuleCodes.Core"/>).
/// </summary>
public interface IUserModuleState
{
    /// <summary>The object this person last used in the module, if it still exists and they may still use it.</summary>
    Task<long?> GetLastObjectAsync(long userId, string moduleCode, CancellationToken cancellationToken = default);

    /// <summary>Remembers the object after a successful action; also refreshes "last used at".</summary>
    Task SetLastObjectAsync(long userId, string moduleCode, long objectId, CancellationToken cancellationToken = default);

    /// <summary>The module's small per-user state as stored JSON, or <see langword="null"/>.</summary>
    Task<string?> GetStateAsync(long userId, string moduleCode, CancellationToken cancellationToken = default);

    /// <summary>Replaces the module's per-user state (JSON); <see langword="null"/> clears it.</summary>
    Task SetStateAsync(long userId, string moduleCode, string? state, CancellationToken cancellationToken = default);
}

/// <summary>
/// Service-side sequences that are not per object (DB_SCHEMA §1.2 <c>core.counters</c>): the delivery number
/// <c>D-00012</c> and its kind. One statement per number, so two processes never hand out the same one.
/// </summary>
public interface ICounters
{
    /// <summary>The next value of this counter; the counter is created at 1 when it does not exist yet.</summary>
    Task<long> NextAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>The current value without consuming one (admin screens); 0 when the counter does not exist.</summary>
    Task<long> PeekAsync(string key, CancellationToken cancellationToken = default);
}
