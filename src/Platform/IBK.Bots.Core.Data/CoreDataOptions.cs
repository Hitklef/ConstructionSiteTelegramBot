using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace IBK.Bots.Core.Data;

/// <summary>
/// The one place where a <see cref="DbContextOptionsBuilder"/> is configured for PostgreSQL (plan/04 §4): the Npgsql provider,
/// the per-schema migrations history table and the logger. Used for the runtime contexts, the migrator's owner-bound contexts
/// and the design-time factory, so every path builds the same model.
/// </summary>
public static class CoreDataOptions
{
    public const string MigrationsHistoryTable = "__ef_migrations";

    public static DbContextOptionsBuilder ConfigureNpgsql(
        this DbContextOptionsBuilder builder,
        NpgsqlDataSource dataSource,
        string schema,
        ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);

        builder.UseNpgsql(dataSource, npgsql => npgsql.MigrationsHistoryTable(MigrationsHistoryTable, schema));
        // On a fresh database EF probes the history table before creating it and logs the expected failure as an error.
        // Every command failure that matters throws and is reported by our own code, so this event belongs in Debug.
        builder.ConfigureWarnings(warnings => warnings.Log((RelationalEventId.CommandError, LogLevel.Debug)));
        if (loggerFactory is not null)
        {
            builder.UseLoggerFactory(loggerFactory);
        }

        return builder;
    }

    /// <summary>Design-time variant (<c>dotnet ef</c>): a connection string, no data source, no logger.</summary>
    public static DbContextOptionsBuilder ConfigureNpgsql(this DbContextOptionsBuilder builder, string connectionString, string schema)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);

        return builder.UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable(MigrationsHistoryTable, schema));
    }
}
