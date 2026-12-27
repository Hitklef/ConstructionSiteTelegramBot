namespace IBK.Bots.Core.Data.Startup;

/// <summary>
/// A <see cref="Microsoft.EntityFrameworkCore.DbContext"/> the <see cref="DatabaseMigrator"/> migrates on start (plan/04 §4):
/// one context per schema, migrated in <see cref="Order"/> — core = 0, modules ≥ 10, because module migrations create foreign
/// keys to <c>core</c> tables. Each context keeps its own history table <c>"&lt;schema&gt;"."__ef_migrations"</c>.
/// Registered with <see cref="DependencyInjection.CoreDataServiceCollectionExtensions.AddMigratableContext{TContext}"/>.
/// </summary>
public interface IMigratableContext
{
    /// <summary>Migration order; lower first.</summary>
    static abstract int Order { get; }

    /// <summary>The schema this context owns (<c>core</c>, <c>expenses</c>, …).</summary>
    static abstract string Schema { get; }

    /// <summary>
    /// The tables of this schema the application may <c>DELETE</c> from: the technical ones a purge job empties
    /// (DB_SCHEMA header) and the link tables an admin edits (<c>user_objects</c>). Every other table gets
    /// <c>SELECT, INSERT, UPDATE</c> only and carries the forbid-delete trigger. Bare table names, without schema.
    /// </summary>
    static abstract IReadOnlyList<string> DeletableTables { get; }

    /// <summary>
    /// Business tables that carry no forbid-delete trigger on purpose, beyond <see cref="DeletableTables"/> — the
    /// start-up audit of part 24 (<c>GrantsVerifier</c>) expects the trigger on every other table of the schema. Core
    /// names <c>bot_modules</c> (the seeder synchronises it) and the partitioned <c>app_log</c> (its partitions are
    /// dropped, never deleted from). A module normally leaves this empty.
    /// </summary>
    static virtual IReadOnlyList<string> UnprotectedTables => [];
}
