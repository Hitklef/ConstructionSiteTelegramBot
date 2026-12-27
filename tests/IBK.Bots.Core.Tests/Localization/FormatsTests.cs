using IBK.Bots.Core.Localization;

namespace IBK.Bots.Core.Tests.Localization;

/// <summary>
/// A day as a person types it. The same four characters mean two different days depending on the question: the
/// day something happened is the most recent one, the day something is expected is the nearest one — and the
/// materials module's «коли чекати» read the first way until 2026-09-28, so «05.01» on 28 December was last January.
/// </summary>
public sealed class FormatsTests
{
    private static readonly DateOnly LateDecember = new(2026, 12, 28);

    [Theory]
    [InlineData("27.12", "2026-12-27")]
    [InlineData("31.12", "2025-12-31")]
    [InlineData("05.01", "2026-01-05")]
    [InlineData("5.1", "2026-01-05")]
    [InlineData("28.12.2026", "2026-12-28")]
    public void ADayThatHappenedIsTheMostRecentOne(string typed, string expected)
    {
        Assert.True(Formats.TryParseDay(typed, LateDecember, out DateOnly day));
        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), day);
    }

    [Theory]
    [InlineData("05.01", "2027-01-05")]
    [InlineData("5/1", "2027-01-05")]
    [InlineData("31.12", "2026-12-31")]
    [InlineData("28.12", "2026-12-28")]
    [InlineData("27.12", "2026-12-27")]
    [InlineData("01.03", "2027-03-01")]
    [InlineData("20.12.2026", "2026-12-20")]
    public void ADayThatIsExpectedIsTheNearestOne(string typed, string expected)
    {
        Assert.True(Formats.TryParseDay(typed, LateDecember, out DateOnly day, ahead: true));
        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), day);
    }

    [Theory]
    [InlineData("")]
    [InlineData("завтра")]
    [InlineData("32.01")]
    [InlineData("31.02")]
    public void WhatIsNotADayIsNotOne(string typed) =>
        Assert.False(Formats.TryParseDay(typed, LateDecember, out _, ahead: true));
}
