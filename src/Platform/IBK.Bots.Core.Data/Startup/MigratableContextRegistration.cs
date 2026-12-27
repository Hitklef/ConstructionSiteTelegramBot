using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IBK.Bots.Core.Data.Startup;

/// <summary>What the migrator knows about one registered context: order, schema, purge tables and how to build it on a given connection.</summary>
public sealed class MigratableContextRegistration
{
    public MigratableContextRegistration(
        Type contextType,
        int order,
        string schema,
        IReadOnlyList<string> deletableTables,
        Func<IServiceProvider, NpgsqlDataSource, DbContext> factory,
        IReadOnlyList<string>? unprotectedTables = null)
    {
        ArgumentNullException.ThrowIfNull(contextType);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentNullException.ThrowIfNull(deletableTables);
        ArgumentNullException.ThrowIfNull(factory);

        ContextType = contextType;
        Order = order;
        Schema = schema;
        DeletableTables = deletableTables;
        Factory = factory;
        UnprotectedTables = unprotectedTables ?? [];
    }

    public Type ContextType { get; }

    public int Order { get; }

    public string Schema { get; }

    public IReadOnlyList<string> DeletableTables { get; }

    /// <summary>Tables without the forbid-delete trigger by design (<see cref="IMigratableContext.UnprotectedTables"/>).</summary>
    public IReadOnlyList<string> UnprotectedTables { get; }

    /// <summary>Builds the context bound to the given data source (the owner data source while migrating).</summary>
    public Func<IServiceProvider, NpgsqlDataSource, DbContext> Factory { get; }

    public string Name => ContextType.Name;
}
