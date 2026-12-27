using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Localization;
using IBK.Bots.Staffing.Application.Abstractions;
using IBK.Bots.Staffing.Infrastructure;
using IBK.Bots.Staffing.Infrastructure.Callbacks;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Staffing.Tests.Flows;

/// <summary>
/// The report flow end to end (plan/14 §4, §7): three taps and one message write a timesheet, a second report for
/// the same day replaces the first and keeps it, «як минулого разу» spares the typing, and ↩️ takes it back while
/// the window is open. Everything here is the real engine, the real store and a real PostgreSQL.
/// </summary>
public sealed class ReportFlowTests
{
    /// <summary>plan/14 §7 (1): object, day, the names, ✅ — and the timesheet is in.</summary>
    [DatabaseFact]
    public async Task ThreeTapsAndOneMessageWriteATimesheetAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(ThreeTapsAndOneMessageWriteATimesheetAsync), sites: 2);

        await bot.OpenAsync();
        Assert.Contains(bot.Text("object.what"), bot.Last, StringComparison.Ordinal);

        // Tap 1: the object. Tap 2: the day — and «📋 Мої записи» is on the same screen, costing nobody a step.
        await bot.SendAsync(bot.Buttons.First(caption => caption.Contains("Соняшник", StringComparison.Ordinal)));
        Assert.Contains(bot.Text("date.what"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("staffing.day.records"), bot.Buttons);

        DateOnly today = Formats.Today(bot.Clock);
        await bot.SendAsync(bot.Text("date.today", Formats.Day(today)));
        Assert.Contains(bot.Text("staffing.names"), bot.Last, StringComparison.Ordinal);

        // The message: names as they were written, in one line.
        await bot.SendAsync("Петренко П., Іваненко І.\nКоваль О.");
        Assert.Contains(bot.Text("confirm.what"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("staffing.card.where", "Соняшник", Formats.Day(today)), bot.Last, StringComparison.Ordinal);
        Assert.Contains("1) Петренко П.", bot.Last, StringComparison.Ordinal);
        Assert.Contains("3) Коваль О.", bot.Last, StringComparison.Ordinal);
        Assert.DoesNotContain(bot.Text("staffing.card.replaces", string.Empty, string.Empty)[..12], bot.Last, StringComparison.Ordinal);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM staffing.reports"));

        // Tap 3: ✅.
        await bot.SendAsync(bot.Text("confirm.yes"));

        StaffingReport report = (await bot.Reports.CurrentAsync(bot.Site.Id, today))!;
        Assert.Equal((bot.Foreman.Id, today, ReportStatuses.Current, 3), (report.UserId, report.WorkDate, report.Status, report.PeopleCount));
        Assert.Equal(["Петренко П.", "Іваненко І.", "Коваль О."], report.People.Select(static person => person.NameRaw));
        Assert.Equal([1, 2, 3], report.People.Select(static person => person.Position));
        Assert.Equal("ПЕТРЕНКО П.", report.People[0].NameNormalized);
        Assert.Null(report.SupersededBy);

        // Both dates are kept, and they are not the same thing (the owner's requirement).
        Assert.Equal(bot.Clock.UtcNow, report.SubmittedAt, TimeSpan.FromSeconds(5));
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM core.audit_log WHERE action = 'staffing.report_submitted'"));
        Assert.Single(bot.Platform.Monitoring.Messages, message => message.Definition.Code == StaffingEvents.Submitted);

        // What the person reads: what was written, and ↩️ while the window is open.
        Assert.Contains(bot.Text("staffing.result.submitted"), bot.Card, StringComparison.Ordinal);
        Assert.Contains("Петренко П., Іваненко І., Коваль О.", bot.Card, StringComparison.Ordinal);
        Assert.Contains(bot.Text("staffing.result.next", 60), bot.Card, StringComparison.Ordinal);
        Assert.Equal([bot.Text("staffing.btn.undo")], bot.Inline.Select(static button => button.Caption));
    }

    /// <summary>plan/14 §7 (2): the date matrix, each refusal naming the rule it broke.</summary>
    [DatabaseFact]
    public async Task TheDateIsCheckedAgainstTheCalendarTheFutureAndThePolicyAsync()
    {
        // A Monday, so "yesterday" is a Sunday and the backdate limit of two days reaches Saturday.
        await using StaffingHarness bot = await StaffingHarness.StartAsync(
            nameof(TheDateIsCheckedAgainstTheCalendarTheFutureAndThePolicyAsync),
            clock: new ControllableClock(new DateTimeOffset(2026, 9, 21, 6, 0, 0, TimeSpan.Zero)));

        await bot.OpenAsync();
        Assert.Contains(bot.Text("date.what"), bot.Last, StringComparison.Ordinal);

        await bot.SendAsync("31.02");
        Assert.Contains(bot.Text("date.format_error"), bot.Last, StringComparison.Ordinal);

        await bot.SendAsync("хтозна коли");
        Assert.Contains(bot.Text("date.format_error"), bot.Last, StringComparison.Ordinal);

        // A bare дд.мм that has not happened yet is read as last year's, so the future is named in full.
        await bot.SendAsync("25.09.2026");
        Assert.Contains(bot.Text("date.future"), bot.Last, StringComparison.Ordinal);

        // Two days back is the default limit: 18.09 is three days before 21.09.
        await bot.SendAsync("18.09");
        Assert.Contains(bot.Text("date.too_old", 2), bot.Last, StringComparison.Ordinal);

        // With an override of seven for this person, the same date passes.
        await bot.Platform.SettingsAdministration.SetOverrideAsync("staffing.max_backdate_days", SettingScopes.UserScope, bot.Foreman.Id, "7", actorUserId: null);
        await bot.ReloadAsync();
        await bot.SendAsync("18.09");
        Assert.Contains(bot.Text("staffing.names"), bot.Last, StringComparison.Ordinal);

        await bot.SendAsync("Петро");
        await bot.SendAsync(bot.Text("confirm.yes"));
        StaffingReport report = (await bot.Reports.CurrentAsync(bot.Site.Id, new DateOnly(2026, 9, 18)))!;
        Assert.Equal(new DateOnly(2026, 9, 18), report.WorkDate);
        Assert.NotEqual(report.WorkDate, DateOnly.FromDateTime(report.SubmittedAt.UtcDateTime));
    }

    /// <summary>plan/14 §7 (3): the second report replaces the first, warns before it does, and keeps it.</summary>
    [DatabaseFact]
    public async Task ASecondReportReplacesTheFirstAndTheHistoryKeepsBothAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(ASecondReportReplacesTheFirstAndTheHistoryKeepsBothAsync));
        DateOnly today = Formats.Today(bot.Clock);
        StaffingReport first = await bot.WrittenAsync(bot.Other, bot.Site, today, "Петро", "Іван");

        bot.Clock.Advance(TimeSpan.FromHours(2));
        await bot.OpenAsync();
        await bot.SendAsync(bot.Text("date.today", Formats.Day(today)));
        await bot.SendAsync("Петро, Іван, Олег");

        // The card says whose report is about to be replaced and when it was sent — before anything is written.
        Assert.Contains(bot.Text("staffing.card.replaces", bot.Other.FullName, Formats.Time(first.SubmittedAt)), bot.Last, StringComparison.Ordinal);
        Assert.Equal(ReportStatuses.Current, (await bot.Reports.FindAsync(first.Id))!.Status);

        await bot.SendAsync(bot.Text("confirm.yes"));

        StaffingReport replaced = (await bot.Reports.FindAsync(first.Id))!;
        StaffingReport current = (await bot.Reports.CurrentAsync(bot.Site.Id, today))!;
        Assert.Equal(ReportStatuses.Superseded, replaced.Status);
        Assert.Equal(current.Id, replaced.SupersededBy);
        Assert.Equal((bot.Foreman.Id, 3), (current.UserId, current.PeopleCount));
        Assert.Equal(2, await bot.CountAsync("SELECT count(*) FROM staffing.reports"));
        Assert.Equal(5, await bot.CountAsync("SELECT count(*) FROM staffing.report_people"));

        // The person is told it was an update, and whose report it replaced.
        Assert.Contains(bot.Text("staffing.result.replaced"), bot.Card, StringComparison.Ordinal);
        Assert.Contains(bot.Text("staffing.result.replaced.note", bot.Other.FullName, Formats.Time(first.SubmittedAt)), bot.Card, StringComparison.Ordinal);
        Assert.Single(bot.Platform.Monitoring.Messages, message => message.Definition.Code == StaffingEvents.Replaced);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM core.audit_log WHERE action = 'staffing.report_replaced'"));
    }

    /// <summary>The database refuses two current reports for one object and day, whatever the code does.</summary>
    [DatabaseFact]
    public async Task TheDatabaseKeepsOneCurrentReportPerObjectAndDayAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(TheDatabaseKeepsOneCurrentReportPerObjectAndDayAsync));
        DateOnly today = Formats.Today(bot.Clock);
        await bot.WrittenAsync(bot.Foreman, bot.Site, today, "Петро");

        await Assert.ThrowsAsync<Npgsql.PostgresException>(async () =>
        {
            await using Npgsql.NpgsqlConnection connection = await bot.Platform.OpenOwnerAsync();
            await using Npgsql.NpgsqlCommand command = new(
                "INSERT INTO staffing.reports (object_id, user_id, work_date, status, people_count) VALUES (@o, @u, @d, 'current', 1)",
                connection);
            command.Parameters.AddWithValue("o", bot.Site.Id);
            command.Parameters.AddWithValue("u", bot.Foreman.Id);
            command.Parameters.AddWithValue("d", NpgsqlTypes.NpgsqlDbType.Date, today);
            await command.ExecuteNonQueryAsync();
        });

        // A cancelled or superseded row leaves the day free, which is what makes replacing and re-sending work.
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM staffing.reports"));
    }

    /// <summary>plan/14 §4: «👥 Як минулого разу» offers the list this person wrote for this object before.</summary>
    [DatabaseFact]
    public async Task TheLastListIsOfferedAsAButtonAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(TheLastListIsOfferedAsAButtonAsync));
        DateOnly today = Formats.Today(bot.Clock);
        await bot.WrittenAsync(bot.Foreman, bot.Site, today.AddDays(-1), "Петренко П.", "Іваненко І.", "Коваль О.");

        await bot.OpenAsync();
        await bot.SendAsync(bot.Text("date.today", Formats.Day(today)));

        // The previous list is shown to be read, and offered as one button.
        Assert.Contains(bot.Text("staffing.names.previous", Formats.Day(today.AddDays(-1))), bot.Last, StringComparison.Ordinal);
        Assert.Contains("Петренко П., Іваненко І., Коваль О.", bot.Last, StringComparison.Ordinal);
        string button = bot.Text("staffing.names.yesterday", 3);
        Assert.Contains(button, bot.Buttons);

        await bot.SendAsync(button);
        Assert.Contains(bot.Text("confirm.what"), bot.Last, StringComparison.Ordinal);
        await bot.SendAsync(bot.Text("confirm.yes"));

        StaffingReport report = (await bot.Reports.CurrentAsync(bot.Site.Id, today))!;
        Assert.Equal(["Петренко П.", "Іваненко І.", "Коваль О."], report.People.Select(static person => person.NameRaw));
    }

    /// <summary>A list nobody could mean is refused on the spot, with the rule it broke.</summary>
    [DatabaseFact]
    public async Task AnEmptyOrAbsurdListIsRefusedAtTheStepAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(AnEmptyOrAbsurdListIsRefusedAtTheStepAsync));
        await bot.OpenAsync();
        await bot.SendAsync(bot.Text("date.today", Formats.Day(Formats.Today(bot.Clock))));

        await bot.SendAsync(",,,  ;");
        Assert.Contains(bot.Text("staffing.names.hint"), bot.Last, StringComparison.Ordinal);

        await bot.SendAsync(string.Join(",", Enumerable.Range(0, 120).Select(static index => $"Людина {index}")));
        Assert.Contains(bot.Text("staffing.names.too_many", 100), bot.Last, StringComparison.Ordinal);

        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM staffing.reports"));

        // And one real name is enough.
        await bot.SendAsync("Петро");
        await bot.SendAsync(bot.Text("confirm.yes"));
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM staffing.reports WHERE status = 'current'"));
    }

    /// <summary>plan/05 §4: with <c>confirm.staffing</c> off the card is not drawn and the person is told why.</summary>
    [DatabaseFact]
    public async Task WithConfirmationOffTheTimesheetIsWrittenWithoutTheCardAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(WithConfirmationOffTheTimesheetIsWrittenWithoutTheCardAsync));
        await bot.Platform.SettingsAdministration.SetGlobalAsync("confirm.staffing", "false", actorUserId: null);
        await bot.ReloadAsync();

        await bot.ReportAsync("Петро, Іван");

        Assert.DoesNotContain(bot.Messages, message => message.Contains(bot.Text("confirm.what"), StringComparison.Ordinal));
        Assert.Contains(bot.Text("staffing.result.submitted"), bot.Card, StringComparison.Ordinal);
        Assert.Contains(bot.Text("confirm.skipped"), bot.Card, StringComparison.Ordinal);
        Assert.Equal(2, (await bot.Reports.CurrentAsync(bot.Site.Id, Formats.Today(bot.Clock)))!.PeopleCount);
    }

    /// <summary>plan/14 §4: «📋 Мої записи» is what is submitted and, more to the point, what is not.</summary>
    [DatabaseFact]
    public async Task MyRecordsShowEveryObjectIncludingTheOnesStillMissingAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(MyRecordsShowEveryObjectIncludingTheOnesStillMissingAsync), sites: 2);
        DateOnly today = Formats.Today(bot.Clock);
        StaffingReport report = await bot.WrittenAsync(bot.Foreman, bot.Site, today, "Петро", "Іван");

        await bot.OpenAsync();
        await bot.SendAsync(bot.Buttons.First(caption => caption.Contains("Соняшник", StringComparison.Ordinal)));
        await bot.SendAsync(bot.Text("staffing.day.records"));

        Assert.Contains(bot.Text("staffing.records.what", Formats.Day(today)), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("staffing.records.submitted", "Соняшник", Formats.Time(report.SubmittedAt), 2, bot.Text("staffing.people.few")), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("staffing.records.missing", "Волошка"), bot.Last, StringComparison.Ordinal);

        // ↩️ is offered for what can still be taken back, and taking it back frees the day.
        string undo = bot.Text("staffing.records.undo", "Соняшник");
        Assert.Contains(undo, bot.Buttons);
        await bot.SendAsync(undo);
        Assert.Contains(bot.Text("staffing.toast.cancelled"), bot.Last, StringComparison.Ordinal);

        StaffingReport cancelled = (await bot.Reports.FindAsync(report.Id))!;
        Assert.Equal((ReportStatuses.Cancelled, bot.Foreman.Id), (cancelled.Status, cancelled.CancelledBy));
        Assert.NotNull(cancelled.CancelledAt);
        Assert.Null(await bot.Reports.CurrentAsync(bot.Site.Id, today));
        Assert.Contains(bot.Text("staffing.records.missing", "Соняшник"), bot.Last, StringComparison.Ordinal);
        Assert.Single(bot.Platform.Monitoring.Messages, message => message.Definition.Code == StaffingEvents.Cancelled);
    }

    /// <summary>
    /// «Усі об'єкти» (owner's decision 2026-09-28) may report on every site and is waiting on none of them: «📋 Мої
    /// записи» lists what this person sent and what they are assigned to by name — not every object marked «ще нема».
    /// </summary>
    [DatabaseFact]
    public async Task MyRecordsOfSomebodyWithEveryObjectListWhatTheySentAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(MyRecordsOfSomebodyWithEveryObjectListWhatTheySentAsync), sites: 2);
        await bot.Platform.Users.AssignObjectsAsync(bot.Foreman.Id, [], actorUserId: null);
        await bot.Platform.Users.SetAllObjectsAsync(bot.Foreman.Id, true, actorUserId: null);
        await bot.ReloadAsync();
        DateOnly today = Formats.Today(bot.Clock);
        StaffingReport report = await bot.WrittenAsync(bot.Foreman, bot.Site, today, "Петро", "Іван");

        await bot.OpenAsync();
        await bot.SendAsync(bot.Buttons.First(caption => caption.Contains("Соняшник", StringComparison.Ordinal)));
        await bot.SendAsync(bot.Text("staffing.day.records"));

        Assert.Contains(bot.Text("staffing.records.submitted", "Соняшник", Formats.Time(report.SubmittedAt), 2, bot.Text("staffing.people.few")), bot.Last, StringComparison.Ordinal);
        Assert.DoesNotContain(bot.Text("staffing.records.missing", "Волошка"), bot.Last, StringComparison.Ordinal);
    }

    /// <summary>↩️ on the result card, and the same press once the window has closed.</summary>
    [DatabaseFact]
    public async Task UndoWorksOnTheCardAndOnlyInsideTheWindowAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(UndoWorksOnTheCardAndOnlyInsideTheWindowAsync));
        await bot.ReportAsync("Петро, Іван");
        await bot.SendAsync(bot.Text("confirm.yes"));
        StaffingReport report = (await bot.Reports.CurrentAsync(bot.Site.Id, Formats.Today(bot.Clock)))!;

        bot.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(bot.Text("staffing.toast.window", 60), await bot.TapAsync(StaffingCallbacks.Undo(report.Id)));
        Assert.Equal(ReportStatuses.Current, (await bot.Reports.FindAsync(report.Id))!.Status);

        // A second report inside the window, taken back from its own card: the message becomes the record of it.
        await bot.ReportAsync("Петро");
        await bot.SendAsync(bot.Text("confirm.yes"));
        StaffingReport second = (await bot.Reports.CurrentAsync(bot.Site.Id, Formats.Today(bot.Clock)))!;
        Assert.Equal(bot.Text("staffing.toast.cancelled"), await bot.PressAsync("staffing.btn.undo"));
        Assert.Equal(ReportStatuses.Cancelled, (await bot.Reports.FindAsync(second.Id))!.Status);

        // The card the button was under is rewritten in place, and there is nothing left to press on it.
        Assert.Contains(bot.Text("staffing.result.cancelled"), bot.Card, StringComparison.Ordinal);
        Assert.Empty(bot.Inline);

        // ↩️ pressed again, on a copy of the card: cancelled already, not «замінено» (until 2026-10-02 both read the same).
        Assert.Equal(bot.Text("staffing.toast.cancelled_already"), await bot.TapAsync(StaffingCallbacks.Undo(second.Id)));
    }

    /// <summary>
    /// ✏️ from the card brings the list just typed back onto the names screen, to copy and correct — not last
    /// time's list (plan/14 §4; until 2026-10-02 one typo in twelve names meant typing twelve names again).
    /// </summary>
    [DatabaseFact]
    public async Task EditFromTheCardShowsTheListJustTypedAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(EditFromTheCardShowsTheListJustTypedAsync));
        await bot.ReportAsync("Петренко П., Іваненко І.\nКоваль О.");
        Assert.Contains(bot.Text("confirm.what"), bot.Last, StringComparison.Ordinal);

        await bot.SendAsync(bot.Text("confirm.edit"));

        Assert.Contains(bot.Text("staffing.names"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("staffing.names.typed"), bot.Last, StringComparison.Ordinal);
        Assert.Contains("Петренко П., Іваненко І., Коваль О.", bot.Last, StringComparison.Ordinal);

        // Corrected and confirmed: the record is the corrected list.
        await bot.SendAsync("Петренко П., Іваненко І., Коваль О., Шевченко Т.");
        await bot.SendAsync(bot.Text("confirm.yes"));
        Assert.Equal(4, (await bot.Reports.CurrentAsync(bot.Site.Id, Formats.Today(bot.Clock)))!.PeopleCount);
    }

    /// <summary>SECURITY §3, part 24: ↩️ on somebody else's timesheet is a toast for them and a line for the group.</summary>
    [DatabaseFact]
    public async Task AnotherPersonsUndoIsRefusedAndReportedAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(AnotherPersonsUndoIsRefusedAndReportedAsync));
        StaffingReport report = await bot.WrittenAsync(bot.Other, bot.Site, Formats.Today(bot.Clock), "Петро");

        Assert.Equal(bot.Text("callback.expired"), await bot.TapAsync(StaffingCallbacks.Undo(report.Id)));

        Assert.Equal(ReportStatuses.Current, (await bot.Reports.FindAsync(report.Id))!.Status);
        Assert.Single(bot.Platform.Monitoring.Messages, message => message.Definition.Code == CoreEvents.CallbackRefused);
        Assert.Equal(bot.Text("callback.expired"), await bot.TapAsync(StaffingCallbacks.Undo(987_654_321)));
    }

    /// <summary>NOTIFICATIONS §2: the status provider speaks the platform's states and offers ↩️ where it applies.</summary>
    [DatabaseFact]
    public async Task TheStatusProviderSpeaksThePlatformsStatesAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(TheStatusProviderSpeaksThePlatformsStatesAsync), sites: 2);
        DateOnly today = Formats.Today(bot.Clock);
        StaffingReport first = await bot.WrittenAsync(bot.Foreman, bot.Site, today, "Петро");
        await bot.WrittenAsync(bot.Foreman, bot.Site, today, "Петро", "Іван");
        StaffingReport other = await bot.WrittenAsync(bot.Foreman, bot.Sites[1], today, "Олег");
        Assert.True(await bot.Service.CancelAsync(other.Id, bot.Foreman, CancellationToken.None) is { Card: not null });

        IProcessingStatusProvider provider = Assert.Single(
            bot.Platform.Services.GetServices<IProcessingStatusProvider>(),
            static candidate => candidate.ModuleCode == ModuleCodes.Staffing);
        IReadOnlyList<ProcessingItem> items = await provider.TodayAsync(bot.Foreman.Id, today, bot.Foreman.Language);

        Assert.Equal(3, items.Count);
        Assert.All(items, item => Assert.Equal("report", item.SubjectType));
        Assert.All(items, item => Assert.Contains(item.State, ProcessingStates.All));
        Assert.Equal(ProcessingStates.Cancelled, items.Single(item => item.SubjectId == other.Id).State);
        Assert.Equal(ProcessingStates.Done, items.Single(item => item.SubjectId == first.Id).State);
        Assert.Contains(bot.Text("staffing.status.superseded"), items.Single(item => item.SubjectId == first.Id).Summary, StringComparison.Ordinal);

        // Only the current report of this person, inside the window, can still be taken back.
        Assert.Single(items, item => item.Actions is { Count: 1 });
    }
}
