using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Data.Startup;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Dispatch;

/// <summary>
/// One loop per bot, kept alive (plan/07 §4). A polling loop can die for reasons that have nothing to do with this
/// platform — Telegram restarts something, a DNS lookup fails, a token is rotated — and the only acceptable response
/// is to start it again, with a wait that grows from a second to a minute so that a bad hour costs sixty attempts and
/// not sixty thousand. Every restart is an incident; the monitoring group folds the repeats, so a flapping bot is one
/// message with a count rather than a screenful.
/// The first failure of a bot that has never polled is reported differently on purpose: that is a wrong token or a
/// blocked network, somebody has to fix it, and until it is fixed <c>/readyz</c> says so.
/// </summary>
public sealed partial class PollingSupervisor(
    ITelegramTransports transports,
    Dispatcher dispatcher,
    BotHealth health,
    BotRegistry bots,
    IIncidentService incidents,
    DispatchTuning tuning,
    MigrationState migrations,
    Conversation.DraftStore drafts,
    ILogger<PollingSupervisor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // The dispatcher writes to tg_updates from the first update on, and the bot ids come from core.bots.
            await migrations.WaitForCompletionAsync(stoppingToken);
            await bots.LoadAsync(stoppingToken);

            // And the open conversations come back into memory before the first update is accepted: a press on a
            // form that survived the restart is answered against the draft it belongs to. Until 2026-10-02 only the
            // idle sweep's first tick loaded them, so for up to a minute after a restart every inline press on a
            // surviving form was refused as expired.
            if (!drafts.IsLoaded)
            {
                await drafts.LoadAsync(bots.Find, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        IReadOnlyList<string> names = transports.Names;
        if (names.Count == 0)
        {
            LogNoBots(logger);
            return;
        }

#pragma warning disable CA1873 // Guarded above, and this runs once per process anyway.
        if (logger.IsEnabled(LogLevel.Information))
        {
            LogStarting(logger, string.Join(", ", names));
        }
#pragma warning restore CA1873

        await Task.WhenAll([.. names.Select(bot => RunAsync(bot, stoppingToken)), SweepAsync(stoppingToken)]);
    }

    /// <summary>One bot: prepare, poll, hand everything to the dispatcher, and start again if it ever stops.</summary>
    private async Task RunAsync(string bot, CancellationToken stoppingToken)
    {
        TimeSpan delay = tuning.PollingFirstRetry;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PollAsync(bot, stoppingToken);
                delay = tuning.PollingFirstRetry;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A supervisor exists to survive whatever the loop under it does.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                await ReportAsync(bot, exception, delay, stoppingToken);
                try
                {
                    await Task.Delay(delay, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                delay = delay < tuning.PollingMaximumRetry ? Shorter(delay + delay, tuning.PollingMaximumRetry) : tuning.PollingMaximumRetry;
            }
        }
    }

    private async Task PollAsync(string bot, CancellationToken stoppingToken)
    {
        if (transports.Find(bot) is not { } transport)
        {
            return;
        }

        // getMe first: it is the cheapest proof that the token works, and until it answers the bot is not ready.
        long? telegramBotId = await transport.PrepareAsync(stoppingToken);
        health.Polled(bot);
        LogPolling(logger, bot, telegramBotId);

        await foreach (IncomingUpdate update in transport.ReceiveAsync(stoppingToken))
        {
            health.Polled(bot);
            try
            {
                await dispatcher.AcceptAsync(update, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // The transport has already confirmed the batch to Telegram: a failure to accept one update must not cost the ones behind it.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                // The offset moved before the batch was handed on, so Telegram will not send this update again; the
                // rest of the batch still goes through. Until 2026-10-02 the exception restarted the whole poll and
                // every update of the batch after the failed one was confirmed to Telegram unread.
                await DroppedAsync(bot, update, exception, stoppingToken);
            }
        }
    }

    private async Task DroppedAsync(string bot, IncomingUpdate update, Exception exception, CancellationToken stoppingToken)
    {
        LogAcceptFailed(logger, bot, update.UpdateId, exception);
        try
        {
            await incidents.RecordAsync(
                new AppError(CoreEvents.UpdateDropped, ErrorLevel.Notice, $"{bot}: update {update.UpdateId} could not be accepted ({exception.Message})") { Cause = exception },
                new IncidentContext(BotId: bots.Find(bot), TelegramUserId: update.TelegramUserId),
                stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // The incident is the best effort after the loss; it must not take the poller down with it.
        catch (Exception recording)
#pragma warning restore CA1031
        {
            LogAcceptFailed(logger, bot, update.UpdateId, recording);
        }
    }

    /// <summary>A bot that has never worked is somebody's problem now; one that stumbled is a restart.</summary>
    private async Task ReportAsync(string bot, Exception exception, TimeSpan delay, CancellationToken stoppingToken)
    {
        bool everWorked = health.HasPolled(bot);
        health.Failed(bot, exception.Message);
        LogRestarting(logger, bot, delay.TotalSeconds, exception);

        // A 409 is not a stumble and waiting does not cure it: something else is polling this token, which during a
        // cutover means the old container is still running (plan/21 §8). It keeps retrying — the moment the other
        // poller stops, this one takes over — but it says so in red rather than as one more restart nobody reads.
        bool conflict = Telegram.TelegramErrors.IsConflict(exception);
        string code = conflict ? CoreEvents.BotConflict
            : everWorked ? CoreEvents.PollingRestarted
            : CoreEvents.BotUnavailable;
        ErrorLevel level = conflict || !everWorked ? ErrorLevel.Critical : ErrorLevel.Notice;
        try
        {
            await incidents.RecordAsync(
                new AppError(code, level, $"{bot}: {exception.Message}") { Cause = exception },
                new IncidentContext(BotId: bots.Find(bot)),
                stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down while reporting a failure; the log line above is what remains, and it is enough.
        }
    }

    /// <summary>The minute tick the flood guard needs to forget the accounts that have gone quiet.</summary>
    private async Task SweepAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(tuning.Sweep);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                dispatcher.Sweep();
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    private static TimeSpan Shorter(TimeSpan left, TimeSpan right) => left < right ? left : right;

    [LoggerMessage(Level = LogLevel.Information, Message = "Telegram polling starts for: {Bots}")]
    private static partial void LogStarting(ILogger logger, string bots);

    [LoggerMessage(Level = LogLevel.Information, Message = "No bot instance has a transport; the process runs without Telegram")]
    private static partial void LogNoBots(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Bot}: polling (Telegram bot id {TelegramBotId})")]
    private static partial void LogPolling(ILogger logger, string bot, long? telegramBotId);

    // Information, not Warning: the operator hears about a restart once, from the incident ReportAsync records with
    // the level the case deserves (a stumble, a conflict, a token that never worked). As a Warning this line reached
    // the monitoring group a second time, in red and without a code — the first evening on the server showed both.
    [LoggerMessage(Level = LogLevel.Information, Message = "{Bot}: polling stopped; restarting in {DelaySeconds:F0} s")]
    private static partial void LogRestarting(ILogger logger, string bot, double delaySeconds, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Bot}: update {UpdateId} could not be accepted and is lost; the rest of the batch goes on")]
    private static partial void LogAcceptFailed(ILogger logger, string bot, long updateId, Exception exception);
}
