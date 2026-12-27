using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data;
using IBK.Bots.Core.Data.Entities;
using IBK.Bots.Core.Data.Migrations;
using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Testing.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Security.Tests.Database;

/// <summary>
/// SECURITY §2 against a real PostgreSQL, the part-24 audit: no business row can be deleted by the application role,
/// by a bug that goes through EF Core, or by the owner (the trigger); every business table carries the trigger and
/// the start-up verifier refuses one that does not; every vocabulary column refuses a word outside its list.
/// </summary>
public sealed class DatabaseProtectionTests
{
    [DatabaseFact]
    public async Task TheApplicationRoleCannotDeleteFromAnyBusinessTableAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(TheApplicationRoleCannotDeleteFromAnyBusinessTableAsync));
        NpgsqlDataSource runtime = harness.Services.GetRequiredService<IDatabaseConnections>().Runtime;
        await using NpgsqlConnection connection = await runtime.OpenConnectionAsync();

        foreach (string table in new[] { "objects", "users", "files", "ai_runs", "approvals", "audit_log", "settings", "counters" })
        {
            PostgresException refused = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connection, $"DELETE FROM core.{table}"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }

        PostgresException drop = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connection, "DROP TABLE core.objects"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, drop.SqlState);
        PostgresException truncate = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connection, "TRUNCATE core.users"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, truncate.SqlState);
    }

    /// <summary>plan/24 §7: "a DELETE attempted through EF by a bug is refused" — the wrong repository call, made on purpose.</summary>
    [DatabaseFact]
    public async Task ADeleteThroughEntityFrameworkIsRefusedAndTheRowStaysAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(ADeleteThroughEntityFrameworkIsRefusedAndTheRowStaysAsync));
        ObjectInfo site = (await harness.Objects.CreateAsync(new NewObject("DEL", "Delete me"), actorUserId: null)).Value;

        using IServiceScope scope = harness.Services.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        ConstructionObject row = await context.Objects.SingleAsync(candidate => candidate.Id == site.Id);
        context.Objects.Remove(row);

        DbUpdateException failure = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        PostgresException postgres = Assert.IsType<PostgresException>(failure.InnerException);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, postgres.SqlState);

        await using NpgsqlConnection owner = await harness.OpenOwnerAsync();
        await using NpgsqlCommand count = new("SELECT count(*) FROM core.objects WHERE id = @id", owner);
        count.Parameters.AddWithValue("id", site.Id);
        Assert.Equal(1L, await count.ExecuteScalarAsync());

        // And the owner, who has the grant, meets the trigger.
        PostgresException trigger = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(owner, $"DELETE FROM core.objects WHERE id = {site.Id}"));
        Assert.Equal(ForbidDelete.SqlState, trigger.SqlState);
    }

    /// <summary>plan/24 §4: "a test enumerates tables and asserts the presence of the forbid-delete trigger on business tables".</summary>
    [DatabaseFact]
    public async Task EveryBusinessTableCarriesTheForbidDeleteTriggerAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(EveryBusinessTableCarriesTheForbidDeleteTriggerAsync));
        await using NpgsqlConnection owner = await harness.OpenOwnerAsync();
        await using NpgsqlCommand command = new(
            """
            SELECT c.relname,
                   EXISTS (SELECT 1 FROM pg_trigger tg WHERE tg.tgrelid = c.oid AND NOT tg.tgisinternal AND tg.tgname = 'trg_' || c.relname || '_forbid_delete')
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'core' AND c.relkind IN ('r', 'p') AND c.relname NOT LIKE '\_\_%'
              AND NOT EXISTS (SELECT 1 FROM pg_inherits i WHERE i.inhrelid = c.oid)
            ORDER BY c.relname
            """,
            owner);
        Dictionary<string, bool> tables = [];
        await using (NpgsqlDataReader reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                tables[reader.GetString(0)] = reader.GetBoolean(1);
            }
        }

        HashSet<string> exempt = [.. CoreDbContext.DeletableTables, .. CoreDbContext.UnprotectedTables];
        Assert.True(tables.Count >= 25, $"only {tables.Count} tables found; the schema has more");
        Assert.All(tables, table => Assert.True(
            table.Value == !exempt.Contains(table.Key),
            table.Value ? $"core.{table.Key} is deletable by design but carries the trigger" : $"core.{table.Key} is a business table without the forbid-delete trigger"));

        // The verifier reaches the same conclusion at start-up.
        GrantsVerification verification = await harness.Services.GetRequiredService<GrantsVerifier>().VerifyAsync(CancellationToken.None);
        Assert.True(verification.Passed);
        Assert.Empty(verification.UnprotectedTables);
    }

    /// <summary>A business table that a later migration forgets to protect stops the process instead of going unnoticed.</summary>
    [DatabaseFact]
    public async Task TheVerifierRefusesToStartWithAnUnprotectedBusinessTableAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(TheVerifierRefusesToStartWithAnUnprotectedBusinessTableAsync));
        await using NpgsqlConnection owner = await harness.OpenOwnerAsync();
        await ExecuteAsync(owner, "CREATE TABLE core.forgotten_ledger (id bigint PRIMARY KEY, amount_kop bigint NOT NULL)");
        try
        {
            GrantsVerifier verifier = harness.Services.GetRequiredService<GrantsVerifier>();
            DatabaseStartupException refusal = await Assert.ThrowsAsync<DatabaseStartupException>(() => verifier.VerifyAsync(CancellationToken.None));
            Assert.Contains("core.forgotten_ledger", refusal.Message, StringComparison.Ordinal);
            Assert.Contains("ForbidDeleteOnAllTables", refusal.Message, StringComparison.Ordinal);

            // The bulk helper a module migration ends with protects it — and skips what is deletable by design.
            await ExecuteAsync(owner, ForbidDelete.AttachToAllSql("core", [.. CoreDbContext.DeletableTables, .. CoreDbContext.UnprotectedTables]));
            Assert.True((await verifier.VerifyAsync(CancellationToken.None)).Passed);
            await ExecuteAsync(owner, "INSERT INTO core.forgotten_ledger (id, amount_kop) VALUES (1, 100)");
            PostgresException trigger = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(owner, "DELETE FROM core.forgotten_ledger"));
            Assert.Equal(ForbidDelete.SqlState, trigger.SqlState);
        }
        finally
        {
            await ExecuteAsync(owner, "DROP TABLE core.forgotten_ledger");
        }
    }

    /// <summary>The constraints audit (plan/24 §4): a word outside a column's vocabulary, or a negative count, is refused by the database itself.</summary>
    [DatabaseFact]
    public async Task EveryVocabularyAndRangeIsEnforcedByACheckAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(EveryVocabularyAndRangeIsEnforcedByACheckAsync), bot: "main");
        await harness.Users.CreateAsync(new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman), actorUserId: null);
        await using NpgsqlConnection owner = await harness.OpenOwnerAsync();

        string[] attempts =
        [
            "INSERT INTO core.scheduled_jobs (module_code, kind, due_at, status, attempts, max_attempts, correlation_id, created_at) VALUES ('core', 'x', now(), 'bogus', 0, 5, gen_random_uuid(), now())",
            "INSERT INTO core.scheduled_jobs (module_code, kind, due_at, status, attempts, max_attempts, correlation_id, created_at) VALUES ('core', 'x', now(), 'scheduled', -1, 5, gen_random_uuid(), now())",
            "INSERT INTO core.notifications (bot_id, module_code, kind, payload, status, attempts, not_before, created_at) VALUES ((SELECT min(id) FROM core.bots), 'core', 'ack', '{}', 'bogus', 0, now(), now())",
            "INSERT INTO core.approvals (module_code, kind, subject_type, subject_id, requested_by, assigned_role, status, correlation_id, created_at) VALUES ('core', 'k', 's', 1, (SELECT min(id) FROM core.users), 'office', 'maybe', gen_random_uuid(), now())",
            "INSERT INTO core.reminder_rules (module_code, kind, scope_type, scope_id, time_local, days_of_week, only_if_missing, status, created_at, updated_at) VALUES ('core', 'k', 'galaxy', 1, '09:00', '{1}', false, 'active', now(), now())",
            "INSERT INTO core.files (module_code, kind, mime, bytes, upload_status, subject_label, page_no, file_date, created_at) VALUES ('core', 'photo', 'image/jpeg', -1, 'buffered', 'x', 1, current_date, now())",
            "INSERT INTO core.files (module_code, kind, mime, bytes, upload_status, subject_label, page_no, file_date, created_at) VALUES ('core', 'photo', 'image/jpeg', 1, 'uploaded', 'x', 1, current_date, now())",
            "INSERT INTO core.ai_runs (at, module_code, task_code, prompt_version, runtime, input_tokens, output_tokens, cost_usd, duration_ms, outcome, correlation_id) VALUES (now(), 'core', 't', 1, 'r', 1, 1, -0.5, 1, 'ok', gen_random_uuid())",
            "INSERT INTO core.counters (key, value, created_at) VALUES ('k', -1, now())",
        ];

        foreach (string attempt in attempts)
        {
            PostgresException refused = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(owner, attempt));
            Assert.True(refused.SqlState is PostgresErrorCodes.CheckViolation, $"{attempt} → {refused.SqlState}: {refused.MessageText}");
        }

        PostgresException status = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(owner, "INSERT INTO core.objects (code, name, status, request_seq, created_at) VALUES ('X1', 'x', 'demolished', 0, now())"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, status.SqlState);
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using NpgsqlCommand command = new(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
