using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Core.Tests.Reminders;

/// <summary>
/// The one thing the owner asked for by name (plan/10 §4, A05): a foreman who has not sent today's report is told
/// once, a foreman who has sent it is left alone, and the button under the message opens the right flow on the right
/// object. Everything here runs against the real tables, because "exactly once" is a claim about a unique index.
/// </summary>
public sealed class ReminderTests
{
    /// <summary>16:00 Kyiv on the Monday the clock starts on — after the rule's time, so the evaluator has work.</summary>
    private static ControllableClock AtFivePastFour() =>
        new(new DateTimeOffset(2026, 3, 2, 14, 5, 0, TimeSpan.Zero));

    /// <summary>A05: one message, with the button, and nothing more however often the evaluator runs.</summary>
    [DatabaseFact]
    public async Task AForemanWhoOwesAReportIsRemindedExactlyOnceAsync()
    {
        TestReminderKind kind = new(DemoFlow.FlowCode);
        ControllableClock clock = AtFivePastFour();
        await using ConversationHarness chat = await ConversationHarness.StartAsync(
            nameof(AForemanWhoOwesAReportIsRemindedExactlyOnceAsync), reminder: kind, clock: clock);

        await CreateRuleAsync(chat, kind);
        await chat.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Equal(1, await chat.Platform.Worker.RunPassAsync(CancellationToken.None));

        OutgoingMessage sent = chat.Telegram.Sent[^1].Message;
        Assert.Contains(chat.Text(TestReminderKind.Text, "02.03"), sent.Text, StringComparison.Ordinal);
        InlineButton button = Assert.Single(sent.InlineKeyboard!.Buttons);
        Assert.Equal(chat.Text("reminder.start"), button.Caption);

        // Again, and again: the delivery row is the guarantee, so a second evaluation the same day says nothing.
        int messages = chat.Telegram.Sent.Count;
        await chat.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        clock.Advance(TimeSpan.FromHours(3));
        await chat.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Equal(0, await chat.Platform.Worker.RunPassAsync(CancellationToken.None));
        Assert.Equal(messages, chat.Telegram.Sent.Count);
    }

    /// <summary>
    /// The module's own question fails after the claim was taken — a database blip in <c>IsMissingAsync</c>: the
    /// claim goes back with the failure, and the retry a minute later still reminds the person. Until 2026-10-02 only
    /// the enqueue gave the claim back, so the retry found the day already «sent» and nobody was reminded.
    /// </summary>
    [DatabaseFact]
    public async Task AFailureInTheModulesQuestionDoesNotSpendTheDaysReminderAsync()
    {
        int asked = 0;
        TestReminderKind kind = new(DemoFlow.FlowCode, missing: (_, _, _) => ++asked == 1 ? throw new InvalidOperationException("the staffing database blinked") : true);
        ControllableClock clock = AtFivePastFour();
        await using ConversationHarness chat = await ConversationHarness.StartAsync(
            nameof(AFailureInTheModulesQuestionDoesNotSpendTheDaysReminderAsync), reminder: kind, clock: clock);

        await CreateRuleAsync(chat, kind);
        await Assert.ThrowsAsync<InvalidOperationException>(() => chat.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None));
        Assert.Equal(0, await chat.Platform.Worker.RunPassAsync(CancellationToken.None));

        clock.Advance(TimeSpan.FromMinutes(1));
        await chat.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Equal(1, await chat.Platform.Worker.RunPassAsync(CancellationToken.None));
        Assert.Contains(chat.Text(TestReminderKind.Text, "02.03"), chat.Telegram.Sent[^1].Message.Text, StringComparison.Ordinal);
    }

    /// <summary>A05: the foreman who already sent one hears nothing, and the module is asked exactly once whether he did.</summary>
    [DatabaseFact]
    public async Task AForemanWhoAlreadySentOneIsLeftAloneAsync()
    {
        TestReminderKind kind = new(DemoFlow.FlowCode, missing: static (_, _, _) => false);
        await using ConversationHarness chat = await ConversationHarness.StartAsync(
            nameof(AForemanWhoAlreadySentOneIsLeftAloneAsync), reminder: kind, clock: AtFivePastFour());

        ReminderRule rule = await CreateRuleAsync(chat, kind);
        await chat.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);

        Assert.Equal(0, await chat.Platform.Worker.RunPassAsync(CancellationToken.None));
        Assert.Equal((chat.User.Id, chat.Site.Id, new DateOnly(2026, 3, 2)), Assert.Single(kind.Asked));

        // It is recorded as skipped rather than forgotten, which is what an admin screen shows beside the rule.
        ReminderStatistics statistics = await chat.Platform.Reminders.StatisticsAsync(rule.Id);
        Assert.Equal(0, statistics.Sent);
        Assert.Equal(1, statistics.SkippedDone);

        // And it is not asked a second time today: the claim was spent on the answer.
        await chat.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Single(kind.Asked);
    }

    /// <summary>A05: 👷 Подати зараз opens the flow with the object already chosen.</summary>
    [DatabaseFact]
    public async Task TheButtonOpensTheFlowOnTheRightObjectAsync()
    {
        TestReminderKind kind = new(DemoFlow.FlowCode);
        await using ConversationHarness chat = await ConversationHarness.StartAsync(
            nameof(TheButtonOpensTheFlowOnTheRightObjectAsync), sites: 3, reminder: kind, clock: AtFivePastFour());

        await CreateRuleAsync(chat, kind);
        await chat.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        await chat.Platform.Worker.RunPassAsync(CancellationToken.None);

        string callback = chat.Telegram.Sent[^1].Message.InlineKeyboard!.Buttons.Single().CallbackData;
        Assert.Null(await chat.TapAsync(callback));

        // The draft is open on that object — the picker the foreman would have had to walk through is skipped.
        DraftState? draft = await chat.DraftAsync();
        Assert.NotNull(draft);
        Assert.Equal(DemoFlow.FlowCode, draft.FlowCode);
        Assert.Equal(chat.Site.Id, draft.Draft.ObjectId);
    }

    /// <summary>A press from somebody else's phone opens nothing (SECURITY §4).</summary>
    [DatabaseFact]
    public async Task SomebodyElsesReminderOpensNothingAsync()
    {
        TestReminderKind kind = new(DemoFlow.FlowCode);
        await using ConversationHarness chat = await ConversationHarness.StartAsync(
            nameof(SomebodyElsesReminderOpensNothingAsync), reminder: kind, clock: AtFivePastFour());

        await CreateRuleAsync(chat, kind);
        await chat.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        await chat.Platform.Worker.RunPassAsync(CancellationToken.None);
        string callback = chat.Telegram.Sent[^1].Message.InlineKeyboard!.Buttons.Single().CallbackData;

        // The id is real and the payload is well-formed; only the phone is wrong.
        await chat.AddPersonAsync("Інший Прораб", "+380501234568", RoleCodes.Foreman, telegramUserId: 777);
        Assert.Equal(chat.Text("callback.expired"), await chat.TapAsAsync(callback, account: 777));
        Assert.Null(await chat.DraftAsync());
    }

    /// <summary>A conversation already underway is never overwritten; the person chooses.</summary>
    [DatabaseFact]
    public async Task AnOpenConversationIsNotOverwrittenAsync()
    {
        TestReminderKind kind = new(DemoFlow.FlowCode);
        await using ConversationHarness chat = await ConversationHarness.StartAsync(
            nameof(AnOpenConversationIsNotOverwrittenAsync), reminder: kind, clock: AtFivePastFour());

        await CreateRuleAsync(chat, kind);
        await chat.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        await chat.Platform.Worker.RunPassAsync(CancellationToken.None);
        string callback = chat.Telegram.Sent[^1].Message.InlineKeyboard!.Buttons.Single().CallbackData;

        await chat.StartFlowAsync(ClarifyingFlow.Menu);
        await chat.SendAsync("багато мішків");

        // The press asks rather than acting, and the clarifying flow is still the one that is open.
        Assert.Null(await chat.TapAsync(callback));
        Assert.Contains(chat.Text("reminder.busy"), chat.Last, StringComparison.Ordinal);
        Assert.Equal(ClarifyingFlow.FlowCode, (await chat.DraftAsync())!.FlowCode);

        // "Почати нове" is the answer that drops it; only then does the reminder's flow open.
        InlineKeyboard keyboard = chat.Telegram.Sent[^1].Message.InlineKeyboard!;
        string fresh = keyboard.Buttons.Last().CallbackData;
        await chat.TapAsync(fresh);
        Assert.Equal(DemoFlow.FlowCode, (await chat.DraftAsync())!.FlowCode);
    }

    /// <summary>A rule only fires on the days it names, and only after the time it names.</summary>
    [DatabaseFact]
    public async Task ARuleFiresOnItsOwnDaysAndTimeAsync()
    {
        TestReminderKind kind = new(DemoFlow.FlowCode);
        // 13:00 Kyiv on Monday: before 16:00, so nothing is due yet.
        ControllableClock clock = new(new DateTimeOffset(2026, 3, 2, 11, 0, 0, TimeSpan.Zero));
        await using ConversationHarness chat = await ConversationHarness.StartAsync(
            nameof(ARuleFiresOnItsOwnDaysAndTimeAsync), reminder: kind, clock: clock);

        await CreateRuleAsync(chat, kind);
        await chat.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Equal(0, await chat.Platform.Worker.RunPassAsync(CancellationToken.None));

        // 16:05 the same Monday: due.
        clock.Advance(TimeSpan.FromHours(3) + TimeSpan.FromMinutes(5));
        await chat.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Equal(1, await chat.Platform.Worker.RunPassAsync(CancellationToken.None));

        // Saturday, well after 16:00, is not one of its days.
        clock.Advance(TimeSpan.FromDays(5));
        await chat.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Equal(0, await chat.Platform.Worker.RunPassAsync(CancellationToken.None));

        // Monday again is.
        clock.Advance(TimeSpan.FromDays(2));
        await chat.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Equal(1, await chat.Platform.Worker.RunPassAsync(CancellationToken.None));
    }

    /// <summary>A paused rule says nothing, and resuming it makes it say things again.</summary>
    [DatabaseFact]
    public async Task APausedRuleSaysNothingAsync()
    {
        TestReminderKind kind = new(DemoFlow.FlowCode);
        ControllableClock clock = AtFivePastFour();
        await using ConversationHarness chat = await ConversationHarness.StartAsync(
            nameof(APausedRuleSaysNothingAsync), reminder: kind, clock: clock);

        ReminderRule rule = await CreateRuleAsync(chat, kind);
        Assert.True((await chat.Platform.Reminders.SetStatusAsync(rule.Id, ReminderStatuses.Paused, actorUserId: null)).IsSuccess);

        await chat.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Equal(0, await chat.Platform.Worker.RunPassAsync(CancellationToken.None));

        clock.Advance(TimeSpan.FromDays(1));
        Assert.True((await chat.Platform.Reminders.SetStatusAsync(rule.Id, ReminderStatuses.Active, actorUserId: null)).IsSuccess);
        await chat.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Equal(1, await chat.Platform.Worker.RunPassAsync(CancellationToken.None));

        // "Deleted" is a status, not a DELETE: the rule is gone from the list and its history is still there.
        Assert.True((await chat.Platform.Reminders.SetStatusAsync(rule.Id, ReminderStatuses.Deleted, actorUserId: null)).IsSuccess);
        Assert.Empty(await chat.Platform.Reminders.ListAsync());
        Assert.Equal(1, (await chat.Platform.Reminders.StatisticsAsync(rule.Id)).Sent);
    }

    /// <summary>A rule nobody could act on is refused when it is written, not when it fires.</summary>
    [DatabaseFact]
    public async Task ARuleIsRefusedWhenItCannotMeanAnythingAsync()
    {
        TestReminderKind kind = new(DemoFlow.FlowCode);
        await using ConversationHarness chat = await ConversationHarness.StartAsync(
            nameof(ARuleIsRefusedWhenItCannotMeanAnythingAsync), reminder: kind);

        Assert.Equal(
            ReminderErrors.KindUnknown,
            (await Create(chat, "no.such.kind", chat.Site.Id)).Error!.Code);

        Assert.Equal(
            ReminderErrors.ScopeNotFound,
            (await Create(chat, kind.Code, 987654)).Error!.Code);

        Assert.Equal(
            ReminderErrors.DaysInvalid,
            (await chat.Platform.Reminders.CreateAsync(
                new NewReminderRule(ModuleCodes.Expenses, kind.Code, ReminderScopes.ObjectScope, chat.Site.Id, new TimeOnly(16, 0), [0, 9]),
                actorUserId: null)).Error!.Code);

        Assert.Empty(await chat.Platform.Reminders.ListAsync());
    }

    private static Task<Result<ReminderRule>> Create(ConversationHarness chat, string kind, long scopeId) =>
        chat.Platform.Reminders.CreateAsync(
            new NewReminderRule(ModuleCodes.Expenses, kind, ReminderScopes.ObjectScope, scopeId, new TimeOnly(16, 0)),
            actorUserId: null);

    /// <summary>The rule of A05: object, 16:00, Monday to Friday, only when something is actually missing.</summary>
    private static async Task<ReminderRule> CreateRuleAsync(ConversationHarness chat, TestReminderKind kind)
    {
        Result<ReminderRule> created = await chat.Platform.Reminders.CreateAsync(
            new NewReminderRule(
                ModuleCodes.Expenses,
                kind.Code,
                ReminderScopes.ObjectScope,
                chat.Site.Id,
                new TimeOnly(16, 0),
                [1, 2, 3, 4, 5]),
            actorUserId: null);

        Assert.True(created.IsSuccess, created.Error?.ToString());
        return created.Value;
    }
}
