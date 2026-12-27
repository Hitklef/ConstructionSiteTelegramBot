using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Expenses.Infrastructure.Callbacks;

namespace IBK.Bots.Expenses.Tests.Callbacks;

/// <summary>
/// The payloads under the cards (UI_KIT §3, §4 <c>NumberKeypad</c>): every one of them a valid <see cref="CallbackData"/>
/// under the module's prefix, and the keypad's state — item and digits — read back from the argument without trusting it.
/// </summary>
public sealed class ExpensesCallbacksTests
{
    [Fact]
    public void EveryPayloadIsAValidCallbackUnderTheModulesPrefix()
    {
        string[] payloads =
        [
            ExpensesCallbacks.Write(42), ExpensesCallbacks.Cancel(42), ExpensesCallbacks.Fix(42), ExpensesCallbacks.Card(42),
            ExpensesCallbacks.Amount(42), ExpensesCallbacks.Amount(42, 7), ExpensesCallbacks.Key(42, 7, string.Empty), ExpensesCallbacks.Key(42, 7, "1250p5"),
            ExpensesCallbacks.SetAmount(42, 7, "1250p5"), ExpensesCallbacks.Name(42), ExpensesCallbacks.Name(42, 3), ExpensesCallbacks.Date(42),
            ExpensesCallbacks.Currency(42), ExpensesCallbacks.SetCurrency(42, "EUR"), ExpensesCallbacks.Photo(42), ExpensesCallbacks.Answer(42),
            ExpensesCallbacks.Undo(42), ExpensesCallbacks.Key(long.MaxValue, 99, "999999999999"),
        ];

        Assert.All(payloads, payload =>
        {
            Assert.True(CallbackData.TryParse(payload, out CallbackData? data), payload);
            Assert.Equal(ExpensesCallbacks.Prefix, data!.Prefix);
            Assert.True(data.Id is 42 or long.MaxValue, payload);
        });
        Assert.Equal(payloads.Length, payloads.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData("i0", true, 0, "")]
    [InlineData("i7_", true, 7, "")]
    [InlineData("i7_1250p5", true, 7, "1250p5")]
    [InlineData("i99_0", true, 99, "0")]
    [InlineData("i100", false, 0, "")]
    [InlineData("x1", false, 0, "")]
    [InlineData("i", false, 0, "")]
    [InlineData("i1_12p3p4", false, 0, "")]
    [InlineData("i1_12a", false, 0, "")]
    [InlineData("i1_123456789012", true, 1, "123456789012")]
    [InlineData("i1_1234567890123", false, 0, "")]
    [InlineData("i1_99999999999999999999", false, 0, "")]
    [InlineData(null, false, 0, "")]
    public void TheItemAndTheDigitsAreReadFromTheArgumentOrRefused(string? argument, bool expected, int item, string digits)
    {
        bool parsed = ExpensesCallbacks.TryParseItem(argument, out int actualItem, out string actualDigits);

        Assert.Equal(expected, parsed);
        if (parsed)
        {
            Assert.Equal((item, digits), (actualItem, actualDigits));
        }
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("0", 0L)]
    [InlineData("480", 48_000L)]
    [InlineData("1250p5", 125_050L)]
    [InlineData("1250p05", 125_005L)]
    [InlineData("p5", 50L)]
    [InlineData("12p", 1_200L)]
    [InlineData("12p345", null)]
    [InlineData("1234567890123", null)]
    public void DigitsBecomeKopecksOrNothing(string digits, long? expected) =>
        Assert.Equal(expected, ExpensesCallbacks.Kopecks(digits));

    [Theory]
    [InlineData("", "0")]
    [InlineData("5", "5")]
    [InlineData("1250", "1 250")]
    [InlineData("1250p", "1 250,")]
    [InlineData("1250p5", "1 250,5")]
    [InlineData("p5", "0,5")]
    public void TheDisplayIsWhatAPersonReads(string digits, string expected) =>
        Assert.Equal(expected, ExpensesCallbacks.Display(digits));
}
