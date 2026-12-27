using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace IBK.Bots.Core.Data.Startup;

/// <summary>
/// The three PostgreSQL roles (SECURITY §2, ARCHITECTURE §6). On a fresh compose volume <c>deploy/db/init/01-roles.sh</c> creates them
/// with passwords; on an already initialised database <see cref="EnsureAsync"/> (run by the migrator as <c>ibk_owner</c>, which has
/// <c>CREATEROLE</c>) creates the missing ones without a password and without LOGIN — the runbook's <c>ALTER ROLE … LOGIN PASSWORD</c>
/// one-liner completes them. The session settings below are the same in both places; a test keeps the script in step.
/// </summary>
public static partial class DatabaseRoles
{
    public const string Owner = "ibk_owner";
    public const string Runtime = "ibk_runtime";
    public const string ReportsReadOnly = "ibk_reports_ro";

    /// <summary>Session settings of the application role: a runaway statement, an idle transaction or a lock wait cannot pile up.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> RuntimeSettings { get; } =
    [
        new("statement_timeout", "10s"),
        new("idle_in_transaction_session_timeout", "30s"),
        new("lock_timeout", "5s"),
    ];

    /// <summary>Session settings of the report role: read-only transactions, short statements.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ReportsSettings { get; } =
    [
        new("default_transaction_read_only", "on"),
        new("statement_timeout", "5s"),
    ];

    /// <summary>Creates the roles that do not exist yet (NOLOGIN, no password) and applies their session settings.</summary>
    public static async Task<IReadOnlyList<string>> EnsureAsync(NpgsqlDataSource owner, ILogger logger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(logger);

        List<string> created = [];
        await using NpgsqlConnection connection = await owner.OpenConnectionAsync(cancellationToken);
        foreach ((string role, IReadOnlyList<KeyValuePair<string, string>> settings) in Managed())
        {
            await using NpgsqlCommand exists = new("SELECT 1 FROM pg_roles WHERE rolname = $1", connection);
            exists.Parameters.AddWithValue(role);
            if (await exists.ExecuteScalarAsync(cancellationToken) is not null)
            {
                continue;
            }

            await using NpgsqlCommand create = new(CreateRoleSql(role, settings), connection);
            await create.ExecuteNonQueryAsync(cancellationToken);
            created.Add(role);
            LogRoleCreated(logger, role);
        }

        return created;
    }

    /// <summary>The DDL for one role: constant identifiers only, so it is safe to compose as text.</summary>
    public static string CreateRoleSql(string role, IReadOnlyList<KeyValuePair<string, string>> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        RequireIdentifier(role);

        StringBuilder sql = new();
        sql.Append("CREATE ROLE ").Append(role).Append(" NOLOGIN;");
        foreach ((string setting, string value) in settings)
        {
            RequireIdentifier(setting);
            sql.Append(" ALTER ROLE ").Append(role).Append(" SET ").Append(setting).Append(" = '").Append(value.Replace("'", "''", StringComparison.Ordinal)).Append("';");
        }

        return sql.ToString();
    }

    /// <summary>Roles the owner manages (the owner itself is created by the init script or the DBA, never by the application).</summary>
    public static IEnumerable<(string Role, IReadOnlyList<KeyValuePair<string, string>> Settings)> Managed()
    {
        yield return (Runtime, RuntimeSettings);
        yield return (ReportsReadOnly, ReportsSettings);
    }

    /// <summary>Guards every identifier that is composed into SQL text (SECURITY §2: no SQL from strings — identifiers are constants).</summary>
    public static void RequireIdentifier(string identifier)
    {
        if (string.IsNullOrEmpty(identifier) || !Identifier().IsMatch(identifier))
        {
            throw new ArgumentException($"\"{identifier}\" is not a safe SQL identifier (lower case letters, digits and '_' only).", nameof(identifier));
        }
    }

    [GeneratedRegex("^[a-z_][a-z0-9_]{0,62}$")]
    private static partial Regex Identifier();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Database role {Role} did not exist and was created without LOGIN and password — set them (runbook) before that role is used")]
    private static partial void LogRoleCreated(ILogger logger, string role);
}
