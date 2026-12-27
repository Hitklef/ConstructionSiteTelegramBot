using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Data.DependencyInjection;
using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Testing.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.Data.Tests;

/// <summary>
/// One test database plus the data-layer services that work on it: the same registrations the Host uses
/// (<see cref="CoreDataServiceCollectionExtensions.AddCoreData"/>), with a configurable bot catalog for the registry seeder.
/// </summary>
public sealed class DatabaseHarness : IAsyncDisposable
{
    private readonly PostgresTestServer.TestDatabase _database;
    private readonly ServiceProvider _provider;

    private DatabaseHarness(PostgresTestServer.TestDatabase database, ServiceProvider provider)
    {
        _database = database;
        _provider = provider;
    }

    public IServiceProvider Services => _provider;

    public PostgresTestServer.TestDatabase Database => _database;

    public DatabaseMigrator Migrator => _provider.GetRequiredService<DatabaseMigrator>();

    public GrantsVerifier GrantsVerifier => _provider.GetRequiredService<GrantsVerifier>();

    public IDatabaseConnections Connections => _provider.GetRequiredService<IDatabaseConnections>();

    public MigrationState MigrationState => _provider.GetRequiredService<MigrationState>();

    /// <summary>How many migrations the context carries; assertions use it instead of a number that ages.</summary>
    public static int MigrationCount { get; } = CountMigrations();

    private static int CountMigrations()
    {
        DbContextOptionsBuilder<CoreDbContext> builder = new();
        builder.ConfigureNpgsql("Host=localhost;Database=ibk_bots;Username=ibk_owner", CoreDbContext.SchemaName);
        using CoreDbContext context = new(builder.Options);
        return context.Database.GetMigrations().Count();
    }

    /// <summary>A fresh database (copied from the migrated template) and the services bound to it.</summary>
    public static async Task<DatabaseHarness> CreateAsync(string purpose, IBotInstanceCatalog? bots = null)
    {
        PostgresTestServer.TestDatabase database = await PostgresTestServer.CreateDatabaseAsync(purpose);
        ServiceCollection services = new();
        services.AddLogging();
        services.Configure<DatabaseOptions>(options =>
        {
            options.Migrations = database.Migrations;
            options.App = database.App;
            options.ReportsReadOnly = database.ReportsReadOnly;
        });
        services.AddSingleton(bots ?? FakeBotInstanceCatalog.Empty);
        services.AddCoreData();
        return new DatabaseHarness(database, services.BuildServiceProvider());
    }

    /// <summary>A runtime (<c>ibk_runtime</c>) context, exactly as the application resolves it.</summary>
    public CoreDbContext CreateRuntimeContext() => _provider.GetRequiredService<IServiceScopeFactory>().CreateScope().ServiceProvider.GetRequiredService<CoreDbContext>();

    /// <summary>An owner (<c>ibk_owner</c>) context, as the migrator and the seeders use it.</summary>
    public CoreDbContext CreateOwnerContext() =>
        CoreDataServiceCollectionExtensions.CreateOn<CoreDbContext>(_provider, Connections.CreateOwner());

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        await _database.DisposeAsync();
    }
}

/// <summary>The bot instances the registry seeder should write, without any configuration binding.</summary>
public sealed class FakeBotInstanceCatalog(IReadOnlyDictionary<string, BotInstanceOptions> instances) : IBotInstanceCatalog
{
    public static FakeBotInstanceCatalog Empty { get; } = new(new Dictionary<string, BotInstanceOptions>(StringComparer.Ordinal));

    public IReadOnlyList<string> Names { get; } = [.. instances.Keys];

    public BotInstanceOptions Resolve(string name) =>
        instances.TryGetValue(name, out BotInstanceOptions? options) ? options : throw new KeyNotFoundException(name);

    public static FakeBotInstanceCatalog With(string name, params string[] modules) =>
        new(new Dictionary<string, BotInstanceOptions>(StringComparer.Ordinal)
        {
            [name] = new() { Enabled = true, Token = "1000000000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", MonitoringChatId = -1001000000000, Modules = [.. modules] },
        });
}
