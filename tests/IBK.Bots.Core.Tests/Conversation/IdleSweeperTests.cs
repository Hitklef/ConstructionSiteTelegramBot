using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Jobs;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.Tests.Conversation;

/// <summary>
/// What happens when nothing happens (plan/08 §4, A03). There is no session to close, so a conversation that stops in
/// the middle has to be noticed: a draft nobody touched is discarded with a line that names it, and a question nobody
/// answered is asked once more — once, because a second reminder is nagging and a third is noise.
/// </summary>
public sealed class IdleSweeperTests
{
    /// <summary>A03: a draft older than <c>draft.idle_minutes</c> is discarded, and the person is told what it was.</summary>
    [DatabaseFact]
    public async Task ADraftNobodyTouchedIsDiscardedWithANoteAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(ADraftNobodyTouchedIsDiscardedWithANoteAsync));
        await chat.StartFlowAsync();
        Assert.NotNull(await chat.DraftAsync());

        // Not yet: the default is thirty minutes and the foreman has had twenty-nine of them.
        chat.Clock.Advance(TimeSpan.FromMinutes(29));
        await chat.Sweeper.RunAsync(JobContext.None, CancellationToken.None);
        Assert.NotNull(await chat.DraftAsync());

        chat.Clock.Advance(TimeSpan.FromMinutes(2));
        await chat.Sweeper.RunAsync(JobContext.None, CancellationToken.None);

        Assert.Null(await chat.DraftAsync());
        Assert.Contains(chat.Text("draft.expired", DemoFlow.Menu), chat.Last, StringComparison.Ordinal);
        Assert.Contains(DemoFlow.Menu, chat.Buttons);
    }

    /// <summary>A03: a question that has been waiting is asked again exactly once.</summary>
    [DatabaseFact]
    public async Task AQuestionNobodyAnsweredIsAskedOnceMoreAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(AQuestionNobodyAnsweredIsAskedOnceMoreAsync));
        await chat.StartFlowAsync(ClarifyingFlow.Menu);
        await chat.SendAsync("багато мішків");
        Assert.Contains(ClarifyingFlow.Question, chat.Last, StringComparison.Ordinal);

        // Nine minutes is not ten.
        chat.Clock.Advance(TimeSpan.FromMinutes(9));
        await chat.Sweeper.RunAsync(JobContext.None, CancellationToken.None);
        int beforeTheReminder = chat.Messages.Count;

        chat.Clock.Advance(TimeSpan.FromMinutes(2));
        await chat.Sweeper.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Equal(beforeTheReminder + 1, chat.Messages.Count);
        Assert.Contains(ClarifyingFlow.Question, chat.Last, StringComparison.Ordinal);
        Assert.Contains(chat.Text("clarification.reminder"), chat.Last, StringComparison.Ordinal);

        // And never again, however long nobody answers.
        chat.Clock.Advance(TimeSpan.FromMinutes(11));
        await chat.Sweeper.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Equal(beforeTheReminder + 1, chat.Messages.Count);
    }

    /// <summary>UI_KIT §4: a waiting question outranks ◀️ Назад, and 🏠 Меню still gets the person out.</summary>
    [DatabaseFact]
    public async Task AWaitingQuestionComesBeforeGoingBackAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(AWaitingQuestionComesBeforeGoingBackAsync));
        await chat.StartFlowAsync(ClarifyingFlow.Menu);
        await chat.SendAsync("багато мішків");

        await chat.SendAsync(chat.Text("nav.back"));
        Assert.NotNull(await chat.DraftAsync());
        Assert.Contains(ClarifyingFlow.Question, chat.Last, StringComparison.Ordinal);

        await chat.SendAsync(chat.Text("nav.menu"));
        Assert.Null(await chat.DraftAsync());

        // Answering it is still the way out that keeps the work.
        await chat.StartFlowAsync(ClarifyingFlow.Menu);
        await chat.SendAsync("невідомо скільки");
        await chat.SendAsync("12 мішків");
        Assert.Contains(DemoFlow.Written, chat.Messages[^2], StringComparison.Ordinal);
        Assert.Null(await chat.DraftAsync());
    }

    /// <summary>The sweeper is a scheduled job of the platform, not a timer of its own (plan/08 §1, plan/10 §4).</summary>
    [DatabaseFact]
    public async Task TheSweeperIsAScheduledJobAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(TheSweeperIsAScheduledJobAsync));

        Assert.Contains(chat.Platform.Services.GetServices<IJobHandler>(), static job => job is IdleSweeper);
        Assert.Equal(JobKinds.DraftIdleSweep, chat.Sweeper.Kind);

        // Once a minute: a draft that expired at 16:31 may not be discarded at 17:00.
        JobDefinition scheduled = JobKinds.Recurring.Single(static job => job.Kind == JobKinds.DraftIdleSweep);
        Assert.Equal("* * * * *", scheduled.Cron);
    }
}
