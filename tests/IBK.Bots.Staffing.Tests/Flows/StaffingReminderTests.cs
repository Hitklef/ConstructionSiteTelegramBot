using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Localization;
using IBK.Bots.Staffing.Infrastructure.Reminders;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Staffing.Tests.Flows;

/// <summary>
/// The first reminder in the system, end to end (plan/10 §4, plan/14 §7): one rule on a site, in the evening, only
/// while the day has no report. Every foreman on the site hears once; the moment one of them sends a timesheet,
/// nobody hears at all — because what is missing belongs to the object, not to a person.
/// </summary>
public sealed class StaffingReminderTests
{
    [DatabaseFact]
    public async Task EveryForemanOfASiteWithoutATimesheetIsRemindedOnceAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(EveryForemanOfASiteWithoutATimesheetIsRemindedOnceAsync));
        await RuleAsync(bot);

        // 18:00 Kyiv on a Monday: the rule is due, the day has nothing, so both foremen of the site are written to.
        bot.Clock.Set(Formats.FromKyiv(Formats.Today(bot.Clock), new TimeOnly(18, 1)));
        await bot.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        await bot.Platform.Worker.RunPassAsync(CancellationToken.None);

        Assert.Contains(bot.MessagesTo(StaffingHarness.Account), message => message.Contains(bot.Text("staffing.reminder.missing", Formats.Day(Formats.Today(bot.Clock)), bot.Site.Name), StringComparison.Ordinal));
        Assert.Contains(bot.MessagesTo(StaffingHarness.OtherAccount), message => message.Contains(bot.Site.Name, StringComparison.Ordinal));

        // The object's name is in the text, because a foreman with three sites has to know which one is meant.
        Assert.Contains("Соняшник", bot.Last, StringComparison.Ordinal);

        // A second pass the same evening says nothing more: one reminder a day is the whole promise.
        int before = bot.Telegram.Sent.Count;
        await bot.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        await bot.Platform.Worker.RunPassAsync(CancellationToken.None);
        Assert.Equal(before, bot.Telegram.Sent.Count);
    }

    [DatabaseFact]
    public async Task NobodyIsRemindedOnceTheSiteHasATimesheetAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(NobodyIsRemindedOnceTheSiteHasATimesheetAsync));
        await RuleAsync(bot);

        // One of the two foremen sent it; the other is not nagged about a day that is done.
        await bot.WrittenAsync(bot.Other, bot.Site, Formats.Today(bot.Clock), "Петро", "Іван");

        bot.Clock.Set(Formats.FromKyiv(Formats.Today(bot.Clock), new TimeOnly(18, 1)));
        await bot.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        await bot.Platform.Worker.RunPassAsync(CancellationToken.None);

        Assert.DoesNotContain(bot.Messages, message => message.Contains(bot.Text("reminder.title"), StringComparison.Ordinal));
        Assert.DoesNotContain(bot.MessagesTo(StaffingHarness.OtherAccount), message => message.Contains(bot.Text("reminder.title"), StringComparison.Ordinal));
        Assert.Equal(
            ReminderOutcomes.SkippedDone,
            (string?)await bot.ScalarAsync("SELECT outcome FROM core.reminder_deliveries ORDER BY id DESC LIMIT 1"));
    }

    /// <summary>The kind itself, asked the way the evaluator asks it.</summary>
    [DatabaseFact]
    public async Task TheKindAnswersForTheObjectAndForThePersonAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(TheKindAnswersForTheObjectAndForThePersonAsync), sites: 2);
        IReminderKind kind = Assert.Single(
            bot.Platform.Services.GetServices<IReminderKind>(),
            static candidate => candidate.Code == StaffingMissing.KindCode);
        DateOnly today = Formats.Today(bot.Clock);

        Assert.Equal(ModuleCodes.Staffing, kind.ModuleCode);
        Assert.True(await kind.IsMissingAsync(bot.Foreman.Id, bot.Site.Id, today, CancellationToken.None));
        Assert.True(await kind.IsMissingAsync(bot.Foreman.Id, null, today, CancellationToken.None));

        await bot.WrittenAsync(bot.Other, bot.Site, today, "Петро");

        // The object's day is done — for everybody, whoever sent it.
        Assert.False(await kind.IsMissingAsync(bot.Foreman.Id, bot.Site.Id, today, CancellationToken.None));
        Assert.False(await kind.IsMissingAsync(bot.Other.Id, bot.Site.Id, today, CancellationToken.None));

        // The second site is untouched, and a rule on the person is about what that person sent.
        Assert.True(await kind.IsMissingAsync(bot.Foreman.Id, bot.Sites[1].Id, today, CancellationToken.None));
        Assert.True(await kind.IsMissingAsync(bot.Foreman.Id, null, today, CancellationToken.None));
        Assert.False(await kind.IsMissingAsync(bot.Other.Id, null, today, CancellationToken.None));

        // Yesterday is a different question entirely.
        Assert.True(await kind.IsMissingAsync(bot.Other.Id, bot.Site.Id, today.AddDays(-1), CancellationToken.None));
    }

    /// <summary>👷 Подати зараз opens the report flow on the object the rule was about.</summary>
    [DatabaseFact]
    public async Task TheButtonOpensTheFlowOnTheRightObjectAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(TheButtonOpensTheFlowOnTheRightObjectAsync), sites: 2);
        await RuleAsync(bot, bot.Sites[1]);

        bot.Clock.Set(Formats.FromKyiv(Formats.Today(bot.Clock), new TimeOnly(18, 1)));
        await bot.Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        await bot.Platform.Worker.RunPassAsync(CancellationToken.None);

        Assert.Contains("Волошка", bot.Last, StringComparison.Ordinal);
        string start = bot.Text("reminder.start");
        Assert.Equal(start, Assert.Single(bot.Inline).Caption);

        Assert.Null(await bot.TapAsync(Assert.Single(bot.Inline).CallbackData));

        // The object step is behind us: the flow opened on «Волошка» and asks which day.
        Assert.Contains(bot.Text("date.what"), bot.Last, StringComparison.Ordinal);
        Assert.Contains("Волошка", bot.Last, StringComparison.Ordinal);

        await bot.SendAsync(bot.Text("date.today", Formats.Day(Formats.Today(bot.Clock))));
        await bot.SendAsync("Петро, Іван");
        await bot.SendAsync(bot.Text("confirm.yes"));
        Assert.Equal(2, (await bot.Reports.CurrentAsync(bot.Sites[1].Id, Formats.Today(bot.Clock)))!.PeopleCount);
    }

    /// <summary>One rule: this site, 18:00 Kyiv, weekdays, only while the day is missing.</summary>
    private static async Task RuleAsync(StaffingHarness bot, ObjectInfo? site = null)
    {
        Result<ReminderRule> rule = await bot.Platform.Reminders.CreateAsync(
            new NewReminderRule(
                ModuleCodes.Staffing,
                StaffingMissing.KindCode,
                ReminderScopes.ObjectScope,
                (site ?? bot.Site).Id,
                new TimeOnly(18, 0),
                [1, 2, 3, 4, 5]),
            actorUserId: null);
        Assert.True(rule.IsSuccess, rule.Error?.ToString());
    }
}
