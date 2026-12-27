using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Dispatch;

/// <summary>
/// The wall around one update (SECURITY §4, plan/07 §4). Everything the platform promises about failure is kept here
/// and nowhere else: one correlation id for everything the update causes, one deadline, one measurement, and one
/// catch that turns anything at all into an incident with a code and a sentence the person can act on. A handler may
/// therefore be written as if nothing could go wrong — which is the only way handlers stay readable — and a failure
/// inside one person's update is still one person's update.
/// </summary>
internal sealed partial class UpdateBoundary(
    IUpdateHandler? handler,
    CallbackRouter router,
    IIncidentService incidents,
    IBotSender sender,
    IOperationTimer timer,
    IUserDirectory users,
    ITexts texts,
    ILogger<UpdateBoundary> logger)
{
    /// <summary>
    /// Runs one update to its end and returns the event code it failed with, or <see langword="null"/> when it did
    /// not. Never throws: the caller writes the answer into <c>tg_updates</c> and moves on to the next update of
    /// this chat, whatever happened here.
    /// </summary>
    public async Task<string?> RunAsync(IncomingUpdate update, Guid correlationId, long botId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);

        using IDisposable correlation = CorrelationScope.Begin(correlationId);
        using IDisposable measurement = timer.Track("dispatch." + Operation(update));
        TimeSpan budget = handler?.Budget ?? UpdateHandlerDefaults.Budget;

        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(budget);
        try
        {
            await DeliverAsync(update, deadline.Token, cancellationToken);
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            LogTimedOut(logger, update.Bot, update.UpdateId, budget.TotalSeconds);
            return await FailAsync(update, new AppError(CoreEvents.HandlerTimeout, ErrorLevel.Error, $"{budget.TotalSeconds:F0} s"), null, correlationId, botId);
        }
        catch (OperationCanceledException)
        {
            // The host is stopping. The update stays unfinished in tg_updates and Telegram will not send it again;
            // that is the honest cost of a shutdown, and it is visible in the trace rather than hidden by a retry.
            return CoreEvents.ShutdownRequested;
        }
#pragma warning disable CA1031 // The whole point of a boundary is that it catches everything.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            return await FailAsync(update, null, exception, correlationId, botId);
        }
    }

    /// <summary>
    /// Where the update goes. A press whose prefix somebody registered is that handler's, and the dispatcher answers
    /// Telegram for it. A press nobody registered is an old keyboard still on somebody's screen, and is told so
    /// rather than left silent. Everything that is not a press belongs to the update handler.
    /// </summary>
    private async Task DeliverAsync(IncomingUpdate update, CancellationToken budget, CancellationToken cancellationToken)
    {
        if (update.Callback is { } callback)
        {
            // A press in a group goes nowhere (SECURITY §4): the platform never puts a button into a group, so this
            // one is a keyboard that should not have been there. It is answered so that the client stops its spinner,
            // and nothing is said, because a group is not a place the bot talks in.
            if (update.IsGroup)
            {
                await sender.AnswerCallbackAsync(update.Bot, callback.Id, null, cancellationToken);
                return;
            }

            if (router.TryRoute(update, out ICallbackHandler? callbackHandler, out CallbackData? data))
            {
                string? toast = await callbackHandler!.HandleAsync(data!, update, budget);
                await sender.AnswerCallbackAsync(update.Bot, callback.Id, toast, cancellationToken);
                return;
            }

            await sender.AnswerCallbackAsync(update.Bot, callback.Id, texts.Resolve("callback.expired", Language(update)), cancellationToken);
            return;
        }

        if (handler is not null)
        {
            await handler.HandleAsync(update, budget);
        }
    }

    /// <summary>One failure: one record, one line in the monitoring group, one message with a code the person can quote.</summary>
    private async Task<string> FailAsync(IncomingUpdate update, AppError? failure, Exception? exception, Guid correlationId, long botId)
    {
        UserInfo? person = users.FindByTelegramUserId(update.TelegramUserId);
        IncidentContext context = new(
            ModuleCode: handler?.ModuleFor(update) ?? ModuleCodes.Core,
            Language: person?.Language ?? Language(update),
            CorrelationId: correlationId,
            BotId: botId,
            TelegramUserId: update.TelegramUserId,
            UserId: person?.Id);

        // Recording must not be able to fail the way handling just did, or one bad minute becomes a loop.
        try
        {
            Incident incident = failure is null
                ? await incidents.RecordAsync(exception!, context, CancellationToken.None)
                : await incidents.RecordAsync(failure, context, CancellationToken.None);

            // The person is told — unless the chat is a group, where the bot does not talk (SECURITY §4); the incident
            // has its line in the monitoring group already, which is the one place a failure in a group belongs.
            if (!update.IsGroup)
            {
                await sender.SendNowAsync(update.Bot, update.ChatId, new OutgoingMessage(incident.UserMessage), CancellationToken.None);
            }

            if (update.Callback is { } callback)
            {
                await sender.AnswerCallbackAsync(update.Bot, callback.Id, null, CancellationToken.None);
            }

            return failure?.Code ?? CoreEvents.UnhandledFailure;
        }
#pragma warning disable CA1031 // Nothing above this line may escape either.
        catch (Exception reporting)
#pragma warning restore CA1031
        {
            LogReportingFailed(logger, update.Bot, update.UpdateId, reporting);
            return failure?.Code ?? CoreEvents.UnhandledFailure;
        }
    }

    private static string Language(IncomingUpdate update)
    {
        string? tag = update.Language;
        if (tag is null)
        {
            return Languages.Default;
        }

        // Telegram sends a BCP-47 tag (en-GB); the platform speaks three languages and nothing narrower.
        int dash = tag.IndexOf('-', StringComparison.Ordinal);
        string code = dash < 0 ? tag : tag[..dash];
        return Languages.IsSupported(code) ? code : Languages.Default;
    }

    /// <summary>The name the timings are kept under — coarse on purpose, so <c>/metrics</c> stays readable.</summary>
    private static string Operation(IncomingUpdate update) => update.Kind switch
    {
        IncomingKind.Callback => "callback",
        IncomingKind.Photo => "photo",
        IncomingKind.Command => "command",
        IncomingKind.Contact => "contact",
        IncomingKind.SharedUser => "shared_user",
        IncomingKind.WebAppData => "web_app_data",
        IncomingKind.Document => "document",
        _ => "message",
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Bot}: update {UpdateId} did not finish within its budget of {BudgetSeconds:F0} s")]
    private static partial void LogTimedOut(ILogger logger, string bot, long updateId, double budgetSeconds);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Bot}: update {UpdateId} failed and the failure could not be reported")]
    private static partial void LogReportingFailed(ILogger logger, string bot, long updateId, Exception exception);
}
