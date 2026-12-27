using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Jobs;
using IBK.Bots.Core.Localization;

namespace IBK.Bots.Core.Tests.Jobs;

/// <summary>
/// The five fields, read in Kyiv (plan/10 §4, ARCHITECTURE §4). A cron that is a few lines of our own instead of a
/// package has to earn it, and the way it earns it is here: the subset the schedules actually use, the rule every
/// other cron has about the two day fields, and the two nights a year when local time is not a straight line.
/// </summary>
public sealed class CronTests
{
    [Theory]
    // Every minute, and the next one is the next minute.
    [InlineData("* * * * *", "2026-03-02T12:00:30", "2026-03-02T12:01:00")]
    // A time of day; the same day when it is still ahead, the next when it is not.
    [InlineData("5 3 * * *", "2026-03-02T00:10:00", "2026-03-02T03:05:00")]
    [InlineData("5 3 * * *", "2026-03-02T03:05:00", "2026-03-03T03:05:00")]
    // A step.
    [InlineData("*/15 * * * *", "2026-03-02T12:07:00", "2026-03-02T12:15:00")]
    [InlineData("0 */6 * * *", "2026-03-02T07:00:00", "2026-03-02T12:00:00")]
    // A list and a range: Monday to Friday at 16:00 is what every reminder rule looks like.
    [InlineData("0 16 * * 1-5", "2026-03-06T17:00:00", "2026-03-09T16:00:00")]
    [InlineData("30 8,20 * * *", "2026-03-02T09:00:00", "2026-03-02T20:30:00")]
    // Day of week: 0 and 7 are both Sunday.
    [InlineData("0 9 * * 0", "2026-03-02T00:00:00", "2026-03-08T09:00:00")]
    [InlineData("0 9 * * 7", "2026-03-02T00:00:00", "2026-03-08T09:00:00")]
    // A day of the month, which is how a monthly job is written.
    [InlineData("0 4 1 * *", "2026-03-02T00:00:00", "2026-04-01T04:00:00")]
    // Both day fields restricted: either matches, however odd that reads. 1 April is a Wednesday.
    [InlineData("0 4 1 * 1", "2026-03-02T05:00:00", "2026-03-09T04:00:00")]
    [InlineData("0 4 1 * 3", "2026-03-30T05:00:00", "2026-04-01T04:00:00")]
    public void TheNextOccurrenceIsWhenAPersonWouldSayItIs(string expression, string after, string expected)
    {
        DateTimeOffset from = Formats.FromKyiv(DateTime.Parse(after, System.Globalization.CultureInfo.InvariantCulture));
        DateTimeOffset next = Cron.Parse(expression).Next(from);

        Assert.Equal(
            Formats.FromKyiv(DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture)),
            next);
    }

    /// <summary>
    /// "16:00" is 16:00 on the wall in January and in July. A schedule that drifted by an hour twice a year would be
    /// a bug nobody reports and everybody notices.
    /// </summary>
    [Fact]
    public void ATimeOfDayIsTheSameTimeOfDayInSummerAndInWinter()
    {
        Cron cron = Cron.Parse("0 16 * * *");

        DateTimeOffset winter = cron.Next(Formats.FromKyiv(new DateTime(2026, 1, 15, 9, 0, 0)));
        DateTimeOffset summer = cron.Next(Formats.FromKyiv(new DateTime(2026, 7, 15, 9, 0, 0)));

        Assert.Equal(16, Formats.Local(winter).Hour);
        Assert.Equal(16, Formats.Local(summer).Hour);

        // In UTC they are an hour apart, which is the whole point of storing UTC and showing Kyiv.
        Assert.Equal(14, winter.UtcDateTime.Hour);
        Assert.Equal(13, summer.UtcDateTime.Hour);
    }

    /// <summary>The spring hour that does not exist: a job scheduled inside it runs once, at the first hour that does.</summary>
    [Fact]
    public void TheHourThatDoesNotExistIsNotWaitedFor()
    {
        // Kyiv jumps 03:00 → 04:00 on the last Sunday of March 2026 (29 March).
        DateTimeOffset next = Cron.Parse("30 3 * * *").Next(Formats.FromKyiv(new DateTime(2026, 3, 29, 1, 0, 0)));

        Assert.True(next > Formats.FromKyiv(new DateTime(2026, 3, 29, 1, 0, 0)));
        Assert.Equal(new DateTime(2026, 3, 29, 1, 30, 0, DateTimeKind.Utc), next.UtcDateTime);
    }

    [Theory]
    [InlineData("")]
    [InlineData("* * * *")]
    [InlineData("* * * * * *")]
    [InlineData("60 * * * *")]
    [InlineData("* 24 * * *")]
    [InlineData("* * 0 * *")]
    [InlineData("* * * 13 *")]
    [InlineData("* * * * 8")]
    [InlineData("5-1 * * * *")]
    [InlineData("*/0 * * * *")]
    [InlineData("x * * * *")]
    public void ACronThatCannotBeReadIsRefusedRatherThanGuessed(string expression)
    {
        Assert.False(Cron.TryParse(expression, out Cron? cron));
        Assert.Null(cron);
    }

    /// <summary>Every schedule the platform ships is one this parser reads — the check the start sequence also makes.</summary>
    [Fact]
    public void EverySchedulePlatformShipsIsReadable()
    {
        foreach (JobDefinition definition in JobKinds.Recurring)
        {
            Assert.True(Cron.TryParse(definition.Cron, out _), definition.Kind);
        }
    }
}
