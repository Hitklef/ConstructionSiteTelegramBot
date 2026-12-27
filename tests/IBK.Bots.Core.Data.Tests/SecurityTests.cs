using IBK.Bots.Core.Data.Entities;
using IBK.Bots.Core.Data.Migrations;
using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Testing.Database;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IBK.Bots.Core.Data.Tests;

/// <summary>
/// What SECURITY §2 promises the owner, proved against a real PostgreSQL: the application role cannot delete business rows
/// or change the schema, the forbid-delete trigger stops even the owner, and the startup verifier refuses a wrong role.
/// </summary>
public sealed class SecurityTests
{
    [DatabaseFact]
    public async Task TheApplicationRoleCannotDeleteOrRunDdlAsync()
    {
        await using DatabaseHarness harness = await DatabaseHarness.CreateAsync(nameof(SecurityTests), FakeBotInstanceCatalog.With("main", "expenses"));
        await harness.Migrator.RunAsync(CancellationToken.None);

        await using NpgsqlConnection runtime = await harness.Connections.Runtime.OpenConnectionAsync(CancellationToken.None);

        PostgresException delete = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(runtime, "DELETE FROM core.bots"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, delete.SqlState);

        PostgresException ddl = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(runtime, "CREATE TABLE core.intruder (id integer)"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ddl.SqlState);

        PostgresException drop = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(runtime, "DROP TABLE core.bots"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, drop.SqlState);

        PostgresException truncate = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(runtime, "TRUNCATE TABLE core.bots"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, truncate.SqlState);

        PostgresException history = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(runtime, $"INSERT INTO core.\"{CoreDataOptions.MigrationsHistoryTable}\" (\"MigrationId\", \"ProductVersion\") VALUES ('99999999999999_Fake', '10.0.0')"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, history.SqlState);
    }

    [DatabaseFact]
    public async Task TheApplicationRoleReadsAndWritesItsTablesAsync()
    {
        await using DatabaseHarness harness = await DatabaseHarness.CreateAsync(nameof(TheApplicationRoleReadsAndWritesItsTablesAsync), FakeBotInstanceCatalog.With("main", "expenses"));
        await harness.Migrator.RunAsync(CancellationToken.None);

        await using CoreDbContext context = harness.CreateRuntimeContext();
        Bot bot = await context.Bots.SingleAsync(CancellationToken.None);
        bot.Name = "renamed by the application";
        await context.SaveChangesAsync(CancellationToken.None);

        await using CoreDbContext reread = harness.CreateRuntimeContext();
        Assert.Equal("renamed by the application", (await reread.Bots.SingleAsync(CancellationToken.None)).Name);
    }

    /// <summary>The trigger is defence in depth: even <c>ibk_owner</c> cannot delete a business row (SECURITY §2).</summary>
    [DatabaseFact]
    public async Task TheForbidDeleteTriggerStopsEvenTheOwnerAsync()
    {
        await using DatabaseHarness harness = await DatabaseHarness.CreateAsync(nameof(TheForbidDeleteTriggerStopsEvenTheOwnerAsync), FakeBotInstanceCatalog.With("main", "expenses"));
        await harness.Migrator.RunAsync(CancellationToken.None);

        await using NpgsqlDataSource owner = harness.Connections.CreateOwner();
        await using NpgsqlConnection connection = await owner.OpenConnectionAsync(CancellationToken.None);

        PostgresException bots = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connection, "DELETE FROM core.bots"));
        Assert.Equal(ForbidDelete.SqlState, bots.SqlState);

        PostgresException modules = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connection, "DELETE FROM core.modules"));
        Assert.Equal(ForbidDelete.SqlState, modules.SqlState);

        // bot_modules follows the configured module list, so the seeder must be able to remove a row there.
        await ExecuteAsync(connection, "DELETE FROM core.bot_modules");
    }

    [DatabaseFact]
    public async Task TheGrantsVerifierPassesForTheRuntimeRoleAsync()
    {
        await using DatabaseHarness harness = await DatabaseHarness.CreateAsync(nameof(TheGrantsVerifierPassesForTheRuntimeRoleAsync));
        await harness.Migrator.RunAsync(CancellationToken.None);

        GrantsVerification verification = await harness.GrantsVerifier.VerifyAsync(CancellationToken.None);

        Assert.True(verification.Passed);
        Assert.Equal(DatabaseRoles.Runtime, verification.Role);
    }

    /// <summary>A <c>Database:App</c> that points at the owner (or any privileged role) must stop the process (plan/04 §5).</summary>
    [DatabaseFact]
    public async Task TheGrantsVerifierRefusesAPrivilegedApplicationRoleAsync()
    {
        await using DatabaseHarness harness = await DatabaseHarness.CreateAsync(nameof(TheGrantsVerifierRefusesAPrivilegedApplicationRoleAsync));
        await harness.Migrator.RunAsync(CancellationToken.None);

        await using DatabaseHarness misconfigured = await DatabaseHarness.CreateAsync(nameof(TheGrantsVerifierRefusesAPrivilegedApplicationRoleAsync) + "_owner");
        await misconfigured.Migrator.RunAsync(CancellationToken.None);

        GrantsVerifier verifier = new(
            new OwnerAsApplicationConnections(misconfigured.Connections, misconfigured.Database.Migrations),
            [],
            Microsoft.Extensions.Logging.Abstractions.NullLogger<GrantsVerifier>.Instance);

        DatabaseStartupException failure = await Assert.ThrowsAsync<DatabaseStartupException>(() => verifier.VerifyAsync(CancellationToken.None));
        Assert.Contains("Database:App", failure.Message, StringComparison.Ordinal);
        Assert.Contains(DatabaseRoles.Runtime, failure.Message, StringComparison.Ordinal);
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using NpgsqlCommand command = new(sql, connection);
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    /// <summary>A wrong configuration: the application pool opened with the owner's connection string.</summary>
    private sealed class OwnerAsApplicationConnections(IDatabaseConnections inner, string ownerConnectionString) : IDatabaseConnections, IDisposable
    {
        private readonly NpgsqlDataSource _runtime = NpgsqlDataSource.Create(ownerConnectionString);

        public NpgsqlDataSource Runtime => _runtime;

        public NpgsqlDataSource CreateOwner() => inner.CreateOwner();

        public NpgsqlDataSource CreateReportsReadOnly() => inner.CreateReportsReadOnly();

        public string Describe(string connectionString) => inner.Describe(connectionString);

        public void Dispose() => _runtime.Dispose();
    }
}
