using System.Diagnostics;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.MasterData;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Core.Tests.MasterData;

/// <summary>
/// plan/05 §7 (A03) and §8: a change written anywhere — another container, an admin in psql — reaches this process
/// through <c>LISTEN/NOTIFY</c> within ~200 ms, and a listener that loses its connection comes back by itself.
/// </summary>
public sealed class MasterDataRefresherTests
{
    /// <summary>The budget of the acceptance criterion; the refresher normally needs a few milliseconds.</summary>
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(200);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(5);

    [DatabaseFact]
    public async Task ARowWrittenBySqlReachesTheCacheWithinTheBudgetAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(ARowWrittenBySqlReachesTheCacheWithinTheBudgetAsync));
        await using RunningRefresher refresher = await RunningRefresher.StartAsync(harness);

        Stopwatch stopwatch = await WriteAndWaitAsync(
            harness,
            "INSERT INTO core.users (full_name, phone, lang) VALUES ('Петро Прораб', '+380501234567', 'uk')",
            () => harness.Cache.FindByPhone("+380501234567") is not null);

        Assert.True(stopwatch.Elapsed < Budget, $"the cache needed {stopwatch.ElapsedMilliseconds} ms, the budget is {Budget.TotalMilliseconds:F0} ms");
        Assert.Equal("Петро Прораб", harness.Cache.FindByPhone("+380501234567")!.FullName);
    }

    [DatabaseFact]
    public async Task ASettingChangedBySqlReachesTheSettingsCacheWithinTheBudgetAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(ASettingChangedBySqlReachesTheSettingsCacheWithinTheBudgetAsync));
        await using RunningRefresher refresher = await RunningRefresher.StartAsync(harness);

        Stopwatch stopwatch = await WriteAndWaitAsync(
            harness,
            "UPDATE core.settings SET value = '45' WHERE key = 'draft.idle_minutes'",
            () => harness.Settings.Resolve<int>("draft.idle_minutes") == 45);

        Assert.True(stopwatch.Elapsed < Budget, $"the cache needed {stopwatch.ElapsedMilliseconds} ms, the budget is {Budget.TotalMilliseconds:F0} ms");
    }

    /// <summary>An override written by hand must reach the cache as well — it is the same channel.</summary>
    [DatabaseFact]
    public async Task AnOverrideWrittenBySqlReachesTheSettingsCacheAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(AnOverrideWrittenBySqlReachesTheSettingsCacheAsync));
        ObjectInfo site = (await harness.Objects.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: null)).Value;
        await using RunningRefresher refresher = await RunningRefresher.StartAsync(harness);

        await WriteAndWaitAsync(
            harness,
            $"INSERT INTO core.setting_overrides (key, scope_type, scope_id, value) VALUES ('confirm.staffing', 'object', {site.Id}, 'false')",
            () => !harness.Settings.Resolve<bool>("confirm.staffing", objectId: site.Id));

        Assert.True(harness.Settings.Resolve<bool>("confirm.staffing"));
    }

    /// <summary>§8: the listening connection is killed from the server; the loop reconnects and reloads by itself.</summary>
    [DatabaseFact]
    public async Task TheListenerComesBackAfterItsConnectionIsKilledAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(TheListenerComesBackAfterItsConnectionIsKilledAsync));
        await using RunningRefresher refresher = await RunningRefresher.StartAsync(harness);

        await using (NpgsqlConnection superuser = await harness.OpenSuperuserAsync())
        {
            // Only this test's own database: every test on this server uses the same role names, and killing theirs
            // would fail tests that have nothing to do with this one.
            await using NpgsqlCommand kill = new(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE usename = 'ibk_runtime' AND datname = current_database() AND pid <> pg_backend_pid()",
                superuser);
            await kill.ExecuteNonQueryAsync(CancellationToken.None);
        }

        await ExecuteAsync(harness, "INSERT INTO core.users (full_name, phone, lang) VALUES ('Петро Прораб', '+380501234567', 'uk')");

        // The first retry waits a second; the reload after the reconnect is what this test waits for.
        Assert.True(await WaitAsync(() => harness.Cache.FindByPhone("+380501234567") is not null, TimeSpan.FromSeconds(20)));
    }

    private static async Task<Stopwatch> WriteAndWaitAsync(MasterDataHarness harness, string sql, Func<bool> visible)
    {
        await ExecuteAsync(harness, sql);
        Stopwatch stopwatch = Stopwatch.StartNew();
        bool reached = await WaitAsync(visible, TimeSpan.FromSeconds(10));
        stopwatch.Stop();
        Assert.True(reached, "the change never reached the cache");
        return stopwatch;
    }

    private static async Task ExecuteAsync(MasterDataHarness harness, string sql)
    {
        await using NpgsqlConnection connection = await harness.OpenOwnerAsync();
        await using NpgsqlCommand command = new(sql, connection);
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    private static async Task<bool> WaitAsync(Func<bool> condition, TimeSpan timeout)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(PollInterval, CancellationToken.None);
        }

        return condition();
    }

    /// <summary>The refresher as a running background service, stopped when the test ends.</summary>
    private sealed class RunningRefresher(MasterDataRefresher refresher) : IAsyncDisposable
    {
        /// <summary>
        /// Starts the service and waits until a notification has actually been delivered. "The caches are loaded" is
        /// not enough — they are loaded before <c>LISTEN</c> is registered, and a test that wrote in between would
        /// measure the 60 s safety reload instead of the notification.
        /// </summary>
        public static async Task<RunningRefresher> StartAsync(MasterDataHarness harness)
        {
            MasterDataRefresher refresher = harness.Services.GetRequiredService<MasterDataRefresher>();
            await refresher.StartAsync(CancellationToken.None);

            const string sentinel = "+999000000001";
            await ExecuteAsync(harness, $"INSERT INTO core.users (full_name, phone, lang) VALUES ('listener warm-up', '{sentinel}', 'uk')");

            // The row may have been written before LISTEN was registered, so the warm-up keeps notifying until one
            // notification is answered; from then on the channel is known to work and the tests can time it.
            Stopwatch stopwatch = Stopwatch.StartNew();
            while (stopwatch.Elapsed < TimeSpan.FromSeconds(30) && harness.Cache.FindByPhone(sentinel) is null)
            {
                await ExecuteAsync(harness, "NOTIFY master_changed, 'warm-up'");
                await WaitAsync(() => harness.Cache.FindByPhone(sentinel) is not null, TimeSpan.FromMilliseconds(250));
            }

            Assert.True(harness.Cache.FindByPhone(sentinel) is not null, "the refresher never answered a notification, so it is not listening");
            return new RunningRefresher(refresher);
        }

        public async ValueTask DisposeAsync()
        {
            await refresher.StopAsync(CancellationToken.None);
            refresher.Dispose();
        }
    }
}
