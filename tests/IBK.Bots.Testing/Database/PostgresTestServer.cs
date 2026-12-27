using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Docker.DotNet;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Data;
using IBK.Bots.Core.Data.DependencyInjection;
using IBK.Bots.Core.Data.Seeding;
using IBK.Bots.Core.Data.Startup;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace IBK.Bots.Testing.Database;

/// <summary>
/// The PostgreSQL 17 server every database test runs against (plan/04 §4): a Testcontainers container started once per test
/// process, or the server named by <c>IBK_TEST_DATABASE</c> (a superuser connection string) when one is given — the agent's
/// sandbox has no container registry, the owner's machine has Docker. The three roles are created exactly as
/// <c>deploy/db/init/01-roles.sh</c> creates them, a template database is migrated once, and every test class gets its own
/// copy of it (<c>CREATE DATABASE … TEMPLATE</c>), which is milliseconds instead of a migration run.
/// Without Docker and without <c>IBK_TEST_DATABASE</c> the tests are skipped with a clear reason — never silently passed.
/// <c>IBK_TEST_DATABASE</c> must point at a server the tests may manage: they create the three roles (and set their
/// passwords) and create and drop databases on it — never the development compose database.
/// </summary>
public static class PostgresTestServer
{
    /// <summary>A superuser connection string to an existing server; set it when Docker is unavailable.</summary>
    public const string ExternalServerVariable = "IBK_TEST_DATABASE";

    public const string Image = "postgres:17-alpine";

    /// <summary>The template's name carries a fingerprint of the schema, so a model change never reuses an old template.</summary>
    public static string TemplateDatabase { get; } = $"ibk_test_template_{SchemaFingerprint()}";

    public const string OwnerPassword = "test_owner";
    public const string RuntimePassword = "test_runtime";
    public const string ReportsPassword = "test_reports";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static PostgreSqlContainer? _container;
    private static string? _adminConnectionString;
    private static bool _templateReady;

    /// <summary>True when database tests can run here (an external server is configured, or a Docker daemon answers).</summary>
    public static bool IsAvailable => UnavailableReason is null;

    /// <summary>Why database tests cannot run, or <see langword="null"/> when they can. Decided once per test process.</summary>
    public static string? UnavailableReason => Availability.Value;

    private static readonly Lazy<string?> Availability = new(Detect, LazyThreadSafetyMode.ExecutionAndPublication);

    private static string? ExternalServer =>
        Environment.GetEnvironmentVariable(ExternalServerVariable) is { Length: > 0 } value ? value : null;

    /// <summary>
    /// The daemon is pinged rather than guessed from a socket path: an installed-but-stopped Docker Desktop leaves its
    /// socket behind, and a test that cannot run must be skipped with a reason, never fail with a connection error.
    /// </summary>
    private static string? Detect()
    {
        if (ExternalServer is not null)
        {
            return null;
        }

        try
        {
            using DockerClient client = new DockerClientConfiguration().CreateClient();
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            client.System.PingAsync(timeout.Token).GetAwaiter().GetResult();
            return null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return $"No PostgreSQL for database tests: no Docker daemon for Testcontainers ({exception.GetType().Name}: {exception.Message}) " +
                   $"and {ExternalServerVariable} is not set (set it to a superuser connection string of a PostgreSQL server, or start Docker).";
        }
    }

    /// <summary>A database of this server, copied from the migrated template; drop it by disposing the result.</summary>
    public static async Task<TestDatabase> CreateDatabaseAsync(string purpose, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);

        string admin = await EnsureTemplateAsync(cancellationToken);
        string name = DatabaseName(purpose);
        await using (NpgsqlConnection connection = await OpenAsync(admin, cancellationToken))
        {
            await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)", cancellationToken);
            await ExecuteAsync(connection, $"CREATE DATABASE {name} TEMPLATE {TemplateDatabase} OWNER {DatabaseRoles.Owner}", cancellationToken);
        }

        return new TestDatabase(name, admin);
    }

    /// <summary>The connection string of one role to one database on this server.</summary>
    public static string ConnectionString(string adminConnectionString, string database, string role, string password)
    {
        NpgsqlConnectionStringBuilder builder = new(adminConnectionString)
        {
            Database = database,
            Username = role,
            Password = password,
            IncludeErrorDetail = true,
        };
        return builder.ConnectionString;
    }

    /// <summary>Starts the server (once), creates the three roles and migrates the template database (once).</summary>
    private static async Task<string> EnsureTemplateAsync(CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            _adminConnectionString ??= await StartServerAsync(cancellationToken);
            if (_templateReady)
            {
                return _adminConnectionString;
            }

            await using (NpgsqlConnection connection = await OpenAsync(_adminConnectionString, cancellationToken))
            {
                // One process at a time builds the template: test assemblies run in parallel against the same server.
                await ExecuteAsync(connection, "SELECT pg_advisory_lock(hashtext('ibk_test_template'))", cancellationToken);
                try
                {
                    await CreateRolesAsync(connection, cancellationToken);

                    // datistemplate is set last and is the "ready" marker: a database left behind by a failed setup is
                    // dropped and built again instead of being copied half-migrated.
                    if (!await ExistsAsync(connection, "SELECT 1 FROM pg_database WHERE datname = $1 AND datistemplate", TemplateDatabase, cancellationToken))
                    {
                        await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS {TemplateDatabase} WITH (FORCE)", cancellationToken);
                        await ExecuteAsync(connection, $"CREATE DATABASE {TemplateDatabase} OWNER {DatabaseRoles.Owner}", cancellationToken);
                        await MigrateTemplateAsync(_adminConnectionString, cancellationToken);
                        NpgsqlConnection.ClearAllPools();
                        await ExecuteAsync(connection, $"UPDATE pg_database SET datistemplate = true WHERE datname = '{TemplateDatabase}'", cancellationToken);
                    }

                    await ExecuteAsync(
                        connection,
                        $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{TemplateDatabase}' AND pid <> pg_backend_pid()",
                        cancellationToken);
                }
                finally
                {
                    await ExecuteAsync(connection, "SELECT pg_advisory_unlock(hashtext('ibk_test_template'))", cancellationToken);
                }
            }

            _templateReady = true;
            return _adminConnectionString;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<string> StartServerAsync(CancellationToken cancellationToken)
    {
        if (ExternalServer is { } external)
        {
            return external;
        }

        _container = new PostgreSqlBuilder()
            .WithImage(Image)
            .WithDatabase("postgres")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();
        await _container.StartAsync(cancellationToken);
        return _container.GetConnectionString();
    }

    /// <summary>The three roles of SECURITY §2 with test passwords and the session settings of the production init script.</summary>
    private static async Task CreateRolesAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await CreateRoleAsync(connection, DatabaseRoles.Owner, OwnerPassword, "CREATEROLE CREATEDB", [], cancellationToken);
        await CreateRoleAsync(connection, DatabaseRoles.Runtime, RuntimePassword, string.Empty, DatabaseRoles.RuntimeSettings, cancellationToken);
        await CreateRoleAsync(connection, DatabaseRoles.ReportsReadOnly, ReportsPassword, string.Empty, DatabaseRoles.ReportsSettings, cancellationToken);
    }

    private static async Task CreateRoleAsync(
        NpgsqlConnection connection,
        string role,
        string password,
        string attributes,
        IReadOnlyList<KeyValuePair<string, string>> settings,
        CancellationToken cancellationToken)
    {
        // The roles are the platform's own (SECURITY §2), so the test server owns them: created when missing, and their
        // password set on every run so that a re-used server (IBK_TEST_DATABASE) always matches these connection strings.
        if (await ExistsAsync(connection, "SELECT 1 FROM pg_roles WHERE rolname = $1", role, cancellationToken))
        {
            await ExecuteAsync(connection, $"ALTER ROLE {role} LOGIN PASSWORD '{password}' {attributes}", cancellationToken);
        }
        else
        {
            await ExecuteAsync(connection, $"CREATE ROLE {role} LOGIN PASSWORD '{password}' {attributes}", cancellationToken);
        }

        foreach ((string setting, string value) in settings)
        {
            await ExecuteAsync(connection, $"ALTER ROLE {role} SET {setting} = '{value}'", cancellationToken);
        }
    }

    /// <summary>Runs the real migrator (schema, roles, grants) against the template; seeders are left to the test or the Host.</summary>
    private static async Task MigrateTemplateAsync(string admin, CancellationToken cancellationToken)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.Configure<DatabaseOptions>(options =>
        {
            options.Migrations = ConnectionString(admin, TemplateDatabase, DatabaseRoles.Owner, OwnerPassword);
            options.App = ConnectionString(admin, TemplateDatabase, DatabaseRoles.Runtime, RuntimePassword);
            options.ReportsReadOnly = ConnectionString(admin, TemplateDatabase, DatabaseRoles.ReportsReadOnly, ReportsPassword);
        });
        services.AddCoreData();
        services.RemoveAll<IDataSeeder>();

        await using ServiceProvider provider = services.BuildServiceProvider();
        await provider.GetRequiredService<DatabaseMigrator>().RunAsync(cancellationToken);
    }

    /// <summary>
    /// Eight hex characters of the SQL the migrations produce: the template is rebuilt whenever the schema changes,
    /// and two checkouts with different schemas never share one on a long-lived server.
    /// </summary>
    private static string SchemaFingerprint()
    {
        DbContextOptionsBuilder<CoreDbContext> builder = new();
        builder.ConfigureNpgsql("Host=localhost;Database=ibk_bots;Username=ibk_owner", CoreDbContext.SchemaName);
        using CoreDbContext context = new(builder.Options);
        string script = context.GetService<IMigrator>().GenerateScript();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(script)))[..8].ToLowerInvariant();
    }

    private static string DatabaseName(string purpose)
    {
        string suffix = Guid.NewGuid().ToString("N")[..8];
        string sanitised = new([.. purpose.ToLowerInvariant().Select(static c => char.IsLetterOrDigit(c) ? c : '_')]);
        string name = $"ibk_t_{sanitised}_{suffix}";
        return name.Length <= 63 ? name : string.Concat(name.AsSpan(0, 54), suffix);
    }

    private static async Task<NpgsqlConnection> OpenAsync(string connectionString, CancellationToken cancellationToken)
    {
        NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = new(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<bool> ExistsAsync(NpgsqlConnection connection, string sql, string parameter, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = new(sql, connection);
        command.Parameters.AddWithValue(parameter);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    /// <summary>One database of the test server: the three role connection strings, a reset, and DROP on dispose.</summary>
    public sealed class TestDatabase(string name, string adminConnectionString) : IAsyncDisposable
    {
        public string Name => name;

        public string Migrations => ConnectionString(adminConnectionString, name, DatabaseRoles.Owner, OwnerPassword);

        public string App => ConnectionString(adminConnectionString, name, DatabaseRoles.Runtime, RuntimePassword);

        public string ReportsReadOnly => ConnectionString(adminConnectionString, name, DatabaseRoles.ReportsReadOnly, ReportsPassword);

        /// <summary>
        /// The server's superuser, connected to this database: what an operator with psql can do and no application
        /// role may — terminate a backend, inspect every session. Tests that simulate the server's own behaviour use it.
        /// </summary>
        public string Superuser => new NpgsqlConnectionStringBuilder(adminConnectionString) { Database = name }.ConnectionString;

        /// <summary>The three keys as the platform configuration spells them (<c>Database:Migrations</c>, …).</summary>
        public Dictionary<string, string?> ConfigurationKeys() => new(StringComparer.OrdinalIgnoreCase)
        {
            [$"{ConfigurationSections.Database}:{nameof(DatabaseOptions.Migrations)}"] = Migrations,
            [$"{ConfigurationSections.Database}:{nameof(DatabaseOptions.App)}"] = App,
            [$"{ConfigurationSections.Database}:{nameof(DatabaseOptions.ReportsReadOnly)}"] = ReportsReadOnly,
        };

        /// <summary>Empties every table of the given schemas (owner connection, so the forbid-delete triggers do not apply).</summary>
        public async Task TruncateAsync(params string[] schemas)
        {
            ArgumentNullException.ThrowIfNull(schemas);
            await using NpgsqlDataSource owner = NpgsqlDataSource.Create(Migrations);
            await using NpgsqlConnection connection = await owner.OpenConnectionAsync();
            string list = string.Join(", ", schemas.Select(static schema => $"'{schema}'"));
            await using NpgsqlCommand tables = new(
                $"SELECT format('%I.%I', schemaname, tablename) FROM pg_tables WHERE schemaname IN ({list}) AND tablename <> '{CoreDataOptions.MigrationsHistoryTable}'",
                connection);
            List<string> names = [];
            await using (NpgsqlDataReader reader = await tables.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    names.Add(reader.GetString(0));
                }
            }

            if (names.Count == 0)
            {
                return;
            }

            await using NpgsqlCommand truncate = new(
                string.Create(CultureInfo.InvariantCulture, $"TRUNCATE TABLE {string.Join(", ", names)} RESTART IDENTITY CASCADE"),
                connection);
            await truncate.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            NpgsqlConnection.ClearAllPools();
            await using NpgsqlConnection connection = new(adminConnectionString);
            await connection.OpenAsync();
            await using NpgsqlCommand drop = new($"DROP DATABASE IF EXISTS {name} WITH (FORCE)", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
