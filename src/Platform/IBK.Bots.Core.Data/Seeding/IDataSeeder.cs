namespace IBK.Bots.Core.Data.Seeding;

/// <summary>
/// Idempotent data written on every start after all migrations (plan/04 §4, DB_SCHEMA §7): registry, roles, default settings,
/// report definitions, the first admin. Seeders run in <see cref="Order"/> under the owner connection, inside the migration lock.
/// Registered explicitly (<c>TryAddEnumerable</c>); each upserts by natural key and never deletes business rows.
/// </summary>
public interface IDataSeeder
{
    /// <summary>Lower first; the registry (modules, bots) is 0, so later seeders can reference it.</summary>
    int Order { get; }

    Task SeedAsync(ISeedingSession session, CancellationToken cancellationToken);
}
