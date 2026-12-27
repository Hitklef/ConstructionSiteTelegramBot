using System.Globalization;
using System.Text;
using Npgsql;

namespace IBK.Bots.Core.Data.Startup;

/// <summary>
/// Least privilege, enforced by PostgreSQL (SECURITY §2): after every migration run the owner (re)applies the grants of every
/// schema — <c>ibk_runtime</c> may SELECT, INSERT and UPDATE (DELETE only on the tables a context declares deletable,
/// never DDL, never TRUNCATE), <c>ibk_reports_ro</c> may SELECT and execute the <c>reports</c> functions. Default privileges cover
/// tables the next migration creates; the explicit statements heal a grant that was changed by hand. Idempotent, a few
/// milliseconds; identifiers are code constants checked by <see cref="DatabaseRoles.RequireIdentifier"/>.
/// </summary>
public static class DatabaseGrants
{
    public const string ReportsSchema = "reports";

    public static async Task ApplyAsync(NpgsqlDataSource owner, IEnumerable<MigratableContextRegistration> contexts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(contexts);

        StringBuilder sql = new();
        foreach (MigratableContextRegistration context in contexts)
        {
            sql.Append(ForSchema(context.Schema, context.DeletableTables));
        }

        sql.Append(ForReportsSchema());

        await using NpgsqlConnection connection = await owner.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(sql.ToString(), connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>The grant statements of one data schema (<c>core</c>, <c>expenses</c>, …).</summary>
    public static string ForSchema(string schema, IReadOnlyList<string> deletableTables)
    {
        DatabaseRoles.RequireIdentifier(schema);
        ArgumentNullException.ThrowIfNull(deletableTables);

        const string runtime = DatabaseRoles.Runtime;
        const string reports = DatabaseRoles.ReportsReadOnly;
        StringBuilder sql = new();
        sql.Append(CultureInfo.InvariantCulture, $"GRANT USAGE ON SCHEMA {schema} TO {runtime}, {reports};\n");
        sql.Append(CultureInfo.InvariantCulture, $"REVOKE ALL ON ALL TABLES IN SCHEMA {schema} FROM {runtime}, {reports};\n");
        sql.Append(CultureInfo.InvariantCulture, $"GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA {schema} TO {runtime};\n");
        sql.Append(CultureInfo.InvariantCulture, $"GRANT SELECT ON ALL TABLES IN SCHEMA {schema} TO {reports};\n");
        sql.Append(CultureInfo.InvariantCulture, $"GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA {schema} TO {runtime};\n");
        sql.Append(CultureInfo.InvariantCulture, $"GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA {schema} TO {runtime};\n");
        // The migrations history is written by the owner only; the application must not be able to fake an applied migration.
        sql.Append(CultureInfo.InvariantCulture, $"REVOKE INSERT, UPDATE ON {schema}.{CoreDataOptions.MigrationsHistoryTable} FROM {runtime};\n");
        foreach (string table in deletableTables)
        {
            DatabaseRoles.RequireIdentifier(table);
            sql.Append(CultureInfo.InvariantCulture, $"GRANT DELETE ON {schema}.{table} TO {runtime};\n");
        }

        sql.Append(CultureInfo.InvariantCulture, $"ALTER DEFAULT PRIVILEGES IN SCHEMA {schema} GRANT SELECT, INSERT, UPDATE ON TABLES TO {runtime};\n");
        sql.Append(CultureInfo.InvariantCulture, $"ALTER DEFAULT PRIVILEGES IN SCHEMA {schema} GRANT SELECT ON TABLES TO {reports};\n");
        sql.Append(CultureInfo.InvariantCulture, $"ALTER DEFAULT PRIVILEGES IN SCHEMA {schema} GRANT USAGE, SELECT ON SEQUENCES TO {runtime};\n");
        sql.Append(CultureInfo.InvariantCulture, $"ALTER DEFAULT PRIVILEGES IN SCHEMA {schema} GRANT EXECUTE ON FUNCTIONS TO {runtime};\n");
        return sql.ToString();
    }

    /// <summary>The <c>reports</c> schema (functions only, DB_SCHEMA §5): created empty in part 04, executed by the report role.</summary>
    public static string ForReportsSchema()
    {
        const string runtime = DatabaseRoles.Runtime;
        const string reports = DatabaseRoles.ReportsReadOnly;
        return $"""
            CREATE SCHEMA IF NOT EXISTS {ReportsSchema};
            GRANT USAGE ON SCHEMA {ReportsSchema} TO {runtime}, {reports};
            GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA {ReportsSchema} TO {reports};
            ALTER DEFAULT PRIVILEGES IN SCHEMA {ReportsSchema} GRANT EXECUTE ON FUNCTIONS TO {reports};

            """;
    }
}
