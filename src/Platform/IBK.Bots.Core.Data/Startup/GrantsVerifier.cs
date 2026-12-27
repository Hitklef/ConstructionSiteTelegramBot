using Microsoft.Extensions.Logging;
using Npgsql;

namespace IBK.Bots.Core.Data.Startup;

/// <summary>
/// Proves at startup that the application role really is least-privileged (SECURITY §2, plan/04 §5): inside a transaction that is
/// always rolled back, a <c>DELETE</c> on the probe table <c>core.bots</c> and a <c>CREATE TABLE</c> in <c>core</c> are attempted as
/// <c>ibk_runtime</c>; both must fail with <c>insufficient_privilege</c>. If either succeeds — wrong role in <c>Database:App</c>,
/// grants changed by hand — the process refuses to become ready and exits with code 2.
/// </summary>
public sealed partial class GrantsVerifier(IDatabaseConnections connections, IEnumerable<MigratableContextRegistration> contexts, ILogger<GrantsVerifier> logger)
{
    public const string ProbeTable = "bots";

    /// <summary>The audit of part 24: every table of a migrated schema that is not deletable or unprotected by design carries the forbid-delete trigger.</summary>
    private const string UnprotectedSql = """
        SELECT c.relname
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = @schema
          AND c.relkind IN ('r', 'p')
          AND c.relname NOT LIKE '\_\_%'
          AND NOT EXISTS (SELECT 1 FROM pg_inherits i WHERE i.inhrelid = c.oid)
          AND c.relname <> ALL (@except)
          AND NOT EXISTS (
              SELECT 1 FROM pg_trigger tg
              WHERE tg.tgrelid = c.oid AND NOT tg.tgisinternal AND tg.tgname = 'trg_' || c.relname || '_forbid_delete')
        ORDER BY c.relname
        """;

    /// <summary>SQLSTATE 42501.</summary>
    public const string InsufficientPrivilege = PostgresErrorCodes.InsufficientPrivilege;

    public async Task<GrantsVerification> VerifyAsync(CancellationToken cancellationToken)
    {
        NpgsqlDataSource runtime = connections.Runtime;
        await using NpgsqlConnection connection = await OpenAsync(runtime, cancellationToken);

        string? currentUser;
        await using (NpgsqlCommand who = new("SELECT current_user", connection))
        {
            currentUser = (string?)await who.ExecuteScalarAsync(cancellationToken);
        }

        bool deleteDenied = await IsDeniedAsync(connection, $"DELETE FROM {CoreDbContext.SchemaName}.{ProbeTable} WHERE false", cancellationToken);
        bool ddlDenied = await IsDeniedAsync(connection, $"CREATE TABLE {CoreDbContext.SchemaName}.__grants_probe (id integer)", cancellationToken);

        IReadOnlyList<string> unprotected = await UnprotectedTablesAsync(connection, cancellationToken);
        GrantsVerification verification = new(currentUser ?? "?", deleteDenied, ddlDenied, unprotected);
        if (!deleteDenied || !ddlDenied)
        {
            throw new DatabaseStartupException(
                $"Security check failed: the application connection (Database:App, role {verification.Role}) can " +
                $"{(deleteDenied ? string.Empty : "DELETE from core tables")}{(!deleteDenied && !ddlDenied ? " and " : string.Empty)}{(ddlDenied ? string.Empty : "run DDL")} — " +
                $"it must use {DatabaseRoles.Runtime} with the grants applied by the migrator (SECURITY §2). Refusing to start.");
        }

        if (unprotected.Count > 0)
        {
            throw new DatabaseStartupException(
                $"Security check failed: {unprotected.Count} business table(s) carry no forbid-delete trigger — {string.Join(", ", unprotected)}. " +
                "Every table that is not in the context's DeletableTables or UnprotectedTables must have it (SECURITY §2, part 24): add ForbidDeleteOn / ForbidDeleteOnAllTables to the migration. Refusing to start.");
        }

        LogVerified(logger, verification.Role);
        return verification;
    }

    /// <summary><c>schema.table</c> for every table of every migrated schema that should carry the trigger and does not.</summary>
    private async Task<IReadOnlyList<string>> UnprotectedTablesAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        List<string> missing = [];
        foreach (MigratableContextRegistration context in contexts.OrderBy(static registration => registration.Order))
        {
            string[] except = [.. context.DeletableTables, .. context.UnprotectedTables];
            await using NpgsqlCommand command = new(UnprotectedSql, connection);
            command.Parameters.AddWithValue("schema", context.Schema);
            command.Parameters.AddWithValue("except", except);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                missing.Add($"{context.Schema}.{reader.GetString(0)}");
            }
        }

        return missing;
    }

    private static async Task<NpgsqlConnection> OpenAsync(NpgsqlDataSource runtime, CancellationToken cancellationToken)
    {
        try
        {
            return await runtime.OpenConnectionAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is NpgsqlException or System.Net.Sockets.SocketException or TimeoutException)
        {
            throw new DatabaseStartupException(
                $"Cannot connect to PostgreSQL as the application ({DatabaseConnections.Describe(new NpgsqlConnectionStringBuilder(runtime.ConnectionString))}): {exception.Message} — check Database:App.",
                exception);
        }
    }

    /// <summary>Runs one statement in a transaction that is rolled back; true when PostgreSQL refused it for lack of privilege.</summary>
    private static async Task<bool> IsDeniedAsync(NpgsqlConnection connection, string statement, CancellationToken cancellationToken)
    {
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await using NpgsqlCommand command = new(statement, connection, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return false;
        }
        catch (PostgresException exception) when (exception.SqlState == InsufficientPrivilege)
        {
            return true;
        }
        finally
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Grants verified: role {Role} can neither DELETE from core tables nor run DDL; every business table carries the forbid-delete trigger")]
    private static partial void LogVerified(ILogger logger, string role);
}

/// <summary>Outcome of the startup grants probe.</summary>
/// <param name="Role">The database role of the application connection (<c>current_user</c>).</param>
/// <param name="DeleteDenied">A DELETE on <c>core.bots</c> was refused.</param>
/// <param name="DdlDenied">A CREATE TABLE in <c>core</c> was refused.</param>
/// <param name="UnprotectedTables">Business tables without the forbid-delete trigger (part 24); empty when all is well.</param>
public sealed record GrantsVerification(string Role, bool DeleteDenied, bool DdlDenied, IReadOnlyList<string> UnprotectedTables)
{
    public bool Passed => DeleteDenied && DdlDenied && UnprotectedTables.Count == 0;
}
