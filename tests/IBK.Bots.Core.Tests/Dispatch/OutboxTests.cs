using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Core.Tests.Dispatch;

/// <summary>
/// The outbox (plan/07 §7, A04): a hundred messages for one chat leave at one a second and in order, a person who
/// blocked the bot is recorded rather than retried, and a failure that is worth retrying comes back with a growing
/// wait and is eventually given up on with an incident.
/// </summary>
public sealed class OutboxTests
{
    /// <summary>Real seconds would make this test take a hundred of them; the rule is one row per chat per pass.</summary>
    private static readonly DispatchTuning Fast = new() { NotificationPass = TimeSpan.FromMilliseconds(20) };

    [Fact]
    public void ThePerChatSpacingIsOneMessageASecond() =>
        Assert.Equal(TimeSpan.FromSeconds(1), new DispatchTuning().NotificationPass);

    [DatabaseFact]
    public async Task ManyMessagesForOneChatLeaveOnePerPassAndInOrderAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(ManyMessagesForOneChatLeaveOnePerPassAndInOrderAsync), bot: "main", tuning: Fast);

        const int count = 10;
        for (int index = 0; index < count; index++)
        {
            Assert.NotNull(await harness.Notifications.EnqueueAsync(Message($"line {index}", chatId: 500)));
        }

        // One pass, one message: that is what makes the per-chat limit a property of the loop and not of a timer.
        Assert.Equal(1, await harness.Worker.RunPassAsync(CancellationToken.None));
        Assert.Single(harness.Transport!.Sent);

        for (int pass = 1; pass < count; pass++)
        {
            Assert.Equal(1, await harness.Worker.RunPassAsync(CancellationToken.None));
        }

        Assert.Equal(count, harness.Transport.Sent.Count);
        Assert.Equal(
            [.. Enumerable.Range(0, count).Select(index => $"line {index}")],
            harness.Transport.Sent.Select(static message => message.Message.Text));
        Assert.Equal(0, await harness.Outbox.CountAsync(NotificationStatuses.Pending, CancellationToken.None));
    }

    /// <summary>Messages for different chats are not made to wait for each other; that is the point of one per chat.</summary>
    [DatabaseFact]
    public async Task MessagesForDifferentChatsGoOutInTheSamePassAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(MessagesForDifferentChatsGoOutInTheSamePassAsync), bot: "main", tuning: Fast);

        for (int chat = 1; chat <= 5; chat++)
        {
            await harness.Notifications.EnqueueAsync(Message($"for {chat}", chatId: chat));
        }

        Assert.Equal(5, await harness.Worker.RunPassAsync(CancellationToken.None));
        Assert.Equal(5, harness.Transport!.Sent.Count);
    }

    /// <summary>The dedupe key is the database's job: the second attempt to say the same thing is refused, not queued.</summary>
    [DatabaseFact]
    public async Task TheSameThingIsNeverSaidTwiceAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(TheSameThingIsNeverSaidTwiceAsync), bot: "main", tuning: Fast);

        const string key = "expenses:submission:42:written";
        Assert.NotNull(await harness.Notifications.EnqueueAsync(Message("written", chatId: 10) with { DedupeKey = key }));
        Assert.Null(await harness.Notifications.EnqueueAsync(Message("written", chatId: 10) with { DedupeKey = key }));

        Assert.Equal(1, await harness.Worker.RunPassAsync(CancellationToken.None));
        Assert.Single(harness.Transport!.Sent);
    }

    /// <summary>A person who blocked the bot: recorded once, never written to again (part 23 reads the flag).</summary>
    [DatabaseFact]
    public async Task ABlockedPersonIsRecordedAndNotRetriedAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(ABlockedPersonIsRecordedAndNotRetriedAsync), bot: "main", tuning: Fast);
        harness.Transport!.OnSend = (_, _) => SendResult.Blocked("Forbidden: bot was blocked by the user");

        await harness.Notifications.EnqueueAsync(Message("hello", chatId: 77));
        Assert.Equal(1, await harness.Worker.RunPassAsync(CancellationToken.None));

        Assert.Equal(1, await harness.Outbox.CountAsync(NotificationStatuses.SkippedBlocked, CancellationToken.None));
        Assert.Equal(0, await harness.Outbox.CountAsync(NotificationStatuses.Pending, CancellationToken.None));
        Assert.Equal(0, await harness.Worker.RunPassAsync(CancellationToken.None));
    }

    /// <summary>Telegram unreachable: backed off, tried again, and after five attempts given up on with an incident.</summary>
    [DatabaseFact]
    public async Task AnUnreachableTelegramIsRetriedAndThenGivenUpOnAsync()
    {
        ControllableClock clock = new();
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AnUnreachableTelegramIsRetriedAndThenGivenUpOnAsync), clock: clock, bot: "main", tuning: Fast);
        harness.Transport!.OnSend = (_, _) => SendResult.Unavailable("connection refused");

        await harness.Notifications.EnqueueAsync(Message("please arrive", chatId: 99));

        for (int attempt = 1; attempt <= NotificationsWorker.MaximumAttempts; attempt++)
        {
            Assert.Equal(1, await harness.Worker.RunPassAsync(CancellationToken.None));
            clock.Advance(NotificationsWorker.Backoff(attempt) + TimeSpan.FromSeconds(1));
        }

        Assert.Equal(1, await harness.Outbox.CountAsync(NotificationStatuses.Error, CancellationToken.None));
        Assert.Equal(CoreEvents.NotificationFailed, Assert.Single(harness.Monitoring.Messages).Definition.Code);
    }

    /// <summary>A 429 is Telegram asking for a pause, and everything the bot sends waits — not only the refused call.</summary>
    [Fact]
    public async Task APauseAskedForByTelegramAppliesToEverySendAsync()
    {
        using IBK.Bots.Telegram.TelegramRateLimiter limiter = new();
        limiter.PauseFor(TimeSpan.FromMilliseconds(300));

        System.Diagnostics.Stopwatch waited = System.Diagnostics.Stopwatch.StartNew();
        await limiter.WaitAsync(CancellationToken.None);
        waited.Stop();

        Assert.True(waited.Elapsed >= TimeSpan.FromMilliseconds(250), $"the pause was not honoured ({waited.ElapsedMilliseconds} ms)");
    }

    /// <summary>The payload survives the round trip through the database, keyboard and all.</summary>
    [DatabaseFact]
    public async Task TheWholeMessageSurvivesTheQueueAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(TheWholeMessageSurvivesTheQueueAsync), bot: "main", tuning: Fast);

        OutgoingMessage original = new("<b>Готово</b>")
        {
            Html = true,
            InlineKeyboard = InlineKeyboard.OneButton("✅ Підтвердити", CallbackData.Render("ex", "ok", 17)),
            ReplyToMessageId = 55,
        };
        await harness.Notifications.EnqueueAsync(Message("ignored", chatId: 11) with { Message = original });

        Assert.Equal(1, await harness.Worker.RunPassAsync(CancellationToken.None));
        OutgoingMessage sent = Assert.Single(harness.Transport!.Sent).Message;
        Assert.Equal(original.Text, sent.Text);
        Assert.True(sent.Html);
        Assert.Equal(55, sent.ReplyToMessageId);
        Assert.Equal("ex:ok:17", Assert.Single(sent.InlineKeyboard!.Buttons).CallbackData);
    }

    private static Notification Message(string text, long chatId) =>
        new() { Bot = "main", Kind = NotificationKinds.Result, ChatId = chatId, Message = new OutgoingMessage(text) };
}
