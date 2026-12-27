using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Localization;
using IBK.Bots.Expenses.Application.Abstractions;
using IBK.Bots.Expenses.Infrastructure.Callbacks;
using IBK.Bots.Expenses.Infrastructure.Flows;
using IBK.Bots.Expenses.Infrastructure.Submissions;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Expenses.Tests.Flows;

/// <summary>
/// ✏️ Виправити on the card (plan/13 §4, UI_KIT §4): the amount on a keypad drawn in the card, the name retyped in a
/// flow that suspends whatever the person was doing and returns them there, the date on the platform's date step, the
/// currency as a choice, the model's question answered in a flow — every one of them redraws the card, none of them
/// asks the model again except the answer, which is what an answer is for.
/// </summary>
public sealed class CorrectionTests
{
    /// <summary>plan/13 §7 (4): the keypad. Its state is the payload of each button, so nothing is stored until ✅ Готово.</summary>
    [DatabaseFact]
    public async Task TheKeypadReplacesAnAmountWithoutAskingTheModelAgainAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(TheKeypadReplacesAnAmountWithoutAskingTheModelAgainAsync));
        Submission submission = await CardAsync(bot);

        // ✏️ → the menu; 💰 → which item; the first → the keypad.
        Assert.Null(await bot.PressAsync("expenses.btn.fix"));
        Assert.Equal(
            [bot.Text("expenses.btn.amount"), bot.Text("expenses.btn.name"), bot.Text("expenses.btn.date"), bot.Text("expenses.btn.currency"), bot.Text("expenses.btn.back")],
            bot.Inline.Select(static button => button.Caption));
        Assert.Null(await bot.PressAsync("expenses.btn.amount"));
        Assert.Equal(["1) Цемент М500 2 мішки", "2) Цвяхи", bot.Text("expenses.btn.back")], bot.Inline.Select(static button => button.Caption));
        Assert.Null(await bot.TapAsync(bot.Inline[0].CallbackData));

        // 5, 0, 0, ",", 5 — the card's text shows what was typed so far; nothing was written to the row.
        foreach (string key in new[] { "5", "0", "0", ",", "5" })
        {
            Assert.Null(await bot.TapAsync(bot.Inline.Single(button => button.Caption == key).CallbackData));
        }

        Assert.Contains(bot.Text("expenses.keypad.what", "Цемент М500 2 мішки", "500,5"), bot.Last, StringComparison.Ordinal);
        Assert.Equal(48_000, (await bot.Submissions.FindAsync(submission.Id))!.Prepared!.Items[0].AmountKop);

        // ⌫ takes the last digit back; "," a second time does nothing; ✅ Готово applies.
        Assert.Null(await bot.TapAsync(bot.Inline.Single(static button => button.Caption == "⌫").CallbackData));
        Assert.Null(await bot.TapAsync(bot.Inline.Single(static button => button.Caption == ",").CallbackData));
        Assert.Contains(bot.Text("expenses.keypad.what", "Цемент М500 2 мішки", "500,"), bot.Last, StringComparison.Ordinal);
        Assert.Null(await bot.TapAsync(bot.Inline.Single(static button => button.Caption == "5").CallbackData));
        Assert.Null(await bot.PressAsync("expenses.btn.ok"));

        Submission corrected = (await bot.Submissions.FindAsync(submission.Id))!;
        Assert.Equal([50_050L, 12_000L], corrected.Prepared!.Items.Select(static item => item.AmountKop));
        Assert.Equal("needs_confirmation", corrected.Status);
        Assert.Contains(ExpenseCards.Money(50_050, "UAH", bot.Foreman.Language), bot.Last, StringComparison.Ordinal);
        Assert.Contains(ExpenseCards.Money(62_050, "UAH", bot.Foreman.Language), bot.Last, StringComparison.Ordinal);
        Assert.Equal([bot.Text("expenses.btn.write"), bot.Text("expenses.btn.fix"), bot.Text("expenses.btn.cancel")], bot.Inline.Select(static button => button.Caption));
        Assert.Equal(1, bot.Model.Calls);

        // ✅ writes what the person corrected.
        await bot.PressAsync("expenses.btn.write");
        Assert.Equal([50_050L, 12_000L], (await bot.Records.OfSubmissionAsync(submission.Id)).Select(static record => record.AmountKop));
        Assert.Equal(1, bot.Model.Calls);
    }

    /// <summary>
    /// A forged keypad payload with more digits than a sum can have is refused as expired, not parsed: until
    /// 2026-10-02 twenty digits reached <c>long.Parse</c> on the way to drawing the card and threw on the person's own
    /// card. A keypad at its twelve characters simply takes no more.
    /// </summary>
    [DatabaseFact]
    public async Task TheKeypadTakesTwelveCharactersAndAForgedLongerPayloadIsRefusedAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(TheKeypadTakesTwelveCharactersAndAForgedLongerPayloadIsRefusedAsync));
        Submission submission = await CardAsync(bot);

        // The keypad payload is not parsed; the card is simply drawn again. The ✅ payload is refused.
        Assert.Null(await bot.TapAsync(ExpensesCallbacks.Key(submission.Id, 0, "99999999999999999999")));
        Assert.Contains(bot.Text("expenses.card.check"), bot.Last, StringComparison.Ordinal);
        Assert.Equal(bot.Text("callback.expired"), await bot.TapAsync(ExpensesCallbacks.SetAmount(submission.Id, 0, "99999999999999999999")));
        Assert.Equal(48_000, (await bot.Submissions.FindAsync(submission.Id))!.Prepared!.Items[0].AmountKop);

        // Twelve characters typed: the thirteenth key changes nothing and the card still stands.
        Assert.Null(await bot.TapAsync(ExpensesCallbacks.Key(submission.Id, 0, new string('9', ExpensesCallbacks.MaximumKeypadLength))));
        Assert.Contains(bot.Text("expenses.keypad.what", "Цемент М500 2 мішки", ExpensesCallbacks.Display(new string('9', ExpensesCallbacks.MaximumKeypadLength))), bot.Last, StringComparison.Ordinal);
        Assert.DoesNotContain(bot.Inline, button => button.CallbackData.Contains("_" + new string('9', ExpensesCallbacks.MaximumKeypadLength + 1), StringComparison.Ordinal));
    }

    /// <summary>An empty keypad's ✅ is a toast, not a change; ◀️ on the menu brings the three buttons back.</summary>
    [DatabaseFact]
    public async Task AnEmptyAmountIsRefusedAndBackRestoresTheCardAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(AnEmptyAmountIsRefusedAndBackRestoresTheCardAsync));
        Submission submission = await CardAsync(bot);

        await bot.PressAsync("expenses.btn.fix");
        await bot.PressAsync("expenses.btn.amount");
        await bot.TapAsync(bot.Inline[1].CallbackData);
        Assert.Equal(bot.Text("expenses.toast.amount_empty"), await bot.PressAsync("expenses.btn.ok"));
        Assert.Equal(12_000, (await bot.Submissions.FindAsync(submission.Id))!.Prepared!.Items[1].AmountKop);

        Assert.Null(await bot.PressAsync("expenses.btn.back"));
        Assert.Null(await bot.PressAsync("expenses.btn.back"));
        Assert.Equal([bot.Text("expenses.btn.write"), bot.Text("expenses.btn.fix"), bot.Text("expenses.btn.cancel")], bot.Inline.Select(static button => button.Caption));
    }

    /// <summary>plan/13 §7 (4): the name, typed in a one-step flow started over the person's open conversation — and the conversation given back afterwards.</summary>
    [DatabaseFact]
    public async Task RetypingANameSuspendsTheConversationAndReturnsToItAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(RetypingANameSuspendsTheConversationAndReturnsToItAsync));
        Submission submission = await CardAsync(bot);
        long botId = bot.Platform.Bots.Require(ExpensesHarness.Bot);

        // The person was on the format step of the record flow; ✏️ Назва → 2) → the name flow takes over.
        await bot.PressAsync("expenses.btn.fix");
        Assert.Null(await bot.PressAsync("expenses.btn.name"));
        Assert.Null(await bot.TapAsync(bot.Inline.Single(static button => button.Caption == "2) Цвяхи").CallbackData));

        DraftState draft = (await bot.Platform.Drafts.FindAsync(ExpensesHarness.Bot, botId, ExpensesHarness.Account, CancellationToken.None))!;
        Assert.Equal(FixNameFlow.FlowCode, draft.FlowCode);
        Assert.Contains(bot.Text("expenses.fix_name.what"), bot.Last, StringComparison.Ordinal);
        Assert.Contains("Цвяхи", bot.Last, StringComparison.Ordinal);

        // One character is refused, a name is applied: the card is redrawn, the flow finishes without a screen of its own,
        // and the record flow is back where it was, with a word that says so.
        await bot.SendAsync("Ц");
        Assert.Contains(bot.Text("expenses.fix_name.hint"), bot.Last, StringComparison.Ordinal);
        await bot.SendAsync("Цвяхи 100 мм 5 кг");

        Submission corrected = (await bot.Submissions.FindAsync(submission.Id))!;
        Assert.Equal(["Цемент М500 2 мішки", "Цвяхи 100 мм 5 кг"], corrected.Prepared!.Items.Select(static item => item.Name));
        Assert.Contains(bot.Messages, message => message.Contains("Цвяхи 100 мм 5 кг", StringComparison.Ordinal) && message.Contains(bot.Text("expenses.card.check"), StringComparison.Ordinal));
        Assert.Contains(bot.Text("draft.resumed"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("expenses.kind"), bot.Last, StringComparison.Ordinal);
        draft = (await bot.Platform.Drafts.FindAsync(ExpensesHarness.Bot, botId, ExpensesHarness.Account, CancellationToken.None))!;
        Assert.Equal((RecordFlow.FlowCode, RecordFlow.KindStepCode), (draft.FlowCode, draft.StepCode));
        Assert.Equal(1, bot.Model.Calls);
    }

    /// <summary>📅 Дата: the platform's date step, then the card with the new day.</summary>
    [DatabaseFact]
    public async Task TheDateStepChangesTheDayAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(TheDateStepChangesTheDayAsync));
        Submission submission = await CardAsync(bot);
        Assert.Equal(Formats.Today(bot.Clock), submission.Prepared!.ExpenseDate);

        await bot.PressAsync("expenses.btn.fix");
        Assert.Null(await bot.PressAsync("expenses.btn.date"));
        Assert.Contains(bot.Text("date.what"), bot.Last, StringComparison.Ordinal);

        await bot.SendAsync("31.12.2099");
        Assert.Contains(bot.Text("date.future"), bot.Last, StringComparison.Ordinal);
        await bot.SendAsync("15.09.2026");

        Submission corrected = (await bot.Submissions.FindAsync(submission.Id))!;
        Assert.Equal(new DateOnly(2026, 9, 15), corrected.Prepared!.ExpenseDate);
        Assert.Contains(bot.Messages, message => message.Contains(Formats.Day(new DateOnly(2026, 9, 15)), StringComparison.Ordinal) && message.Contains(bot.Text("expenses.card.check"), StringComparison.Ordinal));
        Assert.Contains(bot.Text("draft.resumed"), bot.Last, StringComparison.Ordinal);
    }

    /// <summary>🏷 Валюта: a choice on the card; every item takes it, the amounts are shown in it.</summary>
    [DatabaseFact]
    public async Task TheCurrencyChoiceChangesEveryItemAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(TheCurrencyChoiceChangesEveryItemAsync));
        Submission submission = await CardAsync(bot);

        await bot.PressAsync("expenses.btn.fix");
        Assert.Null(await bot.PressAsync("expenses.btn.currency"));
        Assert.Equal(["UAH", "EUR", "USD", "PLN", bot.Text("expenses.btn.back")], bot.Inline.Select(static button => button.Caption));
        Assert.Null(await bot.TapAsync(bot.Inline.Single(static button => button.Caption == "EUR").CallbackData));

        Submission corrected = (await bot.Submissions.FindAsync(submission.Id))!;
        Assert.Equal("EUR", corrected.Prepared!.Currency);
        Assert.All(corrected.Prepared.Items, static item => Assert.Equal("EUR", item.Currency));
        Assert.Contains(ExpenseCards.Money(60_000, "EUR", bot.Foreman.Language), bot.Last, StringComparison.Ordinal);

        await bot.PressAsync("expenses.btn.write");
        Assert.All(await bot.Records.OfSubmissionAsync(submission.Id), static record => Assert.Equal("EUR", record.Currency));
    }

    /// <summary>plan/13 §7 (5): the model asks, the person answers in a flow, the submission is read again with the answer.</summary>
    [DatabaseFact]
    public async Task AQuestionCardTakesAnAnswerAndReadsAgainAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(AQuestionCardTakesAnAnswerAndReadsAgainAsync));
        bot.Model.Respond(ExpensesHarness.Question);
        await bot.TextAsync("цемент 2 мішки");
        await bot.RunJobsAsync();
        Submission submission = await bot.LastSubmissionAsync();

        // ❓ with the model's question and its example; ✍️ Відповісти and ❌.
        Assert.Equal("needs_confirmation", submission.Status);
        Assert.True(submission.Prepared!.IsQuestion);
        Assert.Contains(bot.Text("expenses.card.question"), bot.Last, StringComparison.Ordinal);
        Assert.Contains("Скільки коштував цемент?", bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("expenses.card.question.example", "цемент 2 мішки 480"), bot.Last, StringComparison.Ordinal);
        Assert.Equal([bot.Text("expenses.btn.answer"), bot.Text("expenses.btn.cancel")], bot.Inline.Select(static button => button.Caption));

        // ✅ on a question is nothing to write.
        Assert.Equal(bot.Text("callback.expired"), await bot.TapAsync(ExpensesCallbacks.Write(submission.Id)));

        Assert.Null(await bot.PressAsync("expenses.btn.answer"));
        Assert.Contains("Скільки коштував цемент?", bot.Last, StringComparison.Ordinal);
        bot.Model.Respond(ExpensesHarness.TwoItems);
        await bot.SendAsync("480 за два мішки, і ще цвяхи 120");
        Assert.Contains(bot.Messages, message => message.Contains(bot.Text("expenses.answer.accepted"), StringComparison.Ordinal));

        // The second read carries the first result, the question and the answer; then the ordinary card.
        Submission answered = (await bot.Submissions.FindAsync(submission.Id))!;
        Assert.Equal("received", answered.Status);
        Assert.Equal(["480 за два мішки, і ще цвяхи 120"], answered.Prepared!.Answers);
        Assert.True(await bot.RunJobsAsync() >= 1, "no job ran");
        Assert.Equal(2, bot.Model.Calls);
        string prompt = bot.Model.Requests.Last().Prompt;
        Assert.Contains("The bot asked: Скільки коштував цемент?", prompt, StringComparison.Ordinal);
        Assert.Contains("The user answered or corrected: 480 за два мішки, і ще цвяхи 120", prompt, StringComparison.Ordinal);
        Assert.Contains("Previously recognised data (JSON)", prompt, StringComparison.Ordinal);

        Submission read = (await bot.Submissions.FindAsync(submission.Id))!;
        Assert.Equal("needs_confirmation", read.Status);
        Assert.False(read.Prepared!.IsQuestion);
        Assert.Equal(2, read.Prepared.Items.Count);
        Assert.Contains(bot.Text("expenses.card.check"), bot.Last, StringComparison.Ordinal);
    }

    /// <summary>A card with two items, the person back on the format step — where every correction starts.</summary>
    private static async Task<Submission> CardAsync(ExpensesHarness bot)
    {
        bot.Model.Respond(ExpensesHarness.TwoItems);
        await bot.TextAsync("цемент 2 мішки 480, цвяхи 120");
        await bot.RunJobsAsync();
        Submission submission = await bot.LastSubmissionAsync();
        Assert.Equal("needs_confirmation", submission.Status);
        return submission;
    }
}
