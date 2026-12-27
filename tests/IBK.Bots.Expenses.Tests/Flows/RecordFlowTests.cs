using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Localization;
using IBK.Bots.Expenses.Application.Abstractions;
using IBK.Bots.Expenses.Infrastructure;
using IBK.Bots.Expenses.Infrastructure.Callbacks;
using IBK.Bots.Expenses.Infrastructure.Flows;
using IBK.Bots.Expenses.Infrastructure.Submissions;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Expenses.Tests.Flows;

/// <summary>
/// The record flow end to end (plan/13 §4, §7): a text handed in becomes an acknowledgement within the update, a job,
/// a card the person confirms with one tap — or a record written at once when the admin switched the card off and
/// nothing is doubtful — and "my records" with ↩️ afterwards. The model is canned; everything else is real.
/// </summary>
public sealed class RecordFlowTests
{
    /// <summary>plan/13 §7 (1), (2): two taps and a text, the acknowledgement at once, the card after the job, ✅ writes without a second call.</summary>
    [DatabaseFact]
    public async Task ATextBecomesACardAndACheckmarkWritesTheRecordsAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(ATextBecomesACardAndACheckmarkWritesTheRecordsAsync));
        bot.Model.Respond(ExpensesHarness.TwoItems);

        await bot.TextAsync("цемент 2 мішки 480, цвяхи 120");

        // The acknowledgement went out inside the update, the flow is back at the format step, one row and one job exist.
        Assert.Contains(bot.Messages, message => message.Contains(bot.Text("expenses.ack.text"), StringComparison.Ordinal));
        Assert.Contains(bot.Text("expenses.kind"), bot.Last, StringComparison.Ordinal);
        Submission submission = await bot.LastSubmissionAsync();
        Assert.Equal(("text", "received", "цемент 2 мішки 480, цвяхи 120", bot.Foreman.Id, bot.Site.Id), (submission.Kind, submission.Status, submission.RawText, submission.UserId, submission.ObjectId));
        Assert.NotNull(submission.CardMessageId);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM core.scheduled_jobs WHERE kind = 'expenses.process_submission'"));
        Assert.Equal(0, bot.Model.Calls);

        // The job: one call to the model, the card drawn over the acknowledgement.
        Assert.True(await bot.RunJobsAsync() >= 1, "no job ran");
        Assert.Equal(1, bot.Model.Calls);
        Assert.Contains("Message text: цемент 2 мішки 480, цвяхи 120", bot.Model.Requests.Single().Prompt, StringComparison.Ordinal);
        Assert.Contains(bot.Text("expenses.card.check"), bot.Last, StringComparison.Ordinal);
        Assert.Contains("Цемент М500 2 мішки", bot.Last, StringComparison.Ordinal);
        Assert.Contains(ExpenseCards.Money(60_000, "UAH", bot.Foreman.Language), bot.Last, StringComparison.Ordinal);
        Assert.Equal(
            [bot.Text("expenses.btn.write"), bot.Text("expenses.btn.fix"), bot.Text("expenses.btn.cancel")],
            bot.Inline.Select(static button => button.Caption));

        submission = (await bot.Submissions.FindAsync(submission.Id))!;
        Assert.Equal("needs_confirmation", submission.Status);
        Assert.NotNull(submission.AiRunId);
        Assert.Equal([48_000L, 12_000L], submission.Prepared!.Items.Select(static item => item.AmountKop));
        Assert.Empty(await bot.Records.OfSubmissionAsync(submission.Id));

        // ✅: the records, the submission closed, the index fed — and the model was not asked again.
        Assert.Equal(bot.Text("expenses.toast.written"), await bot.PressAsync("expenses.btn.write"));
        Assert.Equal(1, bot.Model.Calls);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM core.ai_runs"));

        IReadOnlyList<ExpenseRecord> records = await bot.Records.OfSubmissionAsync(submission.Id);
        Assert.Equal([("Цемент М500 2 мішки", 48_000L, "UAH"), ("Цвяхи", 12_000L, "UAH")], records.Select(static record => (record.Description, record.AmountKop, record.Currency)));
        Assert.All(records, record => Assert.Equal(("written", bot.Site.Id, bot.Foreman.Id, "text"), (record.Status, record.ObjectId, record.UserId, record.SourceKind)));
        Assert.Equal("written", (await bot.Submissions.FindAsync(submission.Id))!.Status);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM expenses.receipt_index"));
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM core.audit_log WHERE action = 'records.written'"));

        // The card says so and offers ↩️ for the window; the monitoring group heard "written" once.
        Assert.Contains(bot.Text("expenses.result.written"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("expenses.result.next", 60), bot.Last, StringComparison.Ordinal);
        Assert.Equal([bot.Text("expenses.btn.undo")], bot.Inline.Select(static button => button.Caption));
        Assert.Single(bot.Platform.Monitoring.Messages, message => message.Definition.Code == ExpensesEvents.Written);
    }

    /// <summary>plan/13 §7 (3): <c>confirm.expense_text</c> off and nothing doubtful — written straight from the job, and the message says the card was skipped.</summary>
    [DatabaseFact]
    public async Task WithConfirmationOffAConfidentTextIsWrittenAtOnceAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(WithConfirmationOffAConfidentTextIsWrittenAtOnceAsync));
        await bot.Platform.SettingsAdministration.SetGlobalAsync("confirm.expense_text", "false", actorUserId: null);
        await bot.ReloadAsync();
        bot.Model.Respond(ExpensesHarness.TwoItems);

        await bot.TextAsync("цемент 2 мішки 480, цвяхи 120");
        await bot.RunJobsAsync();

        Submission submission = await bot.LastSubmissionAsync();
        Assert.Equal("written", submission.Status);
        Assert.Equal(2, (await bot.Records.OfSubmissionAsync(submission.Id)).Count);
        Assert.DoesNotContain(bot.Messages, message => message.Contains(bot.Text("expenses.card.check"), StringComparison.Ordinal));
        Assert.Contains(bot.Text("expenses.result.written"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("confirm.skipped"), bot.Last, StringComparison.Ordinal);
        Assert.Equal([bot.Text("expenses.btn.undo")], bot.Inline.Select(static button => button.Caption));
    }

    /// <summary>plan/13 §4: a doubt — low confidence, a total that does not add up, a large amount — is a card whatever the policy says.</summary>
    [DatabaseFact]
    public async Task ADoubtfulResultIsACardEvenWhenConfirmationIsOffAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(ADoubtfulResultIsACardEvenWhenConfirmationIsOffAsync));
        await bot.Platform.SettingsAdministration.SetGlobalAsync("confirm.expense_text", "false", actorUserId: null);
        await bot.ReloadAsync();

        // Not sure enough: 0.7 is under auto_write_confidence 0.80 + confirmation_margin 0.05.
        bot.Model.Respond(ExpensesHarness.TwoItems.Replace("\"confidence\":0.95", "\"confidence\":0.7", StringComparison.Ordinal));
        await bot.TextAsync("цемент 2 мішки 480, цвяхи 120");
        await bot.RunJobsAsync();
        Submission unsure = await bot.LastSubmissionAsync();
        Assert.Equal("needs_confirmation", unsure.Status);
        Assert.Equal(["low_confidence"], unsure.Prepared!.Warnings);
        Assert.Contains(bot.Text("expenses.warn.low_confidence"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("expenses.card.check"), bot.Last, StringComparison.Ordinal);

        // The receipt says 3 505,50 but the items add up to 3 000: shown side by side, nothing written.
        bot.Model.Respond(ExpensesHarness.Receipt.Replace("\"price\":305.5", "\"price\":-1", StringComparison.Ordinal).Replace("\"price\":3200", "\"price\":3000", StringComparison.Ordinal));
        await bot.SendAsync(bot.Text("expenses.kind.text"));
        await bot.SendAsync("фарба 3000");
        await bot.RunJobsAsync();
        Submission mismatch = await bot.LastSubmissionAsync();
        Assert.NotEqual(unsure.Id, mismatch.Id);
        Assert.Equal("needs_confirmation", mismatch.Status);
        Assert.Contains("total_mismatch", mismatch.Prepared!.Warnings);
        Assert.Contains(bot.Text("expenses.warn.total_mismatch", ExpenseCards.Money(350_550, "UAH", bot.Foreman.Language), ExpenseCards.Money(300_000, "UAH", bot.Foreman.Language)), bot.Last, StringComparison.Ordinal);

        // A very large amount: over confirm_above_amount_kop (50 000 UAH by default).
        bot.Model.Respond("""{"items":[{"name":"Арматура","price":70000,"currency":"UAH"}],"vendor":null,"expense_date":null,"receipt_total":null,"confidence":0.99,"missing_fields":[],"clarification_message":null,"clarification_example":null}""");
        await bot.SendAsync(bot.Text("expenses.kind.text"));
        await bot.SendAsync("арматура 70000");
        await bot.RunJobsAsync();
        Submission large = await bot.LastSubmissionAsync();
        Assert.Equal(["large_amount"], large.Prepared!.Warnings);
        Assert.Contains(bot.Text("expenses.warn.large_amount"), bot.Last, StringComparison.Ordinal);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM expenses.records"));
    }

    /// <summary>❌ on the card: the submission is closed, nothing written, the card says so.</summary>
    [DatabaseFact]
    public async Task ACrossOnTheCardCancelsWithoutWritingAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(ACrossOnTheCardCancelsWithoutWritingAsync));
        bot.Model.Respond(ExpensesHarness.TwoItems);
        await bot.TextAsync("цемент 2 мішки 480, цвяхи 120");
        await bot.RunJobsAsync();

        Assert.Equal(bot.Text("expenses.toast.cancelled"), await bot.PressAsync("expenses.btn.cancel"));

        Submission submission = await bot.LastSubmissionAsync();
        Assert.Equal("cancelled", submission.Status);
        Assert.NotNull(submission.FinishedAt);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM expenses.records"));
        Assert.Contains(bot.Text("expenses.result.cancelled"), bot.Last, StringComparison.Ordinal);
        Assert.Empty(bot.Inline);

        // A second ✅ on the stale card is "already handled", not a record.
        Assert.Equal(bot.Text("callback.expired"), await bot.TapAsync(ExpensesCallbacks.Write(submission.Id)));
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM expenses.records"));
    }

    /// <summary>SECURITY §3, part 24: another person's press on the card is a toast for them and a line for the monitoring group.</summary>
    [DatabaseFact]
    public async Task AnotherPersonsPressOnTheCardIsRefusedAndReportedAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(AnotherPersonsPressOnTheCardIsRefusedAndReportedAsync));
        bot.Model.Respond(ExpensesHarness.TwoItems);
        await bot.TextAsync("цемент 2 мішки 480, цвяхи 120");
        await bot.RunJobsAsync();
        Submission submission = await bot.LastSubmissionAsync();

        Assert.Equal(bot.Text("callback.expired"), await bot.TapAsAsync(ExpensesCallbacks.Write(submission.Id), ExpensesHarness.OtherAccount));
        Assert.Equal(bot.Text("callback.expired"), await bot.TapAsAsync(ExpensesCallbacks.Name(submission.Id, 0), ExpensesHarness.OtherAccount));

        Assert.Equal("needs_confirmation", (await bot.Submissions.FindAsync(submission.Id))!.Status);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM expenses.records"));
        Assert.Equal(2, bot.Platform.Monitoring.Messages.Count(message => message.Definition.Code == CoreEvents.CallbackRefused));
        Assert.Empty(bot.MessagesTo(ExpensesHarness.OtherAccount));
        Assert.Null(await bot.Platform.Drafts.FindAsync(ExpensesHarness.Bot, bot.Platform.Bots.Require(ExpensesHarness.Bot), ExpensesHarness.OtherAccount, CancellationToken.None));
    }

    /// <summary>SECURITY §4: <c>flood.pending_heavy_per_user</c> (3) submissions in flight, and the next one waits.</summary>
    [DatabaseFact]
    public async Task TooManyPendingSubmissionsAreHeldBackAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(TooManyPendingSubmissionsAreHeldBackAsync));

        await bot.TextAsync("цемент 480");
        for (int index = 0; index < 3; index++)
        {
            await bot.SendAsync(bot.Text("expenses.kind.text"));
            await bot.SendAsync($"цвяхи {index}");
        }

        // Three rows, three jobs; the fourth text was answered with the hint and made nothing.
        Assert.Equal(3, await bot.CountAsync("SELECT count(*) FROM expenses.submissions"));
        Assert.Equal(3, await bot.CountAsync("SELECT count(*) FROM core.scheduled_jobs WHERE kind = 'expenses.process_submission'"));
        Assert.Contains(bot.Text("expenses.hint.too_many_pending"), bot.Last, StringComparison.Ordinal);

        // Once the jobs are done the person may hand in again.
        for (int index = 0; index < 3; index++)
        {
            bot.Model.Respond(ExpensesHarness.TwoItems);
        }

        await bot.RunJobsAsync();
        await bot.SendAsync("цвяхи 3");
        Assert.Equal(4, await bot.CountAsync("SELECT count(*) FROM expenses.submissions"));
    }

    /// <summary>plan/13 §7 (7): the process dies with a submission in the queue; after the restart the job runs and the card arrives.</summary>
    [DatabaseFact]
    public async Task TheCardArrivesAfterARestartAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(TheCardArrivesAfterARestartAsync));
        await bot.TextAsync("цемент 2 мішки 480, цвяхи 120");
        Submission submission = await bot.LastSubmissionAsync();

        await bot.RestartAsync();
        bot.Model.Respond(ExpensesHarness.TwoItems);
        Assert.True(await bot.RunJobsAsync() >= 1, "no job ran");

        Assert.Equal("needs_confirmation", (await bot.Submissions.FindAsync(submission.Id))!.Status);
        Assert.Contains(bot.Text("expenses.card.check"), bot.Last, StringComparison.Ordinal);
        Assert.Equal(bot.Text("expenses.toast.written"), await bot.PressAsync("expenses.btn.write"));
        Assert.Equal(2, await bot.CountAsync("SELECT count(*) FROM expenses.records WHERE status = 'written'"));
    }

    /// <summary>NOTIFICATIONS §5: a model outage is the scheduler's retry; the person hears only when the attempts are spent, the group once.</summary>
    [DatabaseFact]
    public async Task AnUnavailableModelIsRetriedAndThePersonHearsOnlyTheLastTimeAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(AnUnavailableModelIsRetriedAndThePersonHearsOnlyTheLastTimeAsync));
        for (int index = 0; index < JobRetries.MaximumAttempts; index++)
        {
            bot.Model.Fail(AiErrors.Unavailable, "claude: command not found");
        }

        await bot.TextAsync("цемент 2 мішки 480, цвяхи 120");
        Submission submission = await bot.LastSubmissionAsync();

        for (int attempt = 1; attempt < JobRetries.MaximumAttempts; attempt++)
        {
            await bot.RunJobsAsync();
            Assert.Equal("processing", (await bot.Submissions.FindAsync(submission.Id))!.Status);
            Assert.DoesNotContain(bot.Messages, message => message.Contains(bot.Text("expenses.result.failed"), StringComparison.Ordinal));
            bot.Clock.Advance(JobRetries.Backoff(attempt) + TimeSpan.FromMinutes(1));
        }

        await bot.RunJobsAsync();

        submission = (await bot.Submissions.FindAsync(submission.Id))!;
        Assert.Equal("failed", submission.Status);
        Assert.Equal(AiErrors.Unavailable, submission.FailureCode);
        Assert.Contains(bot.Text("expenses.result.failed"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("expenses.event.failed.next"), bot.Last, StringComparison.Ordinal);
        Assert.Contains("EX-", bot.Last, StringComparison.Ordinal);
        Assert.Single(bot.Platform.Monitoring.Messages, message => message.Definition.Code == ExpensesEvents.Failed);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM expenses.records"));
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM core.scheduled_jobs WHERE kind = 'expenses.process_submission' AND status = 'scheduled'"));
    }

    /// <summary>
    /// A model that is switched off, or a budget that is spent, is not an outage that a retry cures: the person hears
    /// at once, and no job waits an hour to ask the same question again (NOTIFICATIONS §3.7). Until 2026-10-02 both
    /// were retried like a crash, and the «розпізнаю» acknowledgement stood for hours.
    /// </summary>
    [DatabaseFact]
    public async Task ASwitchedOffModelIsNotRetriedAndThePersonHearsAtOnceAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(ASwitchedOffModelIsNotRetriedAndThePersonHearsAtOnceAsync));
        bot.Model.Enabled = false;

        await bot.TextAsync("цемент 2 мішки 480, цвяхи 120");
        Submission submission = await bot.LastSubmissionAsync();
        await bot.RunJobsAsync();

        submission = (await bot.Submissions.FindAsync(submission.Id))!;
        Assert.Equal("failed", submission.Status);
        Assert.Equal(AiErrors.Disabled, submission.FailureCode);
        Assert.Contains(bot.Text("expenses.result.failed"), bot.Last, StringComparison.Ordinal);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM core.scheduled_jobs WHERE kind = 'expenses.process_submission' AND status = 'scheduled'"));
    }

    /// <summary>
    /// ❌ while the model is still reading: the answer that arrives afterwards changes nothing — no card, no record,
    /// and the row stays cancelled. Until 2026-10-02 the job's write did not look at the status, so the cancelled
    /// submission came back as a card to confirm, and with the card switched off was written outright.
    /// </summary>
    [DatabaseFact]
    public async Task ACancellationDuringTheReadingWinsOverTheAnswerAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(ACancellationDuringTheReadingWinsOverTheAnswerAsync));
        await bot.Platform.SettingsAdministration.SetGlobalAsync("confirm.expense_text", "false", actorUserId: null);
        await bot.ReloadAsync();
        bot.Model.Respond(ExpensesHarness.TwoItems);
        await bot.TextAsync("цемент 2 мішки 480, цвяхи 120");
        Submission submission = await bot.LastSubmissionAsync();
        Assert.Equal("received", submission.Status);

        Assert.Equal(bot.Text("expenses.toast.cancelled"), await bot.Service.CancelAsync(submission.Id, bot.Foreman, null, CancellationToken.None));
        int before = bot.Messages.Count;
        await bot.RunJobsAsync();

        Assert.Equal("cancelled", (await bot.Submissions.FindAsync(submission.Id))!.Status);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM expenses.records"));
        Assert.DoesNotContain(bot.Messages.Skip(before), message => message.Contains(bot.Text("expenses.card.check"), StringComparison.Ordinal)
            || message.Contains(bot.Text("expenses.result.written"), StringComparison.Ordinal));
    }

    /// <summary>
    /// A technical failure is explained in the person's own language, not in the platform's default: an English
    /// foreman reads the English «what happened / what now» (until 2026-10-02 the incident's context carried no
    /// language, so the card's explanation was Ukrainian whatever the person spoke).
    /// </summary>
    [DatabaseFact]
    public async Task TheFailureCardSpeaksThePersonsLanguageAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(TheFailureCardSpeaksThePersonsLanguageAsync));
        await bot.Platform.Users.UpdateAsync(bot.Foreman.Id, new UserEdit(Language: "en"), actorUserId: null);
        await bot.ReloadAsync();
        Assert.Equal("en", bot.Foreman.Language);
        bot.Model.Enabled = false;

        await bot.TextAsync("cement 2 bags 480");
        await bot.RunJobsAsync();

        Assert.Contains(bot.Platform.Texts.Resolve("expenses.event.failed.next", "en"), bot.Last, StringComparison.Ordinal);
        Assert.DoesNotContain(bot.Platform.Texts.Resolve("expenses.event.failed.next", "uk"), bot.Last, StringComparison.Ordinal);
    }

    /// <summary>plan/00 §5.1: "my records" lists the day with the platform's icons; ↩️ inside the window cancels the whole submission, outside it refuses.</summary>
    [DatabaseFact]
    public async Task MyRecordsListsTodayAndUndoWorksOnlyInsideTheWindowAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(MyRecordsListsTodayAndUndoWorksOnlyInsideTheWindowAsync));
        bot.Model.Respond(ExpensesHarness.TwoItems);
        await bot.TextAsync("цемент 2 мішки 480, цвяхи 120");
        await bot.RunJobsAsync();
        await bot.PressAsync("expenses.btn.write");
        Submission first = await bot.LastSubmissionAsync();

        // Ten minutes later: the list shows ✅ with the total and offers ↩️ for it.
        bot.Clock.Advance(TimeSpan.FromMinutes(10));
        await bot.SendAsync(bot.Text("expenses.kind.records"));
        Assert.Contains(bot.Text("expenses.records.what"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(ProcessingStates.Icon(ProcessingStates.Done) + " ", bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("expenses.records.total", Formats.Money(60_000, bot.Foreman.Language)), bot.Last, StringComparison.Ordinal);
        string undo = bot.Text("expenses.records.undo", ExpenseCards.Reference(first, bot.Platform.Texts, bot.Foreman.Language));
        Assert.Contains(undo, bot.Buttons);

        await bot.SendAsync(undo);
        Assert.Contains(bot.Text("expenses.toast.cancelled"), bot.Last, StringComparison.Ordinal);
        Assert.All(await bot.Records.OfSubmissionAsync(first.Id), record => Assert.Equal(("cancelled", bot.Foreman.Id), (record.Status, record.CancelledBy)));

        // The list under the toast is the list after the undo: ↩️ in place of ✅, the day's total without it, and no
        // button for what is already cancelled (until 2026-10-02 the screen from before the press was shown again).
        Assert.Contains(ProcessingStates.Icon(ProcessingStates.Cancelled) + " ", bot.Last, StringComparison.Ordinal);
        Assert.DoesNotContain(ProcessingStates.Icon(ProcessingStates.Done) + " ", bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("expenses.records.total", Formats.Money(0, bot.Foreman.Language)), bot.Last, StringComparison.Ordinal);
        Assert.DoesNotContain(undo, bot.Buttons);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM core.audit_log WHERE action = 'records.cancelled'"));

        // The card of the cancelled records has no message to edit from here, so it goes through the outbox.
        await bot.Platform.Worker.RunPassAsync(CancellationToken.None);
        Assert.Contains(bot.Messages, message => message.Contains(bot.Text("expenses.result.record_cancelled"), StringComparison.Ordinal));

        // A second one, written and then aged past expenses.cancel_window_minutes: no ↩️ in the list, and the card's button refuses.
        bot.Model.Respond(ExpensesHarness.TwoItems);
        await bot.OpenAsync();
        await bot.SendAsync(bot.Text("expenses.kind.text"));
        await bot.SendAsync("цемент 2 мішки 480, цвяхи 120");
        await bot.RunJobsAsync();
        await bot.PressAsync("expenses.btn.write");
        Submission second = await bot.LastSubmissionAsync();
        bot.Clock.Advance(TimeSpan.FromMinutes(61));

        await bot.SendAsync(bot.Text("expenses.kind.records"));
        Assert.DoesNotContain(bot.Text("expenses.records.undo", ExpenseCards.Reference(second, bot.Platform.Texts, bot.Foreman.Language)), bot.Buttons);
        Assert.Equal(bot.Text("expenses.toast.window", 60), await bot.TapAsync(ExpensesCallbacks.Undo(second.Id)));
        Assert.All(await bot.Records.OfSubmissionAsync(second.Id), record => Assert.Equal("written", record.Status));
    }

    /// <summary>NOTIFICATIONS §2: the status provider speaks the nine states and offers ↩️ only where it applies.</summary>
    [DatabaseFact]
    public async Task TheStatusProviderSpeaksThePlatformsStatesAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(TheStatusProviderSpeaksThePlatformsStatesAsync));
        bot.Model.Respond(ExpensesHarness.TwoItems).Respond(ExpensesHarness.TwoItems);

        await bot.TextAsync("цемент 480");
        await bot.RunJobsAsync();
        await bot.PressAsync("expenses.btn.write");
        Submission written = await bot.LastSubmissionAsync();

        await bot.SendAsync(bot.Text("expenses.kind.text"));
        await bot.SendAsync("цвяхи 120");
        await bot.RunJobsAsync();
        Submission waiting = await bot.LastSubmissionAsync();

        await bot.SendAsync(bot.Text("expenses.kind.text"));
        await bot.SendAsync("фарба 4500");
        Submission queued = await bot.LastSubmissionAsync();

        IProcessingStatusProvider provider = Assert.Single(bot.Platform.Services.GetServices<IProcessingStatusProvider>(), static candidate => candidate.ModuleCode == ModuleCodes.Expenses);
        IReadOnlyList<ProcessingItem> today = await provider.TodayAsync(bot.Foreman.Id, Formats.Today(bot.Clock), bot.Foreman.Language);

        Assert.Equal([queued.Id, waiting.Id, written.Id], today.Select(static item => item.SubjectId));
        Assert.Equal([ProcessingStates.Received, ProcessingStates.NeedsYou, ProcessingStates.Done], today.Select(static item => item.State));
        Assert.All(today, item => Assert.Equal("submission", item.SubjectType));
        Assert.Contains(bot.Site.Name, today[2].Summary, StringComparison.Ordinal);
        Assert.Contains("2 " + bot.Text("expenses.items.few"), today[2].Summary, StringComparison.Ordinal);
        Assert.Equal([ExpensesCallbacks.Undo(written.Id)], today[2].Actions!.Select(static action => action.Data));
        Assert.Null(today[0].Actions);
        Assert.Null(today[1].Actions);
    }

    /// <summary>The same Telegram message twice — a retried update — is one row and one job (DB_SCHEMA §2 unique index).</summary>
    [DatabaseFact]
    public async Task TheSameTelegramMessageTwiceIsOneSubmissionAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(TheSameTelegramMessageTwiceIsOneSubmissionAsync));
        long botId = bot.Platform.Bots.Require(ExpensesHarness.Bot);
        NewSubmission message = new(botId, ExpensesHarness.Account, 4242, bot.Foreman.Id, bot.Site.Id, "text", "цемент 480", null, null, Guid.CreateVersion7());

        (Submission first, bool isNew) = await bot.Submissions.CreateAsync(message, bot.Clock.UtcNow);
        (Submission again, bool isNewAgain) = await bot.Submissions.CreateAsync(message with { RawText = "changed on the retry" }, bot.Clock.UtcNow);

        Assert.True(isNew);
        Assert.False(isNewAgain);
        Assert.Equal(first.Id, again.Id);
        Assert.Equal("цемент 480", again.RawText);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM expenses.submissions"));
    }

    /// <summary>The engine additions of part 13: a step result that restarts the flow from a step, and a flow's draft as the module left it.</summary>
    [DatabaseFact]
    public async Task HandingInLeavesThePersonOnTheFormatStepWithTheObjectKeptAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(HandingInLeavesThePersonOnTheFormatStepWithTheObjectKeptAsync), sites: 2);

        await bot.OpenAsync();
        Assert.Contains(bot.Text("object.what"), bot.Last, StringComparison.Ordinal);
        await bot.SendAsync(bot.Buttons.First(caption => caption.Contains("Волошка", StringComparison.Ordinal)));
        await bot.SendAsync(bot.Text("expenses.kind.text"));
        await bot.SendAsync("цемент 480");

        // Restart(object): the flow is at its first step again, the stack empty. With two objects the picker is shown
        // once more, the last object first (plan/13 §4 — the next receipt may be for the other site); with one it
        // would skip itself and land on the format step, as every other test here shows.
        DraftState draft = (await bot.Platform.Drafts.FindAsync(ExpensesHarness.Bot, bot.Platform.Bots.Require(ExpensesHarness.Bot), ExpensesHarness.Account, CancellationToken.None))!;
        Assert.Equal((RecordFlow.FlowCode, RecordFlow.ObjectStepCode), (draft.FlowCode, draft.StepCode));
        Assert.Empty(draft.Stack);
        Assert.Equal("Волошка", bot.Platform.ObjectDirectory.FindById((await bot.LastSubmissionAsync()).ObjectId)!.Name);
        Assert.Contains(bot.Text("object.what"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("object.last", "Волошка"), bot.Buttons);

        // Handing in a second one for the same object is two taps and a text, as before.
        await bot.SendAsync(bot.Text("object.last", "Волошка"));
        await bot.SendAsync(bot.Text("expenses.kind.text"));
        await bot.SendAsync("цвяхи 120");
        Assert.Equal(2, await bot.CountAsync("SELECT count(*) FROM expenses.submissions WHERE object_id = " + bot.Platform.ObjectDirectory.FindByName("Волошка")!.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }
}
