using IBK.Bots.Core.Abstractions;
using IBK.Bots.Expenses.Application.Prepared;
using IBK.Bots.Expenses.Application.Recognition;

namespace IBK.Bots.Expenses.Tests.Application;

/// <summary>
/// The model's answer as the module reads it (plan/13 §4, MTB TASK-009): the JSON contract without a spreadsheet,
/// tolerant of fences and strings where numbers should be, strict about what an item is — a name and a positive price.
/// </summary>
public sealed class RecognitionContractTests
{
    [Fact]
    public void AWellFormedAnswerBecomesItemsVendorDateTotalAndConfidence()
    {
        Result<RecognizedExpense> parsed = RecognitionContract.Parse(ExpensesHarness.Receipt);

        Assert.True(parsed.IsSuccess, parsed.Error?.ToString());
        RecognizedExpense expense = parsed.Value;
        Assert.Equal([("Фарба біла 10 л", 3200m, "UAH"), ("Валик", 305.5m, "UAH")], expense.Items.Select(static item => (item.Name, item.Price, item.Currency)));
        Assert.Equal(("Епіцентр", new DateOnly(2026, 9, 17), 3505.5m, 0.92), (expense.Vendor, expense.ExpenseDate, expense.ReceiptTotal, expense.Confidence));
        Assert.Empty(expense.MissingFields);
        Assert.False(expense.NeedsClarification);
    }

    [Fact]
    public void FencesStringsAndAliasesAreReadTheWayAModelWritesThem()
    {
        const string fenced = """
            ```json
            {"items":[{"name":"  Цемент М500 ","price":"1850.004","currency":"грн"},{"name":"Доставка","price":"300","currency":"$"}],
             "vendor":" Будмакс ","expense_date":"17.09.2026","receipt_total":"2150.00","confidence":"1.4","missing_fields":[],
             "clarification_message":"","clarification_example":null}
            ```
            """;

        RecognizedExpense expense = RecognitionContract.Parse(fenced).Value;

        Assert.Equal([("Цемент М500", 1850m, "UAH"), ("Доставка", 300m, "USD")], expense.Items.Select(static item => (item.Name, item.Price, item.Currency)));
        Assert.Equal("Будмакс", expense.Vendor);
        Assert.Equal(new DateOnly(2026, 9, 17), expense.ExpenseDate);
        Assert.Equal(1.0, expense.Confidence);
        Assert.Null(expense.ClarificationMessage);
    }

    [Fact]
    public void ItemsWithoutANameOrAPriceAreDroppedAndNoItemsMeansAQuestion()
    {
        RecognizedExpense expense = RecognitionContract.Parse("""
            {"items":[{"name":"","price":100},{"name":"Пісок","price":0},{"name":"Щебінь","price":-5},{"name":"Нічого","price":null}],
             "vendor":null,"expense_date":"not a date","receipt_total":-1,"confidence":-0.2,"missing_fields":["PRICE","price"],
             "clarification_message":"За скільки?","clarification_example":"пісок 500"}
            """).Value;

        Assert.Empty(expense.Items);
        Assert.Null(expense.ExpenseDate);
        Assert.Null(expense.ReceiptTotal);
        Assert.Equal(0, expense.Confidence);
        Assert.Equal(["price", "items"], expense.MissingFields);
        Assert.True(expense.NeedsClarification);
        Assert.Equal(("За скільки?", "пісок 500"), (expense.ClarificationMessage, expense.ClarificationExample));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json at all")]
    [InlineData("{\"items\": \"nope\"}")]
    [InlineData("null")]
    public void AnythingElseIsAFailureNotAnException(string json)
    {
        Result<RecognizedExpense> parsed = RecognitionContract.Parse(json);

        Assert.False(parsed.IsSuccess);
        Assert.StartsWith("expenses.recognition.", parsed.Error!.Code, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("грн", "UAH")]
    [InlineData("₴", "UAH")]
    [InlineData("UAH", "UAH")]
    [InlineData("дол.", "USD")]
    [InlineData("€", "EUR")]
    [InlineData("євро", "EUR")]
    [InlineData("zł", "PLN")]
    [InlineData("gbp", "GBP")]
    [InlineData("монети", null)]
    [InlineData(null, null)]
    public void CurrenciesAreCodesOrNothing(string? written, string? expected) =>
        Assert.Equal(expected, RecognitionContract.NormalizeCurrency(written));

    [Fact]
    public void ThePreparedDocumentIsKopecksWithTheReceivedDayAsFallbackAndSurvivesTheRoundTrip()
    {
        RecognizedExpense expense = RecognitionContract.Parse(ExpensesHarness.TwoItems).Value;
        PreparedSubmission prepared = PreparedSubmission.From(expense, new DateOnly(2026, 9, 18));

        Assert.Equal([48_000L, 12_000L], prepared.Items.Select(static item => item.AmountKop));
        Assert.Equal((60_000L, "UAH", new DateOnly(2026, 9, 18), true, false), (prepared.TotalKop, prepared.Currency, prepared.ExpenseDate, prepared.HasItems, prepared.IsQuestion));
        Assert.Null(prepared.ReceiptTotalKop);

        PreparedSubmission again = PreparedSubmission.Parse(prepared.ToJson())!;
        Assert.Equal(prepared.ToJson(), again.ToJson());
        Assert.Null(PreparedSubmission.Parse("{not json"));
        Assert.Null(PreparedSubmission.Parse(null));
    }

    [Fact]
    public void CorrectionsMakeANewDocumentAndAnAnswerClosesTheQuestion()
    {
        PreparedSubmission prepared = PreparedSubmission.From(RecognitionContract.Parse(ExpensesHarness.Question).Value, new DateOnly(2026, 9, 18));
        Assert.True(prepared.IsQuestion);
        Assert.Equal(("Скільки коштував цемент?", "цемент 2 мішки 480"), (prepared.Question, prepared.Example));

        PreparedSubmission answered = prepared.WithAnswer("480");
        Assert.False(answered.IsQuestion);
        Assert.Equal(["480"], answered.Answers);
        Assert.Equal(["Скільки коштував цемент?"], answered.Asked);
        Assert.Equal(["480", "і цвяхи 120"], answered.WithAnswer("і цвяхи 120").Answers);
        Assert.Equal(["Скільки коштував цемент?", ""], answered.WithAnswer("і цвяхи 120").Asked);

        PreparedSubmission items = PreparedSubmission.From(RecognitionContract.Parse(ExpensesHarness.TwoItems).Value, new DateOnly(2026, 9, 18), answered.Answers, answered.Asked);
        PreparedSubmission corrected = items.WithAmount(0, 50_050).WithName(1, "Цвяхи 100 мм").WithCurrency("EUR").WithDate(new DateOnly(2026, 9, 15)).WithWarnings(["low_confidence"]);

        Assert.Equal([50_050L, 12_000L], corrected.Items.Select(static item => item.AmountKop));
        Assert.Equal(["Цемент М500 2 мішки", "Цвяхи 100 мм"], corrected.Items.Select(static item => item.Name));
        Assert.All(corrected.Items, static item => Assert.Equal("EUR", item.Currency));
        Assert.Equal((new DateOnly(2026, 9, 15), 62_050L, "EUR"), (corrected.ExpenseDate, corrected.TotalKop, corrected.Currency));
        Assert.Equal(["low_confidence"], corrected.Warnings);
        Assert.Equal(["480"], corrected.Answers);
        Assert.Equal(["Скільки коштував цемент?"], corrected.Asked);
        Assert.Equal([48_000L, 12_000L], items.Items.Select(static item => item.AmountKop)); // the original is untouched
    }

    [Fact]
    public void DoubtsAreTheFourWarningsOfThePlan()
    {
        PreparedSubmission sure = PreparedSubmission.From(RecognitionContract.Parse(ExpensesHarness.Receipt).Value, new DateOnly(2026, 9, 18));
        Assert.Empty(SubmissionDoubts.Evaluate(sure, DoubtThresholds.Defaults, looksLikeDuplicate: false));
        Assert.Equal([PreparedWarnings.PossibleDuplicate], SubmissionDoubts.Evaluate(sure, DoubtThresholds.Defaults, looksLikeDuplicate: true));

        // 0.84 is under 0.80 + 0.05; with no margin it passes.
        PreparedSubmission unsure = sure with { Confidence = 0.84 };
        Assert.Equal([PreparedWarnings.LowConfidence], SubmissionDoubts.Evaluate(unsure, DoubtThresholds.Defaults, false));
        Assert.Empty(SubmissionDoubts.Evaluate(unsure, DoubtThresholds.Defaults with { ConfirmationMargin = 0 }, false));

        // The receipt says 3 505,50; items adding up to 3 400 are 3 % off — over the 1 % tolerance, under a 5 % one.
        PreparedSubmission mismatch = sure.WithAmount(0, 309_450);
        Assert.Equal([PreparedWarnings.TotalMismatch], SubmissionDoubts.Evaluate(mismatch, DoubtThresholds.Defaults, false));
        Assert.False(SubmissionDoubts.IsMismatch(mismatch, tolerancePercent: 5));
        Assert.False(SubmissionDoubts.IsMismatch(sure with { ReceiptTotalKop = null }, 1));

        // Over confirm_above_amount_kop, whatever the confidence; a threshold of 0 switches the rule off.
        PreparedSubmission large = sure.WithAmount(0, 6_000_000);
        Assert.Contains(PreparedWarnings.LargeAmount, SubmissionDoubts.Evaluate(large, DoubtThresholds.Defaults, false));
        Assert.DoesNotContain(PreparedWarnings.LargeAmount, SubmissionDoubts.Evaluate(large, DoubtThresholds.Defaults with { ConfirmAboveAmountKop = 0 }, false));
    }
}
