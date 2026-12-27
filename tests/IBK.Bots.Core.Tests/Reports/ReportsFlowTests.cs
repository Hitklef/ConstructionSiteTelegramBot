using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Reports;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Core.Tests.Reports;

/// <summary>
/// The wizard (plan/19 §4/§7). Every test here is one conversation, in the order a person has it: which report,
/// then one screen per question, then the summary, then ▶ — and what happens when the answer is "nothing".
/// </summary>
public sealed class ReportsFlowTests
{
    /// <summary>The list is what this person's roles allow, and nothing else (plan/19 §7, fourth criterion).</summary>
    [DatabaseFact]
    public async Task TheListOffersOnlyWhatThisPersonsRolesAllowAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(TheListOffersOnlyWhatThisPersonsRolesAllowAsync));

        await bot.OpenAsync();
        Assert.Contains(bot.Text("core.report.records_by_day"), bot.Buttons);
        Assert.Contains(bot.Text("core.report.drafts"), bot.Buttons);
        Assert.Contains(bot.Text("core.report.incident"), bot.Buttons);

        await bot.OpenAsync(ReportsHarness.OfficeAccount);
        IReadOnlyList<string> office = [.. bot.Telegram.Sent.Where(static message => message.ChatId == ReportsHarness.OfficeAccount)
            .Last(static message => message.Message.ReplyKeyboard is not null).Message.ReplyKeyboard!.Rows.SelectMany(static row => row)];
        Assert.Contains(bot.Text("core.report.records_by_day"), office);
        Assert.DoesNotContain(bot.Text("core.report.drafts"), office);
    }

    /// <summary>A foreman has no reports at all, and the screen says so rather than showing an empty list.</summary>
    [DatabaseFact]
    public async Task AForemanIsToldThereAreNoneRatherThanShownAnEmptyListAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(AForemanIsToldThereAreNoneRatherThanShownAnEmptyListAsync));

        await bot.OpenAsync(ReportsHarness.ForemanAccount);
        Assert.Contains(bot.Text("report.none"), bot.MessagesTo(ReportsHarness.ForemanAccount)[^1], StringComparison.Ordinal);
    }

    /// <summary>
    /// The whole conversation, end to end: period, objects, foremen, the summary, ▶. It is the first acceptance
    /// criterion of plan/19 §7 with the office's own report in the office's own hands.
    /// </summary>
    [DatabaseFact]
    public async Task TheOfficeRunsTheRecordsReportAndGetsAnAnswerAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(TheOfficeRunsTheRecordsReportAndGetsAnAnswerAsync));
        DateOnly today = Formats.Today(bot.Clock);
        await bot.LogAsync("expenses", "expenses.written", today, bot.Foreman, bot.Site);
        await bot.LogAsync("expenses", "expenses.written", today, bot.Foreman, bot.Site);
        await bot.LogAsync("staffing", "staffing.submitted", today.AddDays(-1), bot.Foreman, bot.Sites[1]);

        await bot.OpenAsync();
        await bot.PressAsync("core.report.records_by_day");

        // The period, answered by a preset: one tap, both ends, and the second date screen is not shown.
        Assert.Contains(bot.Text("report.preset.month"), bot.Buttons);
        await bot.PressAsync("report.preset.month");

        // The objects, answered by "усі".
        Assert.Contains(bot.Site.Name, bot.Buttons);
        await bot.PressAsync("report.all");

        // The foremen, narrowed by the objects — with "усі" chosen, everybody who is one.
        Assert.Contains(bot.Foreman.FullName, bot.Buttons);
        await bot.PressAsync("report.all");

        // The summary: what was asked for, in one line.
        Assert.Contains(bot.Text("report.summary.what"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("report.filter.all_objects"), bot.Last, StringComparison.Ordinal);

        await bot.PressAsync("report.run");

        // The answer, and then the main menu — so the report is looked for among what was said, not at the end of it.
        Assert.True(bot.Said(bot.Text("core.report.records_by_day")), bot.Last);
        Assert.True(bot.Said("expenses"), bot.Last);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM core.report_runs WHERE status = 'done'"));

        // And the three buttons of plan/19 §4 under it.
        Assert.Equal(["📄 PDF", "📊 Excel", "🔁"], bot.Inline.Select(static button => button.Caption));
    }

    /// <summary>
    /// The count check: a combination of filters that cannot return a row is refused before the query, with a
    /// sentence and the summary still on screen — not with an empty file (plan/19 §4).
    /// </summary>
    [DatabaseFact]
    public async Task AFilterThatCannotReturnAnythingIsRefusedBeforeItRunsAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(AFilterThatCannotReturnAnythingIsRefusedBeforeItRunsAsync));

        await bot.OpenAsync();
        await bot.PressAsync("core.report.records_by_day");
        await bot.PressAsync("report.preset.month");
        await bot.PressAsync("report.all");
        await bot.PressAsync("report.all");
        await bot.PressAsync("report.run");

        Assert.Contains(bot.Text("report.empty"), bot.Last, StringComparison.Ordinal);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM core.report_runs WHERE status = 'empty'"));
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM core.report_runs WHERE status = 'done'"));
    }

    /// <summary>A period typed by hand, and an end before its start refused by the rule rather than by SQL.</summary>
    [DatabaseFact]
    public async Task APeriodCanBeTypedAndItsEndMustNotPrecedeItsStartAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(APeriodCanBeTypedAndItsEndMustNotPrecedeItsStartAsync));
        DateOnly today = Formats.Today(bot.Clock);
        await bot.LogAsync("expenses", "expenses.written", today.AddDays(-3), bot.Foreman, bot.Site);

        await bot.OpenAsync();
        await bot.PressAsync("core.report.records_by_day");
        await bot.SendAsync(Formats.Day(today.AddDays(-5)));

        await bot.SendAsync(Formats.Day(today.AddDays(-9)));
        Assert.Contains(bot.Text("report.to.before"), bot.Last, StringComparison.Ordinal);

        await bot.SendAsync(Formats.Day(today));
        await bot.PressAsync("report.all");
        await bot.PressAsync("report.all");
        Assert.Contains(ReportsHarness.Day(today.AddDays(-5)), bot.Last, StringComparison.Ordinal);
    }

    /// <summary>
    /// ◀️ Назад on a question is the question before it, with its own answer to change. Until part 21's third review
    /// the wizard kept its place in the draft and the engine kept the path on its stack, and going back moved only
    /// the second: the "до якої дати?" screen came up asking the objects question, and a day typed there landed in
    /// the objects filter while the period's end stayed what it was.
    /// </summary>
    [DatabaseFact]
    public async Task GoingBackFromAQuestionIsThePreviousQuestionAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(GoingBackFromAQuestionIsThePreviousQuestionAsync));
        DateOnly today = Formats.Today(bot.Clock);
        await bot.LogAsync("expenses", "expenses.written", today.AddDays(-3), bot.Foreman, bot.Site);

        await bot.OpenAsync();
        await bot.PressAsync("core.report.records_by_day");
        await bot.SendAsync(Formats.Day(today.AddDays(-5)));
        await bot.SendAsync(Formats.Day(today));
        Assert.Contains(bot.Text("report.objects.what"), bot.Last, StringComparison.Ordinal);

        // Back is the period's end again, and the day typed there is the period's end — not the objects filter.
        await bot.PressAsync(ScreenRenderer.BackKey);
        Assert.Contains(bot.Text("report.to.what"), bot.Last, StringComparison.Ordinal);
        await bot.SendAsync(Formats.Day(today.AddDays(-1)));
        Assert.Contains(bot.Text("report.objects.what"), bot.Last, StringComparison.Ordinal);

        // Ticked objects come back ticked when the person returns to that screen from the one after it.
        await bot.SendAsync(bot.Site.Name);
        await bot.PressAsync("report.done", 1);
        Assert.Contains(bot.Text("report.foremen.what"), bot.Last, StringComparison.Ordinal);
        await bot.PressAsync(ScreenRenderer.BackKey);
        Assert.Contains("✅ " + bot.Site.Name, bot.Buttons);
        await bot.PressAsync("report.done", 1);
        await bot.PressAsync("report.all");

        Assert.Contains(bot.Text("report.summary.what"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Cards.Period(today.AddDays(-5), today.AddDays(-1), bot.Admin.Language), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Site.Name, bot.Last, StringComparison.Ordinal);

        // And back from the first question is the list of reports.
        await bot.PressAsync(ScreenRenderer.BackKey);
        await bot.PressAsync(ScreenRenderer.BackKey);
        await bot.PressAsync(ScreenRenderer.BackKey);
        await bot.PressAsync(ScreenRenderer.BackKey);
        Assert.Contains(bot.Text("report.from.what"), bot.Last, StringComparison.Ordinal);
        await bot.PressAsync(ScreenRenderer.BackKey);
        Assert.Contains(bot.Text("report.pick.what"), bot.Last, StringComparison.Ordinal);
    }

    /// <summary>
    /// The objects filter as it is meant to be used: tick two, and the answer carries those two. The ✅ in front of a
    /// name is how a person sees what they have ticked without a second screen.
    /// </summary>
    [DatabaseFact]
    public async Task TickedObjectsBecomeTheFilterAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(TickedObjectsBecomeTheFilterAsync));
        DateOnly today = Formats.Today(bot.Clock);
        await bot.LogAsync("expenses", "expenses.written", today, bot.Foreman, bot.Site);
        await bot.LogAsync("staffing", "staffing.submitted", today, bot.Foreman, bot.Sites[1]);

        await bot.OpenAsync();
        await bot.PressAsync("core.report.records_by_day");
        await bot.PressAsync("report.preset.month");
        await bot.SendAsync(bot.Site.Name);

        Assert.Contains("✅ " + bot.Site.Name, bot.Buttons);
        Assert.Contains(bot.Text("report.done", 1), bot.Buttons);
        await bot.PressAsync("report.done", 1);
        await bot.PressAsync("report.all");
        Assert.Contains(bot.Site.Name, bot.Last, StringComparison.Ordinal);

        await bot.PressAsync("report.run");

        // Only the object that was ticked is in the answer.
        Assert.True(bot.Said("expenses"), bot.Last);
        Assert.DoesNotContain(bot.Messages, static message => message.Contains("staffing", StringComparison.Ordinal));
    }

    /// <summary>
    /// The dependent filter (plan/19 §7, first criterion): the foremen offered are the ones on the objects that were
    /// chosen, not everybody who happens to hold the role.
    /// </summary>
    [DatabaseFact]
    public async Task TheForemanFilterOffersOnlyTheForemenOfTheChosenObjectsAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(TheForemanFilterOffersOnlyTheForemenOfTheChosenObjectsAsync));
        UserInfo other = (await bot.Platform.Users.CreateAsync(
            new NewUser("Сергій Прораб", "+380502223344", RoleCodes.Foreman, [bot.Sites[1].Id], TelegramUserId: 111),
            actorUserId: null)).Value;
        await bot.Platform.ReloadAsync();

        await bot.OpenAsync();
        await bot.PressAsync("core.report.records_by_day");
        await bot.PressAsync("report.preset.month");
        await bot.SendAsync(bot.Site.Name);
        await bot.PressAsync("report.done", 1);

        Assert.Contains(bot.Foreman.FullName, bot.Buttons);
        Assert.DoesNotContain(other.FullName, bot.Buttons);
    }

    /// <summary>
    /// A report that asks for an incident code: the code is checked before it is accepted, and what the person typed
    /// is what the filter line shows — while the function is given the record it means.
    /// </summary>
    [DatabaseFact]
    public async Task AnIncidentCodeIsCheckedBeforeItIsAcceptedAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(AnIncidentCodeIsCheckedBeforeItIsAcceptedAsync));
        Guid correlation = Guid.NewGuid();
        long id = await bot.LogAsync("expenses", "expenses.failed", Formats.Today(bot.Clock), bot.Foreman, bot.Site, level: 3, correlation: correlation);
        await bot.LogAsync("expenses", "expenses.written", Formats.Today(bot.Clock), bot.Foreman, bot.Site, correlation: correlation);
        string code = IncidentCode.For("expenses", id);

        await bot.OpenAsync();
        await bot.PressAsync("core.report.incident");

        await bot.SendAsync("не код");
        Assert.Contains(bot.Text("report.incident.hint"), bot.Last, StringComparison.Ordinal);

        await bot.SendAsync(code);
        Assert.Contains(code, bot.Last, StringComparison.Ordinal);

        await bot.PressAsync("report.run");
        Assert.True(bot.Said(bot.Text("report.rows", 2)), bot.Last);
    }

    /// <summary>✏️ goes back to the first question; ❌ leaves without running anything.</summary>
    [DatabaseFact]
    public async Task TheSummaryCanBeChangedOrAbandonedAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(TheSummaryCanBeChangedOrAbandonedAsync));

        await bot.OpenAsync();
        await bot.PressAsync("core.report.drafts");
        Assert.Contains(bot.Text("report.foremen.what"), bot.Last, StringComparison.Ordinal);

        await bot.PressAsync("report.all");
        Assert.Contains(bot.Text("report.summary.what"), bot.Last, StringComparison.Ordinal);

        // ✏️ goes back to the first question, and ❌ leaves without anything being run.
        await bot.PressAsync("report.edit");
        Assert.Contains(bot.Text("report.foremen.what"), bot.Last, StringComparison.Ordinal);

        await bot.PressAsync("report.all");
        await bot.PressAsync("report.cancel");
        Assert.True(bot.Said(bot.Text("report.cancelled")), bot.Last);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM core.report_runs"));
    }

    /// <summary>
    /// A filter with nothing to filter by is not a question. A report asking for foremen when nobody holds the role
    /// goes straight past it rather than showing an empty screen with a "усі" button on it.
    /// </summary>
    [DatabaseFact]
    public async Task AFilterWithNothingToOfferIsSkippedAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(AFilterWithNothingToOfferIsSkippedAsync));
        await bot.Platform.Users.SetActiveAsync(bot.Foreman.Id, isActive: false, actorUserId: null);
        await bot.Platform.ReloadAsync();

        await bot.OpenAsync();
        await bot.PressAsync("core.report.drafts");

        // The only question this report asks is the foreman filter; with nobody to offer it is the summary at once.
        Assert.Contains(bot.Text("report.summary.what"), bot.Last, StringComparison.Ordinal);
    }

    /// <summary>The draft carries the answers; a restart in the middle of a report does not lose them (plan/08 §4).</summary>
    [DatabaseFact]
    public async Task TheAnswersSurviveARestartAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(TheAnswersSurviveARestartAsync));
        DateOnly today = Formats.Today(bot.Clock);
        await bot.LogAsync("expenses", "expenses.written", today, bot.Foreman, bot.Site);

        await bot.OpenAsync();
        await bot.PressAsync("core.report.records_by_day");
        await bot.PressAsync("report.preset.month");

        await bot.Platform.RestartAsync();

        await bot.PressAsync("report.all");
        await bot.PressAsync("report.all");
        Assert.Contains(bot.Text("report.summary.what"), bot.Last, StringComparison.Ordinal);
        await bot.PressAsync("report.run");
        Assert.True(bot.Said("expenses"), bot.Last);
    }

    /// <summary>The wizard lays the questions out once, and a period is one question on two screens.</summary>
    [Fact]
    public void APeriodIsOneQuestionOnTwoScreens()
    {
        FlowDraft draft = new();
        ReportInfo report = new(
            1,
            "core_records_by_day",
            "core",
            "core.report.records_by_day",
            null,
            "reports.core_records_by_day",
            [],
            1000,
            1,
            [
                new ReportParameter { Code = "period", Type = ReportParameterTypes.DateRange, SortOrder = 1 },
                new ReportParameter { Code = "objects", Type = ReportParameterTypes.ObjectMulti, SortOrder = 2 },
            ]);

        ReportWizard.Begin(draft, report);

        Assert.Equal(ReportSteps.From, ReportWizard.CurrentStep(draft));
        Assert.Equal("period", ReportWizard.Current(draft, report)!.Code);

        Assert.Equal(ReportSteps.To, ReportWizard.Advance(draft).Step);
        Assert.Equal(ReportSteps.Objects, ReportWizard.Advance(draft).Step);
        Assert.Equal(ReportSteps.Summary, ReportWizard.Advance(draft).Step);

        // A preset answers both ends at once and steps over the screen that would ask again.
        ReportWizard.Begin(draft, report);
        Assert.Equal(ReportSteps.Objects, ReportWizard.AdvancePast(draft, "period").Step);
        Assert.Equal(ReportSteps.From, ReportWizard.Restart(draft).Step);
    }
}
