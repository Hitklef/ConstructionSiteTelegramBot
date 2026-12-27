using System.Diagnostics;
using IBK.Bots.Host;
using IBK.Bots.Testing.Database;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IBK.Bots.Testing;

/// <summary>
/// Starts the real Host (same composition as <c>dotnet run</c>) on a random loopback port with in-memory configuration,
/// once per test class (<c>IClassFixture&lt;HostFixture&gt;</c>), against its own PostgreSQL database copied from the
/// migrated template. Kestrel is real and the start sequence is the real one, so <c>/healthz</c>, <c>/readyz</c>, the
/// migrations and the grants check are exercised end to end. Derive from it to preset <see cref="Configuration"/>.
/// Without a database server the fixture starts nothing and <see cref="SkipReason"/> explains why — every test that uses
/// it carries <see cref="DatabaseFactAttribute"/> and is skipped with the same reason.
/// </summary>
public class HostFixture : IAsyncLifetime, IAsyncDisposable
{
    private WebApplication? _app;
    private HttpClient? _client;
    private PostgresTestServer.TestDatabase? _database;
    private bool _disposed;

    /// <summary>
    /// Extra configuration keys for the host under test (highest precedence). The bot instance <c>main</c> starts disabled,
    /// because a test host has no secrets (plan/03); a test that needs the bot sets the key back to <c>true</c> with a token.
    /// The three <c>Database:*</c> keys are added by the fixture from its own database.
    /// </summary>
    public Dictionary<string, string?> Configuration { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Bots:Instances:main:Enabled"] = "false",
    };

    /// <summary>Service replacements applied after the composition root (e.g. a fake Telegram gateway).</summary>
    public Action<IServiceCollection>? ConfigureServices { get; set; }

    /// <summary>Time from building the host until Kestrel accepted the first request.</summary>
    public TimeSpan StartupDuration { get; private set; }

    /// <summary>Time from building the host until <c>/readyz</c> answered 200 (migrations, caches and probes included).</summary>
    public TimeSpan ReadinessDuration { get; private set; }

    /// <summary>How long the fixture waits for <c>/readyz</c>; a start that needs longer is a failing test, not a slow one.</summary>
    public TimeSpan ReadinessBudget { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Environment the host runs in; <c>Development</c> unless a derived fixture chooses another (e.g. to load a dedicated Local settings file).</summary>
    public string EnvironmentName { get; set; } = "Development";

    /// <summary>Why the host was not started (no PostgreSQL available), or <see langword="null"/> when it runs.</summary>
    public string? SkipReason { get; private set; }

    /// <summary>The database this host runs against; <see langword="null"/> when the fixture was skipped.</summary>
    public PostgresTestServer.TestDatabase? Database => _database;

    public Uri BaseAddress { get; private set; } = new("http://127.0.0.1:0");

    public HttpClient Client => _client ?? throw new InvalidOperationException(SkipReason ?? "The fixture has not been initialised.");

    public IServiceProvider Services => _app?.Services ?? throw new InvalidOperationException(SkipReason ?? "The fixture has not been initialised.");

    public async Task InitializeAsync()
    {
        if (!PostgresTestServer.IsAvailable)
        {
            SkipReason = PostgresTestServer.UnavailableReason;
            return;
        }

        _database = await PostgresTestServer.CreateDatabaseAsync(GetType().Name);
        foreach ((string key, string? value) in _database.ConfigurationKeys())
        {
            Configuration[key] = value;
        }

        Stopwatch stopwatch = Stopwatch.StartNew();
        HostApplicationOptions options = new(["--urls", "http://127.0.0.1:0", "--environment", EnvironmentName])
        {
            ConfigurationOverrides = Configuration,
            ConfigureServices = ConfigureServices,
        };

        _app = HostApplication.Build(options);
        await HostApplication.StartAsync(_app, CancellationToken.None);

        IServerAddressesFeature addresses = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()
            ?? throw new InvalidOperationException("Kestrel did not report its addresses.");
        BaseAddress = new Uri(addresses.Addresses.First());
        _client = new HttpClient { BaseAddress = BaseAddress, Timeout = TimeSpan.FromSeconds(10) };

        using HttpResponseMessage first = await _client.GetAsync(new Uri("/healthz", UriKind.Relative));
        first.EnsureSuccessStatusCode();
        StartupDuration = stopwatch.Elapsed;

        // The host is "started" when it would take work: migrated, caches loaded, every readiness probe healthy.
        await WaitForReadinessAsync(stopwatch);
    }

    /// <summary>Polls <c>/readyz</c> until it answers 200, so a test never races the start sequence.</summary>
    private async Task WaitForReadinessAsync(Stopwatch stopwatch)
    {
        string body = string.Empty;
        while (stopwatch.Elapsed < ReadinessBudget)
        {
            using HttpResponseMessage response = await Client.GetAsync(new Uri("/readyz", UriKind.Relative));
            if (response.IsSuccessStatusCode)
            {
                ReadinessDuration = stopwatch.Elapsed;
                return;
            }

            body = await response.Content.ReadAsStringAsync();
            await Task.Delay(TimeSpan.FromMilliseconds(25));
        }

        throw new InvalidOperationException($"The host did not become ready within {ReadinessBudget.TotalSeconds:F0} s: {body}");
    }

    /// <summary>xunit lifetime hook; idempotent. Derived fixtures clean up their own files after calling the base.</summary>
    public virtual async Task DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await DisposeAsync();
        GC.SuppressFinalize(this);
    }
}
