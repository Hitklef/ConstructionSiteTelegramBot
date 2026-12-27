using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Notifications;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Core.Tests.Notifications;

/// <summary>
/// What the owner actually asked for (plan/23 §7, NOTIFICATIONS §3): a person who sends something from a building
/// site is told it arrived, told if it is taking unusually long, and told what became of it — once. Every rule is
/// here rather than in the modules, so these tests are the proof for all of them at once.
/// </summary>
public sealed class NotificationTests
{
    private const string Subject = "submission";

    /// <summary>A01: the acknowledgement is sent, not queued — it answers a tap somebody is still looking at.</summary>
    [DatabaseFact]
    public async Task AnAcknowledgementGoesOutAtOnceAsync()
    {
        await using NotifyHarness bot = await NotifyHarness.StartAsync(nameof(AnAcknowledgementGoesOutAtOnceAsync));

        int? card = await bot.AcknowledgeAsync();

        Assert.NotNull(card);
        Assert.Single(bot.Platform.Transport!.Sent);
        Assert.Contains("⏳", bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Site.Name, bot.Last, StringComparison.Ordinal);

        // Nothing was queued: a queued acknowledgement is one that arrives after the person has put the phone away.
        Assert.Equal(0, await bot.QueuedAsync());
    }

    /// <summary>A06: a dependency that is down is said out loud, with what happens instead (NOTIFICATIONS §3.7).</summary>
    [DatabaseFact]
    public async Task ADegradedDependencyIsSaidHonestlyAsync()
    {
        await using NotifyHarness bot = await NotifyHarness.StartAsync(nameof(ADegradedDependencyIsSaidHonestlyAsync));

        bot.Platform.ServiceState.Degrade(Dependencies.Ai, Dependencies.TextKey(Dependencies.Ai));
        await bot.AcknowledgeAsync();

        Assert.Contains(bot.Text(Dependencies.TextKey(Dependencies.Ai)), bot.Last, StringComparison.Ordinal);
        Assert.False(bot.Platform.ServiceState.IsHealthy(Dependencies.Ai));

        // And when it works again, the next person hears nothing about it.
        bot.Platform.ServiceState.Restore(Dependencies.Ai);
        await bot.AcknowledgeAsync(subjectId: 2);
        Assert.DoesNotContain(bot.Text(Dependencies.TextKey(Dependencies.Ai)), bot.Last, StringComparison.Ordinal);
    }

    /// <summary>A02/A08: the notice is a row, it waits its time, it is sent once, and never twice.</summary>
    [DatabaseFact]
    public async Task TheProgressNoticeComesOnceAndOnlyWhenItIsTrueAsync()
    {
        await using NotifyHarness bot = await NotifyHarness.StartAsync(nameof(TheProgressNoticeComesOnceAndOnlyWhenItIsTrueAsync));

        await bot.AcknowledgeAsync();
        int after = bot.Platform.Transport!.Sent.Count;

        // It is a row, due later — which is what makes it survive the process that queued it.
        Assert.Equal(1, await bot.ScheduledAsync(Core.Jobs.JobKinds.NotifyProgress));

        bot.Clock.Advance(TimeSpan.FromSeconds(50));
        await bot.Platform.Scheduler.RunDueAsync(CancellationToken.None);

        Assert.Equal(after + 1, bot.Platform.Transport.Sent.Count);
        Assert.Contains(bot.Text("notify.progress"), bot.Last, StringComparison.Ordinal);

        // The module was asked first; a notice about work that finished would be noise.
        Assert.True(bot.Status.Asked > 0);
    }

    /// <summary>A02: the work finished in time, so nothing is said — silence is the right answer here.</summary>
    [DatabaseFact]
    public async Task NoProgressNoticeWhenTheWorkIsAlreadyDoneAsync()
    {
        await using NotifyHarness bot = await NotifyHarness.StartAsync(nameof(NoProgressNoticeWhenTheWorkIsAlreadyDoneAsync));

        await bot.AcknowledgeAsync();
        int after = bot.Platform.Transport!.Sent.Count;

        bot.Status.Set(Subject, 1, ProcessingStates.Done, "готово", bot.Clock.UtcNow);
        bot.Clock.Advance(TimeSpan.FromSeconds(50));
        await bot.Platform.Scheduler.RunDueAsync(CancellationToken.None);

        Assert.Equal(after, bot.Platform.Transport.Sent.Count);
    }

    /// <summary>A03: the result replaces the card it answers, and a repeat of it changes nothing.</summary>
    [DatabaseFact]
    public async Task AResultEditsTheCardItAnswersAndNeverArrivesTwiceAsync()
    {
        await using NotifyHarness bot = await NotifyHarness.StartAsync(nameof(AResultEditsTheCardItAnswersAndNeverArrivesTwiceAsync));

        int? card = await bot.AcknowledgeAsync();
        int sent = bot.Platform.Transport!.Sent.Count;

        await bot.Platform.Notify.ResultAsync(bot.Subject(), new FlowResult(ProcessingStates.Done, "Записав 1 850,00 грн"), card);

        // Edited, not added: one message per action is what makes a chat readable a week later (UI_KIT §1.5).
        Assert.Single(bot.Platform.Transport.Edited);
        Assert.Equal(sent + 1, bot.Platform.Transport.Sent.Count);
        Assert.Contains("✅", bot.Platform.Transport.Edited[^1].Message.Text, StringComparison.Ordinal);

        // And nothing was queued for it: the answer went where the question was.
        Assert.Equal(0, await bot.QueuedAsync());

        // The same result again, this time with no card to edit: the dedup key is what stops it.
        await bot.Platform.Notify.ResultAsync(bot.Subject(), new FlowResult(ProcessingStates.Done, "Записав 1 850,00 грн"));
        await bot.Platform.Notify.ResultAsync(bot.Subject(), new FlowResult(ProcessingStates.Done, "Записав 1 850,00 грн"));
        Assert.Equal(1, await bot.QueuedAsync());
    }

    /// <summary>A03: a result that cannot edit its card is still owed to the person, as a message of its own.</summary>
    [DatabaseFact]
    public async Task AResultWithNoCardLeftIsStillDeliveredAsync()
    {
        await using NotifyHarness bot = await NotifyHarness.StartAsync(nameof(AResultWithNoCardLeftIsStillDeliveredAsync));

        await bot.Platform.Notify.ResultAsync(bot.Subject(), new FlowResult(ProcessingStates.NeedsYou, "Не зміг прочитати суму"));

        Assert.Equal(1, await bot.Platform.Worker.RunPassAsync(CancellationToken.None));
        Assert.Contains("❓", bot.Last, StringComparison.Ordinal);
    }

    /// <summary>A04: two events about one subject inside the window arrive as one message listing both.</summary>
    [DatabaseFact]
    public async Task TwoEventsInTheWindowBecomeOneMessageAsync()
    {
        await using NotifyHarness bot = await NotifyHarness.StartAsync(nameof(TwoEventsInTheWindowBecomeOneMessageAsync));

        await bot.Platform.Notify.StatusAsync(
            bot.Subject(),
            new StatusEvent("approved", ProcessingStates.InProgress, "notify.next.in_progress"));

        // Nothing has gone out: it is waiting to see whether anything joins it.
        Assert.Equal(0, await bot.Platform.Worker.RunPassAsync(CancellationToken.None));

        bot.Clock.Advance(TimeSpan.FromSeconds(10));
        await bot.Platform.Notify.StatusAsync(
            bot.Subject(),
            new StatusEvent("rejected", ProcessingStates.Rejected, "notify.next.rejected", Comment: "цього не привозили"));

        // One row, not two — and the rejection's reason travels with it rather than a minute behind.
        Assert.Equal(1, await bot.QueuedAsync());

        bot.Clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(1, await bot.Platform.Worker.RunPassAsync(CancellationToken.None));
        Assert.Contains("цього не привозили", bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("notify.next.in_progress"), bot.Last, StringComparison.Ordinal);
        Assert.Contains("❌", bot.Last, StringComparison.Ordinal);
    }

    /// <summary>
    /// A single event keeps its comment too: the headline is the event, the reviewer's words go beneath it. Until
    /// 2026-10-07 only a message of two or more events showed them.
    /// </summary>
    [DatabaseFact]
    public async Task ASingleEventShowsItsCommentAsync()
    {
        await using NotifyHarness bot = await NotifyHarness.StartAsync(nameof(ASingleEventShowsItsCommentAsync));

        await bot.Platform.Notify.StatusAsync(
            bot.Subject(),
            new StatusEvent("posted", ProcessingStates.Done, "notify.next.done", Comment: "18 мішків, 2 пошкоджені"));

        bot.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(1, await bot.Platform.Worker.RunPassAsync(CancellationToken.None));
        Assert.Contains(bot.Text("notify.comment", "18 мішків, 2 пошкоджені"), bot.Last, StringComparison.Ordinal);
    }

    /// <summary>
    /// A status event joins only a status-event row that nobody has tried to send yet. A result that Telegram could not
    /// take is pending with its retry ahead — until 2026-10-02 the event was written over it, so the card with its
    /// buttons went out as the event's text and the result was lost.
    /// </summary>
    [DatabaseFact]
    public async Task AnEventDoesNotRewriteAResultWaitingForItsRetryAsync()
    {
        await using NotifyHarness bot = await NotifyHarness.StartAsync(nameof(AnEventDoesNotRewriteAResultWaitingForItsRetryAsync));

        await bot.Platform.Notify.ResultAsync(bot.Subject(), new FlowResult(ProcessingStates.Done, "Записав"));
        bot.Platform.Transport!.OnSend = (_, _) => new SendResult(SendOutcome.Unavailable, null, "502");
        Assert.Equal(1, await bot.Platform.Worker.RunPassAsync(CancellationToken.None)); // tried, failed, rescheduled
        bot.Platform.Transport.OnSend = null;

        await bot.Platform.Notify.StatusAsync(bot.Subject(), new StatusEvent("ordered", ProcessingStates.InProgress, "notify.next.in_progress"));
        Assert.Equal(2, await bot.QueuedAsync());

        bot.Clock.Advance(TimeSpan.FromMinutes(2));
        int before = bot.Platform.Transport.Sent.Count;
        Assert.Equal(1, await bot.Platform.Worker.RunPassAsync(CancellationToken.None)); // one per chat and pass
        Assert.Equal(1, await bot.Platform.Worker.RunPassAsync(CancellationToken.None));
        string[] texts = [.. bot.Platform.Transport.Sent.Skip(before).Select(static sent => sent.Message.Text)];
        Assert.Contains(texts, text => text.Contains("Записав", StringComparison.Ordinal));
        Assert.Contains(texts, text => text.Contains(bot.Text("notify.next.in_progress"), StringComparison.Ordinal));
    }

    /// <summary>An event that arrives after the window went out is a message of its own, as it should be.</summary>
    [DatabaseFact]
    public async Task AnEventAfterTheWindowIsItsOwnMessageAsync()
    {
        await using NotifyHarness bot = await NotifyHarness.StartAsync(nameof(AnEventAfterTheWindowIsItsOwnMessageAsync));

        await bot.Platform.Notify.StatusAsync(bot.Subject(), new StatusEvent("approved", ProcessingStates.InProgress, "notify.next.in_progress"));
        bot.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(1, await bot.Platform.Worker.RunPassAsync(CancellationToken.None));

        await bot.Platform.Notify.StatusAsync(bot.Subject(), new StatusEvent("ordered", ProcessingStates.InProgress, "notify.next.in_progress"));
        bot.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(1, await bot.Platform.Worker.RunPassAsync(CancellationToken.None));
    }

    /// <summary>A05: somebody who blocked the bot hears nothing, and hears it all again when they come back.</summary>
    [DatabaseFact]
    public async Task ABlockedPersonHearsNothingUntilTheyReturnAsync()
    {
        await using NotifyHarness bot = await NotifyHarness.StartAsync(nameof(ABlockedPersonHearsNothingUntilTheyReturnAsync));

        await bot.Platform.Notify.ResultAsync(bot.Subject(), new FlowResult(ProcessingStates.Done, "Записав"));
        Assert.Equal(1, await bot.QueuedAsync());

        // Telegram only tells us when we try; the worker records it and stops queueing for them.
        await bot.Platform.Users.SetBotBlockedAsync(bot.User.Id, blocked: true);
        await bot.Platform.ReloadAsync();
        await bot.Platform.Notify.StatusAsync(bot.Subject(), new StatusEvent("ordered", ProcessingStates.InProgress, "notify.next.in_progress"));
        Assert.Equal(1, await bot.QueuedAsync());

        // What was already queued is marked as not sent, and then they press Start.
        await bot.BlockQueuedAsync();
        Assert.Equal(0, await bot.QueuedAsync());

        await bot.Platform.Services.GetRequiredService<BlockedUsers>()
            .WelcomeBackAsync(bot.Platform.UserDirectory.FindById(bot.User.Id)!, CancellationToken.None);
        await bot.Platform.ReloadAsync();

        Assert.Null(bot.Platform.UserDirectory.FindById(bot.User.Id)!.BotBlockedAt);
        Assert.Equal(1, await bot.QueuedAsync());
    }

    /// <summary>A07: off by default; on, it lists today's items from every provider at the time an admin set.</summary>
    [DatabaseFact]
    public async Task TheDailySummaryIsOptInAndListsTodayAsync()
    {
        await using NotifyHarness bot = await NotifyHarness.StartAsync(nameof(TheDailySummaryIsOptInAndListsTodayAsync));

        bot.Status.Set(Subject, 1, ProcessingStates.Done, "Чек на 1 850,00 грн", bot.Clock.UtcNow);
        await bot.Platform.DailySummary.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Equal(0, await bot.QueuedAsync());

        await bot.Platform.SettingsAdministration.SetOverrideAsync(
            DailySummaryJob.EnabledSetting, SettingScopes.UserScope, bot.User.Id, "true", actorUserId: null);
        await bot.Platform.ReloadAsync();

        await bot.Platform.DailySummary.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Equal(1, await bot.Platform.Worker.RunPassAsync(CancellationToken.None));
        Assert.Contains("Чек на 1 850,00 грн", bot.Last, StringComparison.Ordinal);

        // Its schedule is the setting, not the cron: an admin moving the time moves tonight's message.
        Assert.Equal(18, Core.Localization.Formats.Local(bot.Platform.DailySummary.NextRun(bot.Clock.UtcNow)!.Value).Hour);
    }

    /// <summary>Nothing is sent to somebody with nothing to report — rule 8's "nothing else" is load-bearing.</summary>
    [DatabaseFact]
    public async Task ASummaryIsNotSentToSomebodyWhoSentNothingAsync()
    {
        await using NotifyHarness bot = await NotifyHarness.StartAsync(nameof(ASummaryIsNotSentToSomebodyWhoSentNothingAsync));

        await bot.Platform.SettingsAdministration.SetOverrideAsync(
            DailySummaryJob.EnabledSetting, SettingScopes.UserScope, bot.User.Id, "true", actorUserId: null);
        await bot.Platform.ReloadAsync();

        await bot.Platform.DailySummary.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Equal(0, await bot.QueuedAsync());
    }
}

/// <summary>
/// One foreman, one object, one module that keeps track of its submissions, and the whole platform behind them —
/// so that each test above reads as the situation it is about.
/// </summary>
public sealed class NotifyHarness : IAsyncDisposable
{
    private const string BotName = "main";

    private NotifyHarness(MasterDataHarness platform, UserInfo person, ObjectInfo site, TestStatusProvider status)
    {
        Platform = platform;
        User = person;
        Site = site;
        Status = status;
    }

    public MasterDataHarness Platform { get; }

    public UserInfo User { get; }

    public ObjectInfo Site { get; }

    /// <summary>The module's own knowledge of where things have got to.</summary>
    public TestStatusProvider Status { get; }

    public ControllableClock Clock => Platform.Clock!;

    /// <summary>What the person is looking at, decoded as their phone renders it.</summary>
    public string Last => Platform.Transport!.Sent.Count > 0
        ? System.Net.WebUtility.HtmlDecode(Platform.Transport.Sent[^1].Message.Text)
        : string.Empty;

    public string Text(string key, params object?[] arguments) => Platform.Texts.Resolve(key, User.Language, arguments);

    public static async Task<NotifyHarness> StartAsync(string purpose)
    {
        TestStatusProvider status = new();
        MasterDataHarness platform = await MasterDataHarness.CreateAsync(
            purpose,
            clock: new ControllableClock(),
            bot: BotName,
            modules: [new DemoModule(status: status)]);

        ObjectInfo site = (await platform.Objects.CreateAsync(new NewObject("S0", "ЖК Сонячний"), actorUserId: null)).Value;
        UserInfo person = (await platform.Users.CreateAsync(
            new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, [site.Id], TelegramUserId: 100),
            actorUserId: null)).Value;

        await platform.ReloadAsync();
        return new NotifyHarness(platform, platform.UserDirectory.FindById(person.Id)!, site, status);
    }

    /// <summary>What a module raises when something arrives: the acknowledgement of NOTIFICATIONS §3.1.</summary>
    public Task<int?> AcknowledgeAsync(long subjectId = 1) =>
        Platform.Notify.AcknowledgeAsync(Subject(subjectId), BotName, User.TelegramUserId!.Value, "acknowledgement", [Site.Name]);

    public NotifySubject Subject(long subjectId = 1) =>
        new(ModuleCodes.Expenses, "submission", subjectId, User.Id, Site.Id, "чек 14:32");

    /// <summary>How many messages are waiting in the outbox for this person.</summary>
    public Task<int> QueuedAsync() =>
        CountAsync(
            "SELECT count(*) FROM core.notifications WHERE recipient_user_id = @user AND status = 'pending'",
            ("user", User.Id));

    /// <summary>How many rows the scheduler holds of one kind.</summary>
    public Task<int> ScheduledAsync(string kind) =>
        CountAsync("SELECT count(*) FROM core.scheduled_jobs WHERE kind = @kind AND status = 'scheduled'", ("kind", kind));

    /// <summary>What the outbox worker does when Telegram says the person blocked the bot.</summary>
    public Task BlockQueuedAsync() =>
        ExecuteAsync(
            "UPDATE core.notifications SET status = 'skipped_blocked' WHERE recipient_user_id = @user AND status = 'pending'",
            ("user", User.Id));

    public ValueTask DisposeAsync() => Platform.DisposeAsync();

    private async Task<int> CountAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using NpgsqlCommand command = await CommandAsync(sql, parameters);
        return (int)(long)(await command.ExecuteScalarAsync(CancellationToken.None))!;
    }

    private async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using NpgsqlCommand command = await CommandAsync(sql, parameters);
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    private async Task<NpgsqlCommand> CommandAsync(string sql, (string Name, object Value)[] parameters)
    {
        NpgsqlConnection connection = await Platform.Services
            .GetRequiredService<Data.IDatabaseConnections>().Runtime.OpenConnectionAsync(CancellationToken.None);
        NpgsqlCommand command = new(sql, connection);
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }
}
