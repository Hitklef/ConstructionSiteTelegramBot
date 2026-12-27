using IBK.Bots.Core.Data.Readiness;
using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Testing.Database;
using Npgsql;

namespace IBK.Bots.Core.Data.Tests;

/// <summary>The two readiness conditions part 04 adds to <c>/readyz</c> (ARCHITECTURE §11).</summary>
public sealed class DatabaseProbeTests
{
    [Fact]
    public async Task MigrationsAreNotReadyUntilTheMigratorHasRunAsync()
    {
        MigrationState state = new();
        Assert.False(state.Completed);
        Assert.Equal("database migrations have not completed", await state.CheckAsync(CancellationToken.None));

        state.MarkCompleted(new MigrationRunResult([], [], TimeSpan.Zero, WaitedForLock: false));

        Assert.True(state.Completed);
        Assert.Null(await state.CheckAsync(CancellationToken.None));
    }

    [DatabaseFact]
    public async Task TheDatabaseProbeAnswersForAReachableServerAsync()
    {
        await using DatabaseHarness harness = await DatabaseHarness.CreateAsync(nameof(TheDatabaseProbeAnswersForAReachableServerAsync));

        DatabaseProbe probe = new(harness.Connections);

        Assert.Equal("database", probe.Name);
        Assert.Null(await probe.CheckAsync(CancellationToken.None));
        // The second call is served from the one-second cache, so a busy /readyz never floods PostgreSQL.
        Assert.Null(await probe.CheckAsync(CancellationToken.None));
    }

    [Fact]
    public async Task TheDatabaseProbeExplainsAnUnreachableServerAsync()
    {
        await using UnreachableConnections connections = new();
        DatabaseProbe probe = new(connections);

        string? failure = await probe.CheckAsync(CancellationToken.None);

        Assert.NotNull(failure);
        Assert.Contains("database", failure, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A pool pointed at a port nothing listens on.</summary>
    private sealed class UnreachableConnections : IDatabaseConnections, IAsyncDisposable
    {
        private const string ConnectionString = "Host=127.0.0.1;Port=1;Database=ibk_bots;Username=ibk_runtime;Password=none;Timeout=1;Command Timeout=1";

        private readonly NpgsqlDataSource _runtime = NpgsqlDataSource.Create(ConnectionString);

        public NpgsqlDataSource Runtime => _runtime;

        public NpgsqlDataSource CreateOwner() => NpgsqlDataSource.Create(ConnectionString);

        public NpgsqlDataSource CreateReportsReadOnly() => NpgsqlDataSource.Create(ConnectionString);

        public string Describe(string connectionString) => connectionString;

        public async ValueTask DisposeAsync() => await _runtime.DisposeAsync();
    }
}
