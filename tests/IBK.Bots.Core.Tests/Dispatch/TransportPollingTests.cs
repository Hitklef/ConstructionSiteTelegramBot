using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Telegram;
using Microsoft.Extensions.Logging.Abstractions;
using Telegram.Bot;
using Telegram.Bot.Requests;

namespace IBK.Bots.Core.Tests.Dispatch;

/// <summary>
/// The long poll's deadline (plan/07 §2). Telegram holds <c>getUpdates</c> open for <c>Polling:TimeoutSeconds</c> when
/// there is nothing to deliver, and part 07 sent it through the same HTTP client as every message — whose deadline
/// was 30 seconds, the same as the hold. The first evening on the server every quiet poll ended as "Bot API Request
/// timed out", with a restart and two lines in the monitoring group every half minute. The poll now has a client of
/// its own whose deadline outlasts the hold, and the sending client keeps its 30 seconds.
/// </summary>
public sealed class TransportPollingTests
{
    private const string Token = "7123456789:AAHdqTcvCH1vGWJxfSeofSAs0K5PALDsaw";

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(30)]
    [InlineData(50)]
    [InlineData(120)]
    public void TheLongPollsDeadlineOutlastsItsHoldForEveryAllowedSetting(int seconds)
    {
        TimeSpan deadline = TelegramClientFactory.PollingTimeout(new PollingOptions { TimeoutSeconds = seconds });

        Assert.Equal(TimeSpan.FromSeconds(seconds) + TelegramClientFactory.RequestTimeout, deadline);
    }

    /// <summary>Two clients per bot, each made once: the one that sends keeps the ordinary deadline, the one that polls gets the long one.</summary>
    [Fact]
    public void ABotHasASendingClientAndAPollingClient()
    {
        using TelegramClientFactory factory = new(new OneBot(new PollingOptions { TimeoutSeconds = 30 }));

        ITelegramBotClient? sender = factory.Find("main");
        ITelegramBotClient? poller = factory.FindForPolling("main");

        Assert.NotNull(sender);
        Assert.NotNull(poller);
        Assert.NotSame(sender, poller);
        Assert.Same(sender, factory.Find("main"));
        Assert.Same(poller, factory.FindForPolling("main"));
        Assert.Equal(TelegramClientFactory.RequestTimeout, sender.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(60), poller.Timeout);
        Assert.Null(factory.FindForPolling("nobody"));
    }

    [Fact]
    public async Task TheLongPollGoesThroughThePollingClientAsync()
    {
        RecordingBotClient sender = new();
        RecordingBotClient poller = new();
        using CancellationTokenSource stop = new();
        poller.OnPoll = stop.Cancel;
        using TelegramTransport transport = new("main", sender, new PollingOptions { TimeoutSeconds = 30 }, NullLogger.Instance, poller);

        await foreach (IncomingUpdate _ in transport.ReceiveAsync(stop.Token))
        {
            Assert.Fail("an empty poll delivers nothing");
        }

        GetUpdatesRequest poll = Assert.Single(poller.Requests.OfType<GetUpdatesRequest>());
        Assert.Equal(30, poll.Timeout);
        Assert.Empty(sender.Requests);
    }

    /// <summary>A catalogue of one enabled bot with a token, as the factory reads it.</summary>
    private sealed class OneBot(PollingOptions polling) : IBotInstanceCatalog
    {
        public IReadOnlyList<string> Names => ["main"];

        public BotInstanceOptions Resolve(string name) =>
            name == "main"
                ? new BotInstanceOptions { Enabled = true, Token = Token, Modules = [], MonitoringChatId = -100123, Polling = polling }
                : throw new KeyNotFoundException(name);
    }
}
