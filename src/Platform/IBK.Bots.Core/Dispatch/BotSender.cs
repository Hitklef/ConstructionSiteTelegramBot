using System.Text.Json;
using System.Text.Json.Serialization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Data.Dispatch;

namespace IBK.Bots.Core.Dispatch;

/// <summary>
/// The interactive way out (plan/07 §4): straight to Telegram, awaited, with the answer handed back to whoever asked.
/// It is deliberately thin — the transport already paces and classifies — because the value of one sender is not what
/// it adds but that everything goes through it: one place that knows a bot might have no transport at all. The
/// circuit breaker of part 24 sits on the outbox (<see cref="NotificationsWorker"/>), not here: an interactive reply
/// is tried even when the outbox is holding back, because the person is waiting for exactly that message.
/// </summary>
public sealed class BotSender(ITelegramTransports transports) : IBotSender
{
    public Task<SendResult> SendNowAsync(string bot, long chatId, OutgoingMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        return transports.Find(bot) is { } transport
            ? transport.SendAsync(chatId, message, cancellationToken)
            : Task.FromResult(Missing(bot));
    }

    public Task<SendResult> EditAsync(string bot, long chatId, int messageId, OutgoingMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        return transports.Find(bot) is { } transport
            ? transport.EditAsync(chatId, messageId, message, cancellationToken)
            : Task.FromResult(Missing(bot));
    }

    public Task<DocumentResult> SendDocumentAsync(string bot, long chatId, OutgoingDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        return transports.Find(bot) is { } transport
            ? transport.SendDocumentAsync(chatId, document, cancellationToken)
            : Task.FromResult(new DocumentResult(Missing(bot)));
    }

    public Task AnswerCallbackAsync(string bot, string callbackId, string? toast = null, CancellationToken cancellationToken = default) =>
        transports.Find(bot)?.AnswerCallbackAsync(callbackId, toast, cancellationToken) ?? Task.CompletedTask;

    public Task TypingAsync(string bot, long chatId, CancellationToken cancellationToken = default) =>
        transports.Find(bot)?.TypingAsync(chatId, cancellationToken) ?? Task.CompletedTask;

    /// <summary>A bot that is switched off or has no token: a refusal, never an exception in a handler.</summary>
    private static SendResult Missing(string bot) =>
        SendResult.Refused($"the bot instance \"{bot}\" has no transport (disabled, or no token)");
}

/// <summary>
/// The queued way out (plan/07 §4, DB_SCHEMA §1.4): a row, and the worker does the rest. Enqueuing is what a handler
/// or a job calls, and it is over in one statement — which is the point, because a reminder for four hundred foremen
/// must not make anybody wait for Telegram.
/// </summary>
public sealed class NotificationsSender(NotificationStore store, BotRegistry bots, IClock clock) : INotifications
{
    public async Task<long?> EnqueueAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (!NotificationKinds.IsKnown(notification.Kind))
        {
            throw new ArgumentException($"\"{notification.Kind}\" is not one of the notification kinds of DB_SCHEMA §1.4.", nameof(notification));
        }

        if (notification.RecipientUserId is null && notification.ChatId is null)
        {
            throw new ArgumentException("A notification needs a recipient or a chat; otherwise nobody would ever read it.", nameof(notification));
        }

        Notification queued = notification.CorrelationId is null
            ? notification with { CorrelationId = CorrelationScope.Id }
            : notification;
        return await store.EnqueueAsync(
            bots.Require(notification.Bot),
            queued,
            NotificationPayload.Write(notification.Message),
            clock.UtcNow,
            cancellationToken);
    }
}

/// <summary>
/// What a queued row holds: the message itself, and — for the status events of a long process — the events it was
/// built from (part 23). The events travel with the message because a second event inside the coalescing window has
/// to rebuild the whole message, and re-reading a rendered, escaped text to find out what it said would be parsing
/// our own output. They live sixty seconds; a table for them would be a second source of truth for nothing.
/// </summary>
/// <param name="Message">What will be sent.</param>
/// <param name="Events">The status events this message lists, as JSON; <see langword="null"/> for everything else.</param>
internal sealed record NotificationEnvelope(OutgoingMessage Message, string? Events = null);

/// <summary>
/// How an envelope is stored in <c>notifications.payload</c>. It is JSON rather than plain text because a queued
/// message is a whole message — its keyboard, its formatting, what it replies to — and because a row written by this
/// version has to be readable by the next one, which will have added a field. A row written by part 07, which stored
/// a bare message, still reads: that is what the second attempt below is for.
/// </summary>
internal static class NotificationPayload
{
    public static string Write(OutgoingMessage message) => Write(new NotificationEnvelope(message));

    public static string Write(NotificationEnvelope envelope) =>
        JsonSerializer.Serialize(envelope, NotificationPayloadContext.Default.NotificationEnvelope);

    /// <summary>Reads a stored payload; a row this version cannot understand is a skipped message, never a crash.</summary>
    public static OutgoingMessage? Read(string payload) => ReadEnvelope(payload)?.Message;

    public static NotificationEnvelope? ReadEnvelope(string payload)
    {
        try
        {
            if (JsonSerializer.Deserialize(payload, NotificationPayloadContext.Default.NotificationEnvelope) is { Message: not null } envelope)
            {
                return envelope;
            }
        }
        catch (JsonException)
        {
            // Not an envelope; it may still be a bare message from part 07.
        }

        try
        {
            return JsonSerializer.Deserialize(payload, NotificationPayloadContext.Default.OutgoingMessage) is { } message
                ? new NotificationEnvelope(message)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(OutgoingMessage))]
[JsonSerializable(typeof(NotificationEnvelope))]
internal sealed partial class NotificationPayloadContext : JsonSerializerContext;
