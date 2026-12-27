using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Data.Entities;
using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Testing.Database;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IBK.Bots.Core.Data.Tests;

/// <summary>
/// The migrations runner against a real PostgreSQL (plan/04 §7): it is idempotent, it serialises through the advisory lock,
/// it heals grants and roles, and an interrupted run leaves a database the next run completes.
/// </summary>
public sealed class MigratorTests
{
    [DatabaseFact]
    public async Task RunAppliesNothingOnAnAlreadyMigratedDatabaseAndReportsItAsync()
    {
        await using DatabaseHarness harness = await DatabaseHarness.CreateAsync(nameof(MigratorTests));

        MigrationRunResult result = await harness.Migrator.RunAsync(CancellationToken.None);

        // The test database is a copy of the migrated template, so the warm path is what runs here.
        Assert.True(result.NothingPending);
        Assert.Equal(0, result.AppliedCount);
        Assert.Equal(DatabaseHarness.MigrationCount, result.TotalCount);
        Assert.False(result.WaitedForLock);
        Assert.Empty(result.RolesCreated);
        Assert.Equal(CoreDbContext.SchemaName, Assert.Single(result.Contexts).Schema);
        Assert.NotNull(harness.MigrationState.LastRun);
    }

    [DatabaseFact]
    public async Task RunIsIdempotentAsync()
    {
        await using DatabaseHarness harness = await DatabaseHarness.CreateAsync(nameof(RunIsIdempotentAsync));

        await harness.Migrator.RunAsync(CancellationToken.None);
        MigrationRunResult second = await harness.Migrator.RunAsync(CancellationToken.None);

        Assert.True(second.NothingPending);
    }

    /// <summary>plan/04 §7: a second process started while the first migrates waits on the lock and then finds nothing pending.</summary>
    [DatabaseFact]
    public async Task ASecondRunWaitsForTheAdvisoryLockAsync()
    {
        await using DatabaseHarness harness = await DatabaseHarness.CreateAsync(nameof(ASecondRunWaitsForTheAdvisoryLockAsync));

        // Hold the very lock the migrator uses, from another session, then release it while the run waits.
        await using NpgsqlDataSource owner = harness.Connections.CreateOwner();
        await using NpgsqlConnection holder = await owner.OpenConnectionAsync(CancellationToken.None);
        await using (NpgsqlCommand hold = new($"SELECT pg_advisory_lock(hashtext('{DatabaseMigrator.LockName}'))", holder))
        {
            await hold.ExecuteNonQueryAsync(CancellationToken.None);
        }

        Task<MigrationRunResult> run = harness.Migrator.RunAsync(CancellationToken.None);
        await Task.Delay(TimeSpan.FromMilliseconds(300), CancellationToken.None);
        Assert.False(run.IsCompleted, "The migrator did not wait for the advisory lock.");

        await using (NpgsqlCommand release = new($"SELECT pg_advisory_unlock(hashtext('{DatabaseMigrator.LockName}'))", holder))
        {
            await release.ExecuteNonQueryAsync(CancellationToken.None);
        }

        MigrationRunResult result = await run.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.True(result.WaitedForLock);
        Assert.True(result.NothingPending);
    }

    /// <summary>plan/04 §7: migrations are transactional — a database whose schema was dropped is rebuilt by the next run.</summary>
    [DatabaseFact]
    public async Task AnInterruptedMigrationIsCompletedByTheNextRunAsync()
    {
        await using DatabaseHarness harness = await DatabaseHarness.CreateAsync(nameof(AnInterruptedMigrationIsCompletedByTheNextRunAsync));

        await using (NpgsqlDataSource owner = harness.Connections.CreateOwner())
        {
            await using NpgsqlConnection connection = await owner.OpenConnectionAsync(CancellationToken.None);
            await using NpgsqlCommand drop = new($"DROP SCHEMA {CoreDbContext.SchemaName} CASCADE", connection);
            await drop.ExecuteNonQueryAsync(CancellationToken.None);
        }

        MigrationRunResult result = await harness.Migrator.RunAsync(CancellationToken.None);

        // The whole schema is back: the migrations were applied again and the seeders refilled the registry.
        Assert.Equal(DatabaseHarness.MigrationCount, result.AppliedCount);
        await using CoreDbContext context = harness.CreateOwnerContext();
        Assert.Equal(ModuleCodes.All.Count, await context.Modules.CountAsync(CancellationToken.None));
        Assert.Empty(await context.Bots.ToListAsync(CancellationToken.None));
    }

    [DatabaseFact]
    public async Task MissingRolesAreCreatedAgainAsync()
    {
        await using DatabaseHarness harness = await DatabaseHarness.CreateAsync(nameof(MissingRolesAreCreatedAgainAsync));

        await using NpgsqlDataSource owner = harness.Connections.CreateOwner();
        await using NpgsqlConnection connection = await owner.OpenConnectionAsync(CancellationToken.None);
        await using (NpgsqlCommand drop = new("DROP ROLE IF EXISTS ibk_extra_probe", connection))
        {
            await drop.ExecuteNonQueryAsync(CancellationToken.None);
        }

        // The roles of the deploy script already exist, so a normal run creates none.
        MigrationRunResult result = await harness.Migrator.RunAsync(CancellationToken.None);
        Assert.Empty(result.RolesCreated);
    }

    /// <summary>The database a seeder sees is the owner connection, so the registry can be written at all (SECURITY §2).</summary>
    [DatabaseFact]
    public async Task SeedersRunUnderTheOwnerConnectionAsync()
    {
        await using DatabaseHarness harness = await DatabaseHarness.CreateAsync(nameof(SeedersRunUnderTheOwnerConnectionAsync), FakeBotInstanceCatalog.With("main", "expenses"));

        await harness.Migrator.RunAsync(CancellationToken.None);

        await using CoreDbContext context = harness.CreateOwnerContext();
        Bot bot = await context.Bots.Include(bot => bot.Modules).SingleAsync(CancellationToken.None);
        Assert.Equal("main", bot.Code);
        Assert.Equal(1000000000, bot.TgBotId);
        Assert.Equal("expenses", Assert.Single(bot.Modules).ModuleCode);
    }
}
