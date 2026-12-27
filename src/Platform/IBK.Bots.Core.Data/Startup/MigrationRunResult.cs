namespace IBK.Bots.Core.Data.Startup;

/// <summary>What one run of the <see cref="DatabaseMigrator"/> did; printed by <c>--check-startup</c> and <c>--migrate-only</c>.</summary>
/// <param name="Contexts">One entry per migrated context, in migration order.</param>
/// <param name="RolesCreated">Roles that were missing and got created (normally none).</param>
/// <param name="Elapsed">Wall time from the lock request to the release.</param>
/// <param name="WaitedForLock">Whether another process held the advisory lock when this run asked for it.</param>
public sealed record MigrationRunResult(
    IReadOnlyList<ContextMigrationResult> Contexts,
    IReadOnlyList<string> RolesCreated,
    TimeSpan Elapsed,
    bool WaitedForLock)
{
    /// <summary>True when no context had a pending migration (the normal warm start).</summary>
    public bool NothingPending => Contexts.All(static context => context.Applied.Count == 0);

    public int AppliedCount => Contexts.Sum(static context => context.Applied.Count);

    public int TotalCount => Contexts.Sum(static context => context.Total);
}

/// <summary>Migration outcome of one context.</summary>
/// <param name="Name">The context type name.</param>
/// <param name="Schema">The schema it owns.</param>
/// <param name="Applied">Migrations applied by this run, in order.</param>
/// <param name="Total">Migrations recorded in the history table after the run.</param>
public sealed record ContextMigrationResult(string Name, string Schema, IReadOnlyList<string> Applied, int Total);
