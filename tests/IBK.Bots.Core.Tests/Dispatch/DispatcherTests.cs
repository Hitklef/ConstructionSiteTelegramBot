using System.Collections.Concurrent;
using System.Diagnostics;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Incidents;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Core.Tests.Dispatch;

/// <summary>
/// The four promises the dispatcher makes (plan/07 §7): fifty people are served at once without losing the order of
/// anybody's own messages (A01), a handler that throws for one person is that person's problem alone (A02), an update
/// that arrives twice happens once (A03), and an album is one update rather than four.
/// </summary>
public sealed class DispatcherTests
{
    /// <summary>A01: the acceptance criterion — a hundred updates a second with a handler that does nothing.</summary>
    private const int MinimumThroughput = 100;

    [DatabaseFact]
    public async Task FiftyPeopleAreServedAtOnceAndNobodysMessagesOvertakeEachOtherAsync()
    {
        RecordingHandler handler = new();
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(FiftyPeopleAreServedAtOnceAndNobodysMessagesOvertakeEachOtherAsync), bot: "main", handler: handler);

        const int people = 50;
        const int each = 6;
        List<IncomingUpdate> updates = [];
        for (int person = 1; person <= people; person++)
        {
            for (int index = 0; index < each; index++)
            {
                updates.Add(TestUpdates.Text($"{person}:{index}", chatId: person, telegramUserId: person));
            }
        }

        Stopwatch elapsed = Stopwatch.StartNew();
        foreach (IncomingUpdate update in updates)
        {
            Assert.True(await harness.Dispatcher.AcceptAsync(update, CancellationToken.None));
        }

        await handler.WaitForAsync(people * each, TimeSpan.FromSeconds(30));
        elapsed.Stop();

        // Per-chat order: what each person sent, in the order they sent it.
        for (int person = 1; person <= people; person++)
        {
            Assert.Equal(
                [.. Enumerable.Range(0, each).Select(index => $"{person}:{index}")],
                handler.TextsFor(person));
        }

        double perSecond = people * each / Math.Max(0.001, elapsed.Elapsed.TotalSeconds);
        Assert.True(perSecond >= MinimumThroughput, $"{perSecond:F0} updates/s, the budget is {MinimumThroughput}");
        Assert.Equal(people * each, await harness.Updates.CountAsync(harness.Bots.Require("main"), CancellationToken.None));
    }

    /// <summary>A02: one person's handler throws; the other person notices nothing and the first gets a code.</summary>
    [DatabaseFact]
    public async Task AFailureForOnePersonDoesNotTouchAnotherAsync()
    {
        RecordingHandler handler = new() { FailFor = 7 };
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AFailureForOnePersonDoesNotTouchAnotherAsync), bot: "main", handler: handler);

        await harness.Dispatcher.AcceptAsync(TestUpdates.Text("boom", chatId: 7, telegramUserId: 7), CancellationToken.None);
        await harness.Dispatcher.AcceptAsync(TestUpdates.Text("fine", chatId: 8, telegramUserId: 8), CancellationToken.None);
        await handler.WaitForAsync(2, TimeSpan.FromSeconds(30));

        // The person who hit it is told what happened, what happens now and the code; the other person is not written to.
        SentMessage failure = await EventuallyAsync(() => harness.Transport!.Sent.FirstOrDefault(message => message.ChatId == 7));
        Assert.Contains("Не вдалося обробити ваш запит", failure.Message.Text, StringComparison.Ordinal);
        Assert.Contains("CO-", failure.Message.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(harness.Transport!.Sent, message => message.ChatId == 8);

        // One incident, not two, and the trace says which update failed.
        MonitoringMessage monitoring = Assert.Single(harness.Monitoring.Messages);
        Assert.Equal(CoreEvents.UnhandledFailure, monitoring.Definition.Code);
    }

    /// <summary>A03: Telegram sends the same update again; the handler sees it once.</summary>
    [DatabaseFact]
    public async Task AnUpdateThatArrivesTwiceIsHandledOnceAsync()
    {
        RecordingHandler handler = new();
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AnUpdateThatArrivesTwiceIsHandledOnceAsync), bot: "main", handler: handler);

        IncomingUpdate update = TestUpdates.Text("once");
        Assert.True(await harness.Dispatcher.AcceptAsync(update, CancellationToken.None));
        Assert.False(await harness.Dispatcher.AcceptAsync(update, CancellationToken.None));

        await handler.WaitForAsync(1, TimeSpan.FromSeconds(30));
        await Task.Delay(200);
        Assert.Single(handler.Handled);
        Assert.Equal(1, await harness.Updates.CountAsync(harness.Bots.Require("main"), CancellationToken.None));
    }

    /// <summary>Four photos of one receipt reach a handler that wants albums as one update with four photos.</summary>
    [DatabaseFact]
    public async Task AnAlbumBecomesOneUpdateWithEveryPhotoAsync()
    {
        RecordingHandler handler = new();
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AnAlbumBecomesOneUpdateWithEveryPhotoAsync),
            bot: "main",
            handler: handler,
            tuning: new DispatchTuning { MediaGroupWindow = TimeSpan.FromMilliseconds(150) });

        for (int index = 0; index < 4; index++)
        {
            await harness.Dispatcher.AcceptAsync(TestUpdates.Photo($"file-{index}", mediaGroupId: "album-1"), CancellationToken.None);
        }

        await handler.WaitForAsync(1, TimeSpan.FromSeconds(30));
        IncomingUpdate album = Assert.Single(handler.Handled);
        Assert.Equal(4, album.Photos.Count);
        Assert.Equal(4, album.AlbumUpdateIds.Count);

        // Every part of the album was claimed, and every part is recorded as handled.
        Assert.Equal(4, await harness.Updates.CountAsync(harness.Bots.Require("main"), CancellationToken.None));
    }

    /// <summary>A handler that refuses albums — the lifted module — still sees each photo on its own.</summary>
    [DatabaseFact]
    public async Task AHandlerThatRefusesAlbumsSeesEveryPhotoSeparatelyAsync()
    {
        RecordingHandler handler = new() { Albums = false };
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AHandlerThatRefusesAlbumsSeesEveryPhotoSeparatelyAsync), bot: "main", handler: handler);

        for (int index = 0; index < 3; index++)
        {
            await harness.Dispatcher.AcceptAsync(TestUpdates.Photo($"file-{index}", mediaGroupId: "album-2"), CancellationToken.None);
        }

        await handler.WaitForAsync(3, TimeSpan.FromSeconds(30));
        Assert.All(handler.Handled, update => Assert.Single(update.Photos));
    }

    /// <summary>A handler that takes longer than its budget is cancelled, and the person is told to try again.</summary>
    [DatabaseFact]
    public async Task AHandlerOverItsBudgetIsCancelledAndTheUserIsToldAsync()
    {
        RecordingHandler handler = new() { HandlerBudget = TimeSpan.FromMilliseconds(200), Hang = true };
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AHandlerOverItsBudgetIsCancelledAndTheUserIsToldAsync), bot: "main", handler: handler);

        await harness.Dispatcher.AcceptAsync(TestUpdates.Text("slow"), CancellationToken.None);

        SentMessage message = await EventuallyAsync(() => harness.Transport!.Sent is [SentMessage first, ..] ? first : null);
        Assert.Contains("Спробуйте ще раз", message.Message.Text, StringComparison.Ordinal);
        Assert.Equal(CoreEvents.HandlerTimeout, Assert.Single(harness.Monitoring.Messages).Definition.Code);
    }

    /// <summary>UI_KIT §3: every press is answered, whoever owns it — and a button nobody owns still says something.</summary>
    [DatabaseFact]
    public async Task EveryButtonPressIsAnsweredAsync()
    {
        ToastHandler expenses = new();
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(EveryButtonPressIsAnsweredAsync),
            bot: "main",
            handler: null,
            tuning: null,
            callbacks: [expenses]);

        await harness.Dispatcher.AcceptAsync(TestUpdates.Callback("ex:ok:17"), CancellationToken.None);
        await harness.Dispatcher.AcceptAsync(TestUpdates.Callback("st:ok:1"), CancellationToken.None);

        await EventuallyAsync(() => harness.Transport!.Answered.Count == 2 ? "answered" : null);
        Assert.Contains(harness.Transport!.Answered, answer => answer.EndsWith(":Записано", StringComparison.Ordinal));
        Assert.Contains(harness.Transport.Answered, answer => answer.EndsWith(":Уже оброблено", StringComparison.Ordinal));
        Assert.Equal(new CallbackData("ex", "ok", 17), expenses.Seen);
    }

    private static async Task<T> EventuallyAsync<T>(Func<T?> read, int attempts = 150)
        where T : class
    {
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            if (read() is { } value)
            {
                return value;
            }

            await Task.Delay(20);
        }

        Assert.Fail("the expected value never appeared");
        throw new InvalidOperationException();
    }

    /// <summary>A callback handler that says what to show in the toast, so the dispatcher's answer can be seen.</summary>
    private sealed class ToastHandler : ICallbackHandler
    {
        public string Prefix => CallbackPrefixes.Expenses;

        public CallbackData? Seen { get; private set; }

        public Task<string?> HandleAsync(CallbackData data, IncomingUpdate update, CancellationToken cancellationToken)
        {
            Seen = data;
            return Task.FromResult<string?>("Записано");
        }
    }

    /// <summary>A handler that remembers what it was given, and fails on demand for one person.</summary>
    private sealed class RecordingHandler : IUpdateHandler
    {
        private readonly ConcurrentQueue<IncomingUpdate> _handled = [];

        public IReadOnlyList<IncomingUpdate> Handled => [.. _handled];

        /// <summary>The Telegram account whose updates throw.</summary>
        public long? FailFor { get; init; }

        public bool Albums { get; init; } = true;

        public bool Hang { get; init; }

        public TimeSpan HandlerBudget { get; init; } = UpdateHandlerDefaults.Budget;

        public string ModuleFor(IncomingUpdate update) => ModuleCodes.Core;

        public bool CollectsMediaGroups => Albums;

        public TimeSpan Budget => HandlerBudget;

        public IReadOnlyList<string> TextsFor(long chatId) =>
            [.. _handled.Where(update => update.ChatId == chatId).Select(static update => update.Text ?? string.Empty)];

        public async Task HandleAsync(IncomingUpdate update, CancellationToken cancellationToken)
        {
            _handled.Enqueue(update);
            if (FailFor == update.TelegramUserId)
            {
                throw new InvalidOperationException("the handler could not do it");
            }

            if (Hang)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
        }

        public async Task WaitForAsync(int count, TimeSpan budget)
        {
            using CancellationTokenSource deadline = new(budget);
            while (_handled.Count < count)
            {
                await Task.Delay(10, deadline.Token);
            }
        }
    }
}
