using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Testing;

namespace IBK.Bots.Core.Data.Tests;

/// <summary>
/// The SQL the platform composes for roles and grants (SECURITY §2), and the deploy init script that has to create the very
/// same roles on a fresh compose volume — checked without a database so that a drift between the two fails the gate.
/// </summary>
public sealed class GrantsSqlTests
{
    [Fact]
    public void RuntimeGrantsGiveNoDeleteAndNoDdl()
    {
        string sql = DatabaseGrants.ForSchema(CoreDbContext.SchemaName, []);

        Assert.Contains("GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA core TO ibk_runtime;", sql, StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON ALL TABLES IN SCHEMA core FROM ibk_runtime, ibk_reports_ro;", sql, StringComparison.Ordinal);
        Assert.Contains("ALTER DEFAULT PRIVILEGES IN SCHEMA core GRANT SELECT, INSERT, UPDATE ON TABLES TO ibk_runtime;", sql, StringComparison.Ordinal);
        Assert.Contains($"REVOKE INSERT, UPDATE ON core.{CoreDataOptions.MigrationsHistoryTable} FROM ibk_runtime;", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("GRANT DELETE", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("CREATE", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void DeletableTablesGetDeleteForTheApplication()
    {
        string sql = DatabaseGrants.ForSchema(CoreDbContext.SchemaName, ["tg_updates"]);

        Assert.Contains("GRANT DELETE ON core.tg_updates TO ibk_runtime;", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsSchemaIsCreatedAndExecutableByTheReportRole()
    {
        string sql = DatabaseGrants.ForReportsSchema();

        Assert.Contains("CREATE SCHEMA IF NOT EXISTS reports;", sql, StringComparison.Ordinal);
        Assert.Contains("GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA reports TO ibk_reports_ro;", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("core; DROP TABLE x")]
    [InlineData("Core")]
    [InlineData("")]
    [InlineData("core\"")]
    public void AnIdentifierThatIsNotAPlainNameIsRefused(string identifier) =>
        Assert.Throws<ArgumentException>(() => DatabaseGrants.ForSchema(identifier, []));

    [Fact]
    public void ManagedRolesAreCreatedWithoutLoginAndWithTheirSessionSettings()
    {
        string sql = DatabaseRoles.CreateRoleSql(DatabaseRoles.Runtime, DatabaseRoles.RuntimeSettings);

        Assert.Contains("CREATE ROLE ibk_runtime NOLOGIN;", sql, StringComparison.Ordinal);
        Assert.Contains("ALTER ROLE ibk_runtime SET statement_timeout = '10s';", sql, StringComparison.Ordinal);
        Assert.Contains("ALTER ROLE ibk_runtime SET idle_in_transaction_session_timeout = '30s';", sql, StringComparison.Ordinal);
        Assert.Contains("ALTER ROLE ibk_runtime SET lock_timeout = '5s';", sql, StringComparison.Ordinal);
    }

    /// <summary>deploy/db/init/01-roles.sh runs once on a fresh volume; it must create the same roles with the same settings.</summary>
    [Fact]
    public void TheDeployInitScriptCreatesTheSameRolesWithTheSameSettings()
    {
        string script = File.ReadAllText(Path.Combine(RepositoryRoot.Find(), "deploy", "db", "init", "01-roles.sh"));

        foreach (string role in new[] { DatabaseRoles.Owner, DatabaseRoles.Runtime, DatabaseRoles.ReportsReadOnly })
        {
            Assert.Contains(role, script, StringComparison.Ordinal);
        }

        foreach ((string setting, string value) in DatabaseRoles.RuntimeSettings.Concat(DatabaseRoles.ReportsSettings))
        {
            Assert.Contains($"{setting} = '{value}'", script, StringComparison.Ordinal);
        }

        Assert.Contains("IBK_DB_OWNER_PASSWORD", script, StringComparison.Ordinal);
        Assert.Contains("IBK_DB_RUNTIME_PASSWORD", script, StringComparison.Ordinal);
        Assert.Contains("IBK_DB_REPORTS_PASSWORD", script, StringComparison.Ordinal);
    }
}
