using Xunit;

namespace IBK.Bots.Testing.Database;

/// <summary>
/// One PostgreSQL database per test class for tests that do not start the Host themselves (a child process, a migrator).
/// Without a database server nothing is created and <see cref="SkipReason"/> explains why; the tests carry
/// <see cref="DatabaseFactAttribute"/> and are skipped with the same reason.
/// </summary>
public class PostgresDatabaseFixture : IAsyncLifetime
{
    private PostgresTestServer.TestDatabase? _database;

    /// <summary>The database of this test class; throws when the server was unavailable (the tests are skipped then).</summary>
    public PostgresTestServer.TestDatabase Database =>
        _database ?? throw new InvalidOperationException(SkipReason ?? "The fixture has not been initialised.");

    public string? SkipReason { get; private set; }

    /// <summary>The three connection strings as command-line arguments for a child Host process.</summary>
    public IEnumerable<string> CommandLineArguments() =>
        Database.ConfigurationKeys().Select(pair => $"--{pair.Key}={pair.Value}");

    public virtual async Task InitializeAsync()
    {
        if (!PostgresTestServer.IsAvailable)
        {
            SkipReason = PostgresTestServer.UnavailableReason;
            return;
        }

        _database = await PostgresTestServer.CreateDatabaseAsync(GetType().Name);
    }

    public virtual async Task DisposeAsync()
    {
        if (_database is not null)
        {
            await _database.DisposeAsync();
            _database = null;
        }
    }
}
