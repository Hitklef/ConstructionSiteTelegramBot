using System.Globalization;
using System.Runtime.CompilerServices;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Telegram;
using Microsoft.Extensions.Logging;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace IBK.Bots.Telegram;

/// <summary>
/// One bot's whole conversation with Telegram (plan/07 §5). It polls, it sends, it downloads, and it keeps the
/// pacing Telegram asks for — and it does nothing else: no queue, no database, no decision about who may do what.
/// Errors are classified here, once, into the four outcomes of <see cref="SendResult"/>, because the difference
/// between "the person blocked us" and "Telegram is having a bad minute" is knowledge about Telegram, and knowledge
/// about Telegram belongs in this project.
/// </summary>
internal sealed partial class TelegramTransport(
    string bot,
    ITelegramBotClient client,
    PollingOptions polling,
    ILogger logger,
    ITelegramBotClient? pollingClient = null) : ITelegramTransport, IDisposable
{
    /// <summary>
    /// The client <c>getUpdates</c> goes through: its deadline outlasts the long poll (<see cref="TelegramClientFactory.PollingTimeout"/>),
    /// where the sending client's 30 seconds would end every quiet poll. A test that builds a transport by hand may
    /// give it one client for both.
    /// </summary>
    private readonly ITelegramBotClient _poller = pollingClient ?? client;

    /// <summary>Telegram's own code for "this chat cannot be written to any more".</summary>
    private const int Forbidden = 403;

    private const int TooManyRequests = 429;

    private readonly TelegramRateLimiter _limiter = new();

    public string Bot => bot;

    public string? Username { get; private set; }

    /// <summary>The offset of the next poll; kept here so a restarted loop continues where it stopped.</summary>
    private int? _offset;

    public async IAsyncEnumerable<IncomingUpdate> ReceiveAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (_offset is null && polling.DropPendingUpdatesOnStart)
        {
            _offset = await SkipPendingAsync(cancellationToken);
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            Update[] updates = await _poller.GetUpdates(
                offset: _offset,
                limit: polling.Limit,
                timeout: polling.TimeoutSeconds,
                allowedUpdates: UpdateTranslator.AllowedUpdates,
                cancellationToken: cancellationToken);

            if (updates.Length == 0)
            {
                continue;
            }

            // The offset moves before the updates are handed on: Telegram must not send them again, and from here on
            // losing one is the dispatcher's problem to prevent, not Telegram's to repeat.
            _offset = updates.Max(static update => update.Id) + 1;
            foreach (Update update in updates)
            {
                if (UpdateTranslator.Translate(bot, update) is { } incoming)
                {
                    yield return incoming;
                }
                else
                {
                    LogUntranslatable(logger, bot, update.Id, update.Type);
                }
            }
        }
    }

    public Task<SendResult> SendAsync(long chatId, OutgoingMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!message.IsValid)
        {
            return Task.FromResult(SendResult.Refused("a message may carry a bottom keyboard or inline buttons, not both"));
        }

        return CallAsync(
            async token =>
            {
                Message sent = await client.SendMessage(
                    new ChatId(chatId),
                    OutgoingMarkup.Trim(message.Text),
                    parseMode: OutgoingMarkup.Mode(message),
                    replyParameters: OutgoingMarkup.Reply(message),
                    replyMarkup: OutgoingMarkup.Markup(message),
                    linkPreviewOptions: OutgoingMarkup.Preview(message),
                    cancellationToken: token);
                return SendResult.Sent(sent.MessageId);
            },
            chatId,
            cancellationToken);
    }

    public Task<SendResult> EditAsync(long chatId, int messageId, OutgoingMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        return CallAsync(
            async token =>
            {
                Message edited = await client.EditMessageText(
                    new ChatId(chatId),
                    messageId,
                    OutgoingMarkup.Trim(message.Text),
                    parseMode: OutgoingMarkup.Mode(message),
                    replyMarkup: OutgoingMarkup.InlineOnly(message),
                    linkPreviewOptions: OutgoingMarkup.Preview(message),
                    cancellationToken: token);
                return SendResult.Sent(edited.MessageId);
            },
            chatId,
            cancellationToken);
    }

    /// <summary>
    /// A file the platform made (part 19). Two ways in, one way out: bytes from disk the first time, and Telegram's
    /// own id every time after that — which is why the ids come back with the result and are stored beside the run.
    /// </summary>
    public async Task<DocumentResult> SendDocumentAsync(long chatId, OutgoingDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (document.TelegramFileId is null && document.Path is null)
        {
            return new DocumentResult(SendResult.Refused("a document needs either a Telegram file id or a path"));
        }

        FileStream? content = null;
        try
        {
            InputFile file;
            if (document.TelegramFileId is { } known)
            {
                file = InputFile.FromFileId(known);
            }
            else
            {
                // Streamed, never read into memory: a report of a thousand rows is a file, not a string (SECURITY §4).
                content = new FileStream(document.Path!, FileMode.Open, FileAccess.Read, FileShare.Read);
                file = InputFile.FromStream(content, document.FileName);
            }

            Message? sent = null;
            SendResult result = await CallAsync(
                async token =>
                {
                    sent = await client.SendDocument(
                        new ChatId(chatId),
                        file,
                        caption: OutgoingMarkup.Trim(document.Caption ?? string.Empty),
                        cancellationToken: token);
                    return SendResult.Sent(sent.MessageId);
                },
                chatId,
                cancellationToken);

            return new DocumentResult(result, sent?.Document?.FileId, sent?.Document?.FileUniqueId);
        }
        catch (IOException exception)
        {
            LogDocumentFailed(logger, bot, document.FileName, exception);
            return new DocumentResult(SendResult.Refused(exception.Message));
        }
        finally
        {
            if (content is not null)
            {
                await content.DisposeAsync();
            }
        }
    }

    public async Task AnswerCallbackAsync(string callbackId, string? toast = null, CancellationToken cancellationToken = default)
    {
        try
        {
            await client.AnswerCallbackQuery(callbackId, text: toast, cancellationToken: cancellationToken);
        }
        catch (Exception exception) when (IsTelegram(exception, cancellationToken))
        {
            // A toast that arrives too late is Telegram's most common complaint and never worth an incident.
            LogAnswerFailed(logger, bot, exception);
        }
    }

    public async Task TypingAsync(long chatId, CancellationToken cancellationToken = default)
    {
        try
        {
            await client.SendChatAction(new ChatId(chatId), ChatAction.Typing, cancellationToken: cancellationToken);
        }
        catch (Exception exception) when (IsTelegram(exception, cancellationToken))
        {
            LogTypingFailed(logger, bot, chatId, exception);
        }
    }

    public async Task<DownloadedFile?> DownloadAsync(string fileId, string directory, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        try
        {
            TGFile file = await client.GetFile(fileId, cancellationToken);
            if (string.IsNullOrWhiteSpace(file.FilePath))
            {
                return null;
            }

            Directory.CreateDirectory(directory);
            string extension = Path.GetExtension(file.FilePath);
            string path = Path.Combine(directory, file.FileUniqueId + (string.IsNullOrEmpty(extension) ? ".bin" : extension));

            // Straight to disk: a photo buffer in memory is how a bot with 1.5 GB dies of six people at once (SECURITY §4).
            await using (FileStream target = new(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await client.DownloadFile(file, target, cancellationToken);
            }

            return new DownloadedFile(fileId, file.FileUniqueId, path, new FileInfo(path).Length);
        }
        catch (Exception exception) when (IsTelegram(exception, cancellationToken))
        {
            LogDownloadFailed(logger, bot, fileId, exception);
            return null;
        }
        catch (IOException exception)
        {
            LogDownloadFailed(logger, bot, fileId, exception);
            return null;
        }
    }

    public async Task<string?> CreateInviteLinkAsync(long chatId, DateTimeOffset? expiresAt = null, CancellationToken cancellationToken = default)
    {
        try
        {
            ChatInviteLink link = await client.CreateChatInviteLink(
                new ChatId(chatId),
                expireDate: expiresAt?.UtcDateTime,
                memberLimit: 1,
                cancellationToken: cancellationToken);
            return link.InviteLink;
        }
        catch (Exception exception) when (IsTelegram(exception, cancellationToken))
        {
            LogInviteFailed(logger, bot, chatId, exception);
            return null;
        }
    }

    public async Task<string?> DisplayNameAsync(long telegramUserId, CancellationToken cancellationToken = default)
    {
        try
        {
            ChatFullInfo chat = await client.GetChat(new ChatId(telegramUserId), cancellationToken);
            string name = string.Join(' ', new[] { chat.FirstName, chat.LastName }
                .Where(static part => !string.IsNullOrWhiteSpace(part))
                .Select(static part => part!.Trim()));
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name;
            }

            return string.IsNullOrWhiteSpace(chat.Username) ? null : "@" + chat.Username.Trim();
        }
        catch (Exception exception) when (IsTelegram(exception, cancellationToken))
        {
            LogNameFailed(logger, bot, telegramUserId, exception);
            return null;
        }
    }

    public async Task<long?> PrepareAsync(CancellationToken cancellationToken = default)
    {
        User me = await client.GetMe(cancellationToken);
        Username = me.Username;

        // A token that still has a webhook cannot be polled: every getUpdates answers 409 until somebody calls
        // deleteWebhook, and the runbook's reading of a 409 — "the old container is still running" — would send the
        // owner looking for a process that is not there. A bot that served the same
        // token before may have received its updates through a webhook; the webhook goes here, once, and what it had queued is
        // kept for the pending-updates rule below to decide about.
        try
        {
            WebhookInfo webhook = await client.GetWebhookInfo(cancellationToken);
            if (!string.IsNullOrEmpty(webhook.Url))
            {
                await client.DeleteWebhook(dropPendingUpdates: false, cancellationToken: cancellationToken);
                LogWebhookRemoved(logger, bot, webhook.Url);
            }
        }
        catch (Exception exception) when (IsTelegram(exception, cancellationToken))
        {
            LogWebhookCheckFailed(logger, bot, exception);
        }

        // The wizard uses reply keyboards; a command menu would only give foremen a second way in that nothing
        // behind it understands. The menu button was the one exception from
        // part 20 to 2026-10-06, opening the Mini App's home; the owner had it removed — every page is reached from
        // the section of the panel it belongs to — so the button is set back to Telegram's default, explicitly,
        // because a bot that once set it keeps it until told otherwise.
        try
        {
            await client.DeleteMyCommands(cancellationToken: cancellationToken);
            await client.SetChatMenuButton(menuButton: new MenuButtonDefault(), cancellationToken: cancellationToken);
        }
        catch (Exception exception) when (IsTelegram(exception, cancellationToken))
        {
            LogPrepareFailed(logger, bot, exception);
        }

        return me.Id;
    }

    /// <summary>
    /// Everything that sends goes through here: the pacing, one retry when Telegram asked for one, and the single
    /// place where a Telegram error becomes one of the four outcomes the rest of the platform reasons about.
    /// </summary>
    private async Task<SendResult> CallAsync(Func<CancellationToken, Task<SendResult>> call, long chatId, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            await _limiter.WaitAsync(cancellationToken);
            try
            {
                return await call(cancellationToken);
            }
            catch (ApiRequestException exception)
            {
                if (exception.ErrorCode == TooManyRequests)
                {
                    TimeSpan retryAfter = TimeSpan.FromSeconds(Math.Clamp(exception.Parameters?.RetryAfter ?? 1, 1, 60));
                    LogThrottled(logger, bot, retryAfter.TotalSeconds);
                    _limiter.PauseFor(retryAfter);
                    if (attempt == 0)
                    {
                        continue;
                    }

                    // A second 429 in a row is Telegram still pacing us, not refusing the message: the outbox retries
                    // it later. Until 2026-10-02 it was classified as refused and the notification was marked error.
                    break;
                }

                return Classify(exception, chatId);
            }
            catch (Exception exception) when (IsTelegram(exception, cancellationToken))
            {
                LogUnreachable(logger, bot, chatId, exception);
                return SendResult.Unavailable(exception.Message);
            }
        }

        return SendResult.Unavailable("Telegram kept asking to slow down");
    }

    private SendResult Classify(ApiRequestException exception, long chatId)
    {
        if (exception.ErrorCode == Forbidden || exception.Message.Contains("chat not found", StringComparison.OrdinalIgnoreCase))
        {
            LogBlocked(logger, bot, chatId, exception.Message);
            return SendResult.Blocked(exception.Message);
        }

        if (exception.ErrorCode >= 500)
        {
            return SendResult.Unavailable(exception.Message);
        }

        LogRefused(logger, bot, chatId, exception.ErrorCode, exception.Message);
        return SendResult.Refused(string.Create(CultureInfo.InvariantCulture, $"{exception.ErrorCode}: {exception.Message}"));
    }

    /// <summary>A failure that came from the network rather than from our own code; cancellation is never one.</summary>
    private static bool IsTelegram(Exception exception, CancellationToken cancellationToken) =>
        exception is RequestException or HttpRequestException or TaskCanceledException or TimeoutException
        && !cancellationToken.IsCancellationRequested;

    /// <summary>Walks past everything that arrived while the bot was down, without handling any of it.</summary>
    private async Task<int?> SkipPendingAsync(CancellationToken cancellationToken)
    {
        int? offset = null;
        int skipped = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            Update[] updates = await _poller.GetUpdates(
                offset: offset,
                limit: polling.Limit,
                timeout: 0,
                allowedUpdates: UpdateTranslator.AllowedUpdates,
                cancellationToken: cancellationToken);
            if (updates.Length == 0)
            {
                break;
            }

            skipped += updates.Length;
            offset = updates[^1].Id + 1;
            if (updates.Length < polling.Limit)
            {
                break;
            }
        }

        if (skipped > 0)
        {
            LogSkipped(logger, bot, skipped);
        }

        return offset;
    }

    public void Dispose() => _limiter.Dispose();

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Bot}: update {UpdateId} of type {UpdateType} carries nothing the platform acts on")]
    private static partial void LogUntranslatable(ILogger logger, string bot, int updateId, UpdateType updateType);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Bot}: skipped {SkippedCount} updates that arrived while the bot was down")]
    private static partial void LogSkipped(ILogger logger, string bot, int skippedCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Bot}: Telegram asked to slow down for {RetryAfterSeconds:F0} s")]
    private static partial void LogThrottled(ILogger logger, string bot, double retryAfterSeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Bot}: chat {ChatId} cannot be written to ({Reason})")]
    private static partial void LogBlocked(ILogger logger, string bot, long chatId, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Bot}: Telegram refused a message to chat {ChatId} ({ErrorCode}): {Reason}")]
    private static partial void LogRefused(ILogger logger, string bot, long chatId, int errorCode, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Bot}: Telegram was unreachable while writing to chat {ChatId}")]
    private static partial void LogUnreachable(ILogger logger, string bot, long chatId, Exception exception);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Bot}: a callback could not be answered in time")]
    private static partial void LogAnswerFailed(ILogger logger, string bot, Exception exception);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Bot}: the typing hint for chat {ChatId} did not go out")]
    private static partial void LogTypingFailed(ILogger logger, string bot, long chatId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Bot}: file {FileId} could not be downloaded")]
    private static partial void LogDownloadFailed(ILogger logger, string bot, string fileId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Bot}: the document {FileName} could not be read from disk")]
    private static partial void LogDocumentFailed(ILogger logger, string bot, string fileName, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Bot}: an invite link for chat {ChatId} could not be created")]
    private static partial void LogInviteFailed(ILogger logger, string bot, long chatId, Exception exception);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Bot}: the display name of {TelegramUserId} is not available")]
    private static partial void LogNameFailed(ILogger logger, string bot, long telegramUserId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Bot}: the command menu could not be cleared; continuing")]
    private static partial void LogPrepareFailed(ILogger logger, string bot, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Bot}: the token still had a webhook at {WebhookUrl}; it was removed so that polling can start")]
    private static partial void LogWebhookRemoved(ILogger logger, string bot, string webhookUrl);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Bot}: could not check the token for a webhook; if polling answers 409, call deleteWebhook by hand")]
    private static partial void LogWebhookCheckFailed(ILogger logger, string bot, Exception exception);
}
