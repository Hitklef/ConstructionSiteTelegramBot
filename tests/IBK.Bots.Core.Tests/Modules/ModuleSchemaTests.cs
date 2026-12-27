using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Core.Tests.Modules;

/// <summary>
/// A03: a module's own schema, against a real PostgreSQL. What is being proved is the shape of the seam — the module
/// owns its tables, points at <c>core</c> without owning it, migrates after core and keeps its own migration history —
/// because that shape is what makes "removing a module removes nothing from core" true rather than hoped for.
/// </summary>
public sealed class ModuleSchemaTests
{
    [DatabaseFact]
    public async Task AModuleGetsItsOwnSchemaAndKeepsItsHandsOffCoreAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AModuleGetsItsOwnSchemaAndKeepsItsHandsOffCoreAsync),
            bot: "main",
            modules: [new ProbeModule()]);

        await using NpgsqlConnection connection = await harness.OpenOwnerAsync();

        // The module's schema, its table and its own migration history — beside core's, not inside it.
        Assert.True(await ExistsAsync(connection, "SELECT 1 FROM information_schema.tables WHERE table_schema = 'materials' AND table_name = 'notes'"));
        Assert.True(await ExistsAsync(connection, "SELECT 1 FROM information_schema.tables WHERE table_schema = 'materials' AND table_name = '__ef_migrations'"));
        Assert.True(await ExistsAsync(connection, "SELECT 1 FROM information_schema.tables WHERE table_schema = 'core' AND table_name = '__ef_migrations'"));

        // The core tables it references are core's: it did not create a copy of them in its own schema.
        Assert.False(await ExistsAsync(connection, "SELECT 1 FROM information_schema.tables WHERE table_schema = 'materials' AND table_name IN ('users', 'objects')"));

        // And the reference is a real foreign key into core, which is the whole point of the external mapping.
        Assert.True(await ExistsAsync(
            connection,
            """
            SELECT 1
            FROM information_schema.table_constraints AS c
            JOIN information_schema.constraint_column_usage AS u ON u.constraint_name = c.constraint_name
            WHERE c.table_schema = 'materials' AND c.table_name = 'notes' AND c.constraint_type = 'FOREIGN KEY'
              AND u.table_schema = 'core' AND u.table_name = 'users'
            """));
    }

    /// <summary>The module writes its own rows through its own context, on the application role, like any module will.</summary>
    [DatabaseFact]
    public async Task AModuleWritesItsOwnRowsAndCoreStillOwnsThePersonAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AModuleWritesItsOwnRowsAndCoreStillOwnsThePersonAsync),
            bot: "main",
            modules: [new ProbeModule()]);

        UserInfo person = (await harness.Users.CreateAsync(
            new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, TelegramUserId: 100), actorUserId: null)).Value;

        using (IServiceScope scope = harness.Services.CreateScope())
        {
            ProbeDbContext context = scope.ServiceProvider.GetRequiredService<ProbeDbContext>();
            context.Notes.Add(new ProbeNote { UserId = person.Id, Text = "12 мішків цементу" });
            await context.SaveChangesAsync();
        }

        using (IServiceScope scope = harness.Services.CreateScope())
        {
            ProbeDbContext context = scope.ServiceProvider.GetRequiredService<ProbeDbContext>();
            ProbeNote note = await context.Notes.AsNoTracking().SingleAsync();
            Assert.Equal(person.Id, note.UserId);
            Assert.Equal("12 мішків цементу", note.Text);
        }

        // A row that names a person who does not exist is refused by the database, not by a convention.
        using (IServiceScope scope = harness.Services.CreateScope())
        {
            ProbeDbContext context = scope.ServiceProvider.GetRequiredService<ProbeDbContext>();
            context.Notes.Add(new ProbeNote { UserId = person.Id + 9999, Text = "нікого" });
            DbUpdateException failure = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
            Assert.Contains("fk_notes_users_user_id", failure.InnerException?.Message ?? string.Empty, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A deployment whose migration fails halfway (part 21, runbook §5.1). EF runs a migration in a transaction and
    /// PostgreSQL takes DDL back with it, so the table the first half created is gone, no history row claims the
    /// migration ran, and what was stored before is as it was; the next start applies the migration whole. The probe
    /// module's migration is the one that fails: its first index collides with a name already taken in its schema.
    /// </summary>
    [DatabaseFact]
    public async Task AMigrationThatFailsHalfwayChangesNothingAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(AMigrationThatFailsHalfwayChangesNothingAsync));
        UserInfo person = (await harness.Users.CreateAsync(
            new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, TelegramUserId: 100), actorUserId: null)).Value;

        await using NpgsqlConnection connection = await harness.OpenOwnerAsync();
        long coreHistory = await CountAsync(connection, "SELECT count(*) FROM core.__ef_migrations");
        await ExecuteAsync(connection, "CREATE SCHEMA materials; CREATE TABLE materials.blocker (id int); CREATE INDEX ix_notes_object_id ON materials.blocker (id);");

        await using NpgsqlDataSource owner = NpgsqlDataSource.Create(harness.OwnerConnectionString);
        await using (ProbeDbContext probe = Data.DependencyInjection.CoreDataServiceCollectionExtensions.CreateOn<ProbeDbContext>(harness.Services, owner))
        {
            Exception? failure = await Record.ExceptionAsync(() => probe.Database.MigrateAsync());
            PostgresException collision = Assert.IsType<PostgresException>(Chain(failure).OfType<PostgresException>().FirstOrDefault());
            Assert.Equal(PostgresErrorCodes.DuplicateTable, collision.SqlState);
            Assert.Contains("ix_notes_object_id", collision.MessageText, StringComparison.Ordinal); // after CREATE TABLE notes
        }

        // The table the migration had already created went with it, and nothing records the migration as applied.
        Assert.False(await ExistsAsync(connection, "SELECT 1 FROM information_schema.tables WHERE table_schema = 'materials' AND table_name = 'notes'"));
        Assert.Equal(0, await ProbeHistoryAsync(connection));

        // What was there before is untouched: the person, and core's own history.
        Assert.Equal("Петро Прораб", await ScalarAsync(connection, $"SELECT full_name FROM core.users WHERE id = {person.Id}"));
        Assert.Equal(coreHistory, await CountAsync(connection, "SELECT count(*) FROM core.__ef_migrations"));

        // With the collision gone, the next start applies the migration whole.
        await ExecuteAsync(connection, "DROP TABLE materials.blocker;");
        await using (ProbeDbContext probe = Data.DependencyInjection.CoreDataServiceCollectionExtensions.CreateOn<ProbeDbContext>(harness.Services, owner))
        {
            await probe.Database.MigrateAsync();
        }

        Assert.True(await ExistsAsync(connection, "SELECT 1 FROM information_schema.tables WHERE table_schema = 'materials' AND table_name = 'notes'"));
        Assert.Equal(1, await ProbeHistoryAsync(connection));
        Assert.Equal("Петро Прораб", await ScalarAsync(connection, $"SELECT full_name FROM core.users WHERE id = {person.Id}"));
    }

    /// <summary>Core migrates first, always: a module's foreign keys need core's tables to exist already (plan/04 §4).</summary>
    [Fact]
    public void AModuleSchemaMigratesAfterCore()
    {
        Assert.Equal(0, Data.CoreDbContext.Order);
        Assert.True(ProbeDbContext.Order >= Data.External.ModuleDbContextBase.FirstModuleOrder);
        Assert.Equal(ModuleCodes.Materials, ProbeDbContext.Schema);

        // Nothing in a module's schema is technical, so nothing there is the application's to delete (SECURITY §2).
        Assert.Empty(ProbeDbContext.DeletableTables);
    }

    private static async Task<bool> ExistsAsync(NpgsqlConnection connection, string sql)
    {
        await using NpgsqlCommand command = new(sql, connection);
        return await command.ExecuteScalarAsync() is not null;
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection connection, string sql)
    {
        await using NpgsqlCommand command = new(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private static async Task<long> CountAsync(NpgsqlConnection connection, string sql) => (long)(await ScalarAsync(connection, sql))!;

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using NpgsqlCommand command = new(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The probe module's history rows; none while its history table does not exist yet.</summary>
    private static async Task<long> ProbeHistoryAsync(NpgsqlConnection connection) =>
        await ScalarAsync(connection, "SELECT to_regclass('materials.__ef_migrations') IS NOT NULL") is true
            ? await CountAsync(connection, "SELECT count(*) FROM materials.__ef_migrations")
            : 0;

    private static IEnumerable<Exception> Chain(Exception? exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            yield return current;
        }
    }
}
