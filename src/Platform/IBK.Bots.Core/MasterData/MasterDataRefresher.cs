using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Data;
using IBK.Bots.Core.Data.Migrations;
using IBK.Bots.Core.Data.Startup;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace IBK.Bots.Core.MasterData;

/// <summary>
/// Keeps the caches true (plan/05 §5, ARCHITECTURE §2): after the migrations it loads people, objects and settings,
/// then holds one connection that <c>LISTEN</c>s on the two channels the triggers notify. A change made in any process
/// — or by hand in psql — reaches every container in well under a second, without polling the database.
/// The connection can drop (a restarted server, a network blip): the loop reconnects with backoff and always reloads
/// completely afterwards, and a 60 s safety reload covers a notification that was never delivered.
/// Until the first load <c>/readyz</c> stays 503 through <see cref="IReadinessProbe"/>.
/// </summary>
public sealed partial class MasterDataRefresher(
    MasterDataCache masterData,
    SettingsCache settings,
    IDatabaseConnections connections,
    MigrationState migrations,
    ILogger<MasterDataRefresher> logger) : BackgroundService, IReadinessProbe
{
    /// <summary>A notification that never arrives must not leave a process stale for longer than this.</summary>
    public static readonly TimeSpan SafetyReloadInterval = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromSeconds(30);

    public string Name => "master data";

    public ValueTask<string?> CheckAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(masterData.IsLoaded && settings.IsLoaded ? null : "the master-data cache has not loaded yet");

    /// <summary>Loads both caches; used by the start sequence and after every reconnect.</summary>
    public async Task ReloadAsync(CancellationToken cancellationToken)
    {
        await masterData.ReloadAsync(cancellationToken);
        await settings.ReloadAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // The tables exist only after the migrations, which run while Kestrel is already up (ARCHITECTURE §2).
            await migrations.WaitForCompletionAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // The host is stopping before the database was ready (a failed start): nothing to load, nothing to report.
            return;
        }

        TimeSpan delay = FirstRetryDelay;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(stoppingToken);
                delay = FirstRetryDelay;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is NpgsqlException or System.Net.Sockets.SocketException or TimeoutException or InvalidOperationException)
            {
                LogListenFailed(logger, delay.TotalSeconds, exception);
                try
                {
                    await Task.Delay(delay, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                delay = delay < MaximumRetryDelay ? delay + delay : MaximumRetryDelay;
            }
        }
    }

    /// <summary>One life of the listening connection: reload, subscribe, then wait for notifications until it breaks.</summary>
    private async Task ListenAsync(CancellationToken stoppingToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(stoppingToken);
        connection.Notification += OnNotification;
        try
        {
            await using (NpgsqlCommand listen = new($"LISTEN {NotifyTriggers.MasterChannel}; LISTEN {NotifyTriggers.SettingsChannel};", connection))
            {
                await listen.ExecuteNonQueryAsync(stoppingToken);
            }

            // Reload after subscribing, never before: a change made in between is then caught by the notification.
            await ReloadAsync(stoppingToken);
            LogListening(logger);

            while (!stoppingToken.IsCancellationRequested)
            {
                using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                wait.CancelAfter(SafetyReloadInterval);
                try
                {
                    await connection.WaitAsync(wait.Token);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    // No notification within the interval: reload anyway, so a lost one costs a minute, not a restart.
                    await ReloadAsync(stoppingToken);
                }
            }
        }
        finally
        {
            connection.Notification -= OnNotification;
        }
    }

    /// <summary>
    /// The notification says which table moved; the reload is always complete, because a correct cache is worth more
    /// than the few milliseconds a partial refresh would save.
    /// </summary>
    private void OnNotification(object sender, NpgsqlNotificationEventArgs eventArgs)
    {
        LogNotified(logger, eventArgs.Channel, eventArgs.Payload);
        _ = Task.Run(async () =>
        {
            try
            {
                if (eventArgs.Channel == NotifyTriggers.SettingsChannel)
                {
                    await settings.ReloadAsync(CancellationToken.None);
                }
                else
                {
                    await masterData.ReloadAsync(CancellationToken.None);
                }
            }
            catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or TimeoutException)
            {
                LogReloadFailed(logger, eventArgs.Channel, exception);
            }
        });
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Master data loaded; listening for changes")]
    private static partial void LogListening(ILogger logger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Change notification on {Channel} ({Payload}); reloading")]
    private static partial void LogNotified(ILogger logger, string channel, string payload);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The master-data listener lost its connection; retrying in {DelaySeconds:F0} s")]
    private static partial void LogListenFailed(ILogger logger, double delaySeconds, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reloading after a {Channel} notification failed; the next notification or the safety reload will retry")]
    private static partial void LogReloadFailed(ILogger logger, string channel, Exception exception);
}
