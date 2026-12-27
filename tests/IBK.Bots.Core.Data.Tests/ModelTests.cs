using System.Text.RegularExpressions;
using IBK.Bots.Core.Data.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace IBK.Bots.Core.Data.Tests;

/// <summary>
/// The model and the migrations, checked without a database: the naming convention of DB_SCHEMA, the guard against a
/// forgotten migration (plan/04 §7) and the SQL the initial migration produces.
/// </summary>
public sealed partial class ModelTests
{
    [Theory]
    [InlineData("TgBotId", "tg_bot_id")]
    [InlineData("Code", "code")]
    [InlineData("BotModules", "bot_modules")]
    [InlineData("PK_bots", "pk_bots")]
    [InlineData("IX_bot_modules_module_code", "ix_bot_modules_module_code")]
    [InlineData("HTMLParser", "html_parser")]
    [InlineData("already_snake", "already_snake")]
    [InlineData("Id2Name", "id2_name")]
    public void SnakeCaseConventionRewritesIdentifiers(string identifier, string expected) =>
        Assert.Equal(expected, SnakeCaseNamingConvention.ToSnakeCase(identifier));

    [Fact]
    public void EveryTableColumnAndKeyIsSnakeCase()
    {
        using CoreDbContext context = CreateContext();
        List<string> offenders = [];

        foreach (IEntityType entityType in context.Model.GetEntityTypes())
        {
            string table = entityType.GetTableName() ?? string.Empty;
            Check(table);
            StoreObjectIdentifier store = StoreObjectIdentifier.Table(table, entityType.GetSchema());
            foreach (IProperty property in entityType.GetProperties())
            {
                Check(property.GetColumnName(store) ?? string.Empty);
            }

            foreach (IKey key in entityType.GetKeys())
            {
                Check(key.GetName() ?? string.Empty);
            }

            foreach (IForeignKey foreignKey in entityType.GetForeignKeys())
            {
                Check(foreignKey.GetConstraintName() ?? string.Empty);
            }

            foreach (IIndex index in entityType.GetIndexes())
            {
                Check(index.GetDatabaseName() ?? string.Empty);
            }
        }

        Assert.Empty(offenders);

        void Check(string identifier)
        {
            if (identifier.Length > 0 && !SnakeCase().IsMatch(identifier))
            {
                offenders.Add(identifier);
            }
        }
    }

    /// <summary>plan/04 §7: a model change without a migration must fail the gate, not surprise the server.</summary>
    [Fact]
    public void ModelHasNoPendingChanges()
    {
        using CoreDbContext context = CreateContext();
        Assert.False(
            context.Database.HasPendingModelChanges(),
            "The model changed without a migration. Generate one (README, 'Database migrations') and commit it with the model change.");
    }

    [Fact]
    public void EverySchemaLivesInItsOwnMigrationsHistoryTable()
    {
        using CoreDbContext context = CreateContext();
        Assert.Equal(CoreDbContext.SchemaName, context.Model.GetDefaultSchema());
        Assert.Equal(0, CoreDbContext.Order);
        // Purge-only technical tables are deletable by the application; business tables never are (SECURITY §2).
        // A draft (part 08) is on the list because it is the middle of a sentence, not a record of anything; a
        // reminder delivery (part 10) because a claim that never became a message has to be given back; a report run
        // (part 19) because it is a cached file with an expiry date.
        Assert.Equal(
            ["user_objects", "tg_updates", "notifications", "dialog_drafts", "scheduled_jobs", "job_runs", "reminder_deliveries", "report_runs"],
            CoreDbContext.DeletableTables);

        // The tables without the delete guard are the ones a seeder keeps in step with the code (part 19 adds the
        // questions of a report, for the same reason part 04 added a bot's modules) and the partitioned log.
        Assert.Equal(["bot_modules", "app_log", "report_parameters"], CoreDbContext.UnprotectedTables);

        // And the rules themselves are neither: "delete" is their status column, and a report definition is the same.
        Assert.DoesNotContain("reminder_rules", CoreDbContext.DeletableTables);
        Assert.DoesNotContain("reports", CoreDbContext.DeletableTables);
        Assert.DoesNotContain("reports", CoreDbContext.UnprotectedTables);
    }

    /// <summary>The initial migration creates the registry, the check constraints and the forbid-delete trigger (SECURITY §2).</summary>
    [Fact]
    public void InitialMigrationCreatesTheRegistryAndTheForbidDeleteTrigger()
    {
        using CoreDbContext context = CreateContext();
        string script = context.GetService<IMigrator>().GenerateScript();

        Assert.Contains("CREATE TABLE core.modules", script, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE core.bots", script, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE core.bot_modules", script, StringComparison.Ordinal);
        Assert.Contains("CREATE OR REPLACE FUNCTION core.fn_forbid_delete()", script, StringComparison.Ordinal);
        Assert.Contains("CREATE OR REPLACE TRIGGER trg_bots_forbid_delete", script, StringComparison.Ordinal);
        Assert.Contains("CREATE OR REPLACE TRIGGER trg_modules_forbid_delete", script, StringComparison.Ordinal);
        Assert.Contains(CoreDataOptions.MigrationsHistoryTable, script, StringComparison.Ordinal);
        // bot_modules is synchronised from configuration, so it must stay deletable.
        Assert.DoesNotContain("trg_bot_modules_forbid_delete", script, StringComparison.Ordinal);
    }

    private static CoreDbContext CreateContext()
    {
        DbContextOptionsBuilder<CoreDbContext> builder = new();
        builder.ConfigureNpgsql("Host=localhost;Database=ibk_bots;Username=ibk_owner", CoreDbContext.SchemaName);
        return new CoreDbContext(builder.Options);
    }

    [GeneratedRegex("^[a-z][a-z0-9_]*$")]
    private static partial Regex SnakeCase();
}
