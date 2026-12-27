using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Telegram;
using Microsoft.Extensions.Logging.Abstractions;
using Telegram.Bot.Requests;
using Telegram.Bot.Types;

namespace IBK.Bots.Core.Tests.Dispatch;

/// <summary>
/// What the transport does with a token before the first poll (plan/07 §2, plan/21 §8). Part 21's third review
/// found the first-day trap this guards: a bot that served the same token before may have received its
/// updates through a webhook, and a token with a webhook answers every getUpdates with 409 — which the runbook
/// reads as "the old container is still running". The transport removes the webhook itself, once, before polling.
/// </summary>
public sealed class TransportPrepareTests
{
    [Fact]
    public async Task ALeftoverWebhookIsRemovedBeforePollingStartsAsync()
    {
        RecordingBotClient client = new() { WebhookUrl = "https://old-bot.example.com/telegram/webhook" };
        using TelegramTransport transport = new("main", client, new PollingOptions(), NullLogger.Instance);

        long? botId = await transport.PrepareAsync(CancellationToken.None);

        Assert.Equal(7123456789, botId);
        Assert.Equal("ibk_test_bot", transport.Username);
        DeleteWebhookRequest removal = Assert.Single(client.Requests.OfType<DeleteWebhookRequest>());
        Assert.False(removal.DropPendingUpdates);
        Assert.True(
            client.Requests.FindIndex(static request => request is DeleteWebhookRequest)
            < client.Requests.FindIndex(static request => request is DeleteMyCommandsRequest),
            "the webhook goes before anything else is set up");
    }

    [Fact]
    public async Task ATokenWithoutAWebhookIsLeftAloneAsync()
    {
        RecordingBotClient client = new();
        using TelegramTransport transport = new("main", client, new PollingOptions(), NullLogger.Instance);

        await transport.PrepareAsync(CancellationToken.None);

        Assert.Single(client.Requests.OfType<GetWebhookInfoRequest>());
        Assert.Empty(client.Requests.OfType<DeleteWebhookRequest>());
    }

    /// <summary>The check is a courtesy, not a gate: when Telegram refuses it, the bot still starts and the log says what to do by hand.</summary>
    [Fact]
    public async Task AFailedWebhookCheckDoesNotStopTheBotAsync()
    {
        RecordingBotClient client = new() { WebhookInfoFails = true };
        using TelegramTransport transport = new("main", client, new PollingOptions(), NullLogger.Instance);

        Assert.Equal(7123456789, await transport.PrepareAsync(CancellationToken.None));
        Assert.Contains(client.Requests, static request => request is SetChatMenuButtonRequest);
    }

    /// <summary>
    /// Owner, 2026-10-06: no 📊 button beside the field any more — every Mini App page is opened from its section of
    /// the panel. The button is set back to Telegram's default explicitly, because a bot that once set it to the Mini
    /// App keeps it until told otherwise.
    /// </summary>
    [Fact]
    public async Task TheMenuButtonIsSetBackToTelegramsDefaultAsync()
    {
        RecordingBotClient client = new();
        using TelegramTransport transport = new("main", client, new PollingOptions(), NullLogger.Instance);

        await transport.PrepareAsync(CancellationToken.None);

        SetChatMenuButtonRequest request = Assert.Single(client.Requests.OfType<SetChatMenuButtonRequest>());
        Assert.IsType<MenuButtonDefault>(request.MenuButton);
        Assert.Null(request.ChatId);
    }
}
