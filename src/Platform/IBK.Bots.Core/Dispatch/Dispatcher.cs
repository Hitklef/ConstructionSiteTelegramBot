using System.Diagnostics;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Data.Dispatch;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Dispatch;

/// <summary>
/// What happens to an update between Telegram and a handler (plan/07 §4). Five steps, in this order and for reasons:
/// <list type="number">
/// <item>the flood guard, first, because an update that will be dropped should not cost a database round trip;</item>
/// <item>the claim in <c>tg_updates</c>, which is what makes "exactly once" true even across a restart or a second
/// container;</item>
/// <item>the album collector, so four photos of one receipt become one update rather than four;</item>
/// <item>the chat queue, which gives order inside a chat and independence between chats;</item>
/// <item>the boundary, which gives the deadline, the correlation id and the guarantee that nothing escapes.</item>
/// </list>
/// </summary>
public sealed partial class Dispatcher
{
    private readonly ChatQueues _queues;
    private readonly MediaGroupCollector _albums;
    private readonly IUpdateHandler? _handler;
    private readonly UpdateStore _updates;
    private readonly FloodGuard _flood;
    private readonly HandlerLimits _limits;
    private readonly UpdateBoundary _boundary;
    private readonly BotRegistry _bots;
    private readonly IBotSender _sender;
    private readonly IIncidentService _incidents;
    private readonly IUserDirectory _users;
    private readonly ITexts _texts;
    private readonly ILogger<Dispatcher> _logger;

    public Dispatcher(
        IUpdateHandler? handler,
        CallbackRouter router,
        UpdateStore updates,
        FloodGuard flood,
        HandlerLimits limits,
        BotRegistry bots,
        IBotSender sender,
        IIncidentService incidents,
        IOperationTimer timer,
        IUserDirectory users,
        ITexts texts,
        DispatchTuning tuning,
        ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(tuning);
        ArgumentNullException.ThrowIfNull(loggers);

        _handler = handler;
        _updates = updates;
        _flood = flood;
        _limits = limits;
        _bots = bots;
        _sender = sender;
        _incidents = incidents;
        _users = users;
        _texts = texts;
        _logger = loggers.CreateLogger<Dispatcher>();
        _boundary = new UpdateBoundary(handler, router, incidents, sender, timer, users, texts, loggers.CreateLogger<UpdateBoundary>());
        _albums = new MediaGroupCollector(tuning.MediaGroupWindow, (update, token) => EnqueueAsync(update, token));
        _queues = new ChatQueues(HandleAsync, OnDropped);
    }

    /// <summary>How many updates are waiting for their turn on this bot.</summary>
    public int Pending(string bot) => _queues.Pending(bot);

    /// <summary>How many handlers are running right now.</summary>
    public int InFlight => _limits.InFlight;

    /// <summary>How many albums are being collected.</summary>
    public int Collecting => _albums.Collecting;

    /// <summary>
    /// Takes one update from the polling loop. Returns <see langword="false"/> when it was not taken on — a duplicate
    /// or a flood — so the supervisor can count it. Fast by construction: nothing here waits for a handler.
    /// </summary>
    public async Task<bool> AcceptAsync(IncomingUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);

        FloodDecision flood = _flood.Check(update);
        if (!flood.Allowed)
        {
            await RefuseAsync(update, flood, cancellationToken);
            return false;
        }

        long botId = _bots.Require(update.Bot);
        Guid correlationId = CorrelationScope.New();
        if (!await _updates.TryClaimAsync(botId, update, correlationId, cancellationToken))
        {
            LogDuplicate(_logger, update.Bot, update.UpdateId);
            return false;
        }

        IncomingUpdate claimed = update with { CorrelationId = correlationId };
        if (_handler?.CollectsMediaGroups != false && _albums.Offer(claimed, cancellationToken))
        {
            return true;
        }

        await EnqueueAsync(claimed, cancellationToken);
        return true;
    }

    private Task EnqueueAsync(IncomingUpdate update, CancellationToken cancellationToken)
    {
        _queues.Enqueue(update, cancellationToken);
        return Task.CompletedTask;
    }

    /// <summary>One update, from the front of its chat's queue to the row that says what became of it.</summary>
    private async Task HandleAsync(IncomingUpdate update, CancellationToken cancellationToken)
    {
        long botId = _bots.Require(update.Bot);
        using IDisposable slot = await _limits.EnterAsync(_handler?.ModuleFor(update) ?? ModuleCodes.Core, cancellationToken);

        long started = Stopwatch.GetTimestamp();
        string? errorCode = await _boundary.RunAsync(update, update.CorrelationId, botId, cancellationToken);
        TimeSpan took = Stopwatch.GetElapsedTime(started);

        // The trace is written for every update of an album, because every one of them was claimed.
        foreach (long updateId in update.AlbumUpdateIds.Count > 0 ? update.AlbumUpdateIds : [update.UpdateId])
        {
            await _updates.CompleteAsync(botId, updateId, took, errorCode, CancellationToken.None);
        }
    }

    /// <summary>
    /// Over the limit: the update is dropped. The person is told at most once a minute, because a notice sent per
    /// dropped update would be the same flood with a different sender, and three minutes of it is reported.
    /// </summary>
    private async Task RefuseAsync(IncomingUpdate update, FloodDecision flood, CancellationToken cancellationToken)
    {
        LogFlooded(_logger, update.Bot, update.Username, update.TelegramUserId);
        if (flood.Notify && !update.IsGroup)
        {
            string language = _users.FindByTelegramUserId(update.TelegramUserId)?.Language ?? Languages.Default;
            await _sender.SendNowAsync(update.Bot, update.ChatId, new OutgoingMessage(_texts.Resolve("flood.too_fast", language)), cancellationToken);
        }

        if (flood.Abuse)
        {
            await _incidents.RecordAsync(
                new AppError(CoreEvents.FloodSuspected, ErrorLevel.Notice, update.Describe()),
                new IncidentContext(BotId: _bots.Find(update.Bot), TelegramUserId: update.TelegramUserId),
                cancellationToken);
        }
    }

    /// <summary>The bot is so far behind that waiting work had to go; somebody has to know (SECURITY §4).</summary>
    private void OnDropped(IncomingUpdate dropped)
    {
        LogDropped(_logger, dropped.Bot, dropped.UpdateId);
        _ = _incidents.RecordAsync(
            new AppError(CoreEvents.UpdateDropped, ErrorLevel.Notice, $"{dropped.Bot}: over {ChatQueues.MaxPendingPerBot} updates waiting"),
            new IncidentContext(BotId: _bots.Find(dropped.Bot), TelegramUserId: dropped.TelegramUserId),
            CancellationToken.None);
    }

    /// <summary>Forgets what the flood guard no longer needs; called by the supervisor's minute tick.</summary>
    public void Sweep() => _flood.Sweep();

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Bot}: update {UpdateId} had already been handled")]
    private static partial void LogDuplicate(ILogger logger, string bot, long updateId);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Bot}: an update from @{Username} ({TelegramUserId}) was dropped by the flood guard")]
    private static partial void LogFlooded(ILogger logger, string bot, string? username, long telegramUserId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Bot}: update {UpdateId} was dropped because the queue is full")]
    private static partial void LogDropped(ILogger logger, string bot, long updateId);
}
