using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;

namespace IBK.Bots.Core.Localization;

/// <summary>
/// How numbers, money, dates and times are written for a person (UI_KIT §9). One place, because a foreman who sees
/// <c>1 850,00 грн</c> in one module and <c>1850.0 UAH</c> in another learns that the bot is two bots.
/// Everything is shown in Kyiv time while everything is stored in UTC (ARCHITECTURE §4): a report submitted at
/// 00:30 Kyiv belongs to that day, not to the previous one, and only this class knows the difference.
/// </summary>
public static class Formats
{
    /// <summary>The one display zone (ARCHITECTURE §4); the platform never asks a person for their own.</summary>
    public const string TimeZoneId = "Europe/Kyiv";

    /// <summary>Money is stored in kopiykas, because a hundredth of a hryvnia is not a rounding error to anybody.</summary>
    public const int KopiykasPerHryvnia = 100;

    private static readonly TimeZoneInfo Kyiv = Resolve();

    /// <summary>Today, as the person would say it.</summary>
    public static DateOnly Today(IClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.UtcNow, Kyiv).DateTime);
    }

    /// <summary>A stored instant as the day and time a person sees it.</summary>
    public static DateTimeOffset Local(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, Kyiv);

    /// <summary>
    /// The other direction: a wall-clock time in Kyiv as the instant to store (part 10 — a reminder at 16:00, a cron
    /// at 03:10). The hour that does not exist on the spring change is read as the first one that does, and the hour
    /// that happens twice in autumn as the first of the two — a job runs once either way, which is what matters.
    /// </summary>
    public static DateTimeOffset FromKyiv(DateTime local)
    {
        DateTime unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (Kyiv.IsInvalidTime(unspecified))
        {
            unspecified = unspecified.AddHours(1);
        }

        return new DateTimeOffset(unspecified, Kyiv.GetUtcOffset(unspecified));
    }

    /// <summary>A Kyiv day and a Kyiv wall-clock time as the instant they are.</summary>
    public static DateTimeOffset FromKyiv(DateOnly day, TimeOnly time) => FromKyiv(day.ToDateTime(time));

    /// <summary><c>17.09</c> — the everyday spelling; the year is added only when it is not this one.</summary>
    public static string Day(DateOnly day) => day.ToString("dd.MM", CultureInfo.InvariantCulture);

    public static string FullDay(DateOnly day) => day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    /// <summary><c>08:30</c>, Kyiv.</summary>
    public static string Time(DateTimeOffset instant) => Local(instant).ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary><c>28.09.2026 10:14</c>, Kyiv — a moment with its day spelled out: when the running build was made, and since when it runs.</summary>
    public static string Moment(DateTimeOffset instant) => Local(instant).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

    /// <summary><c>1 850,00 грн</c> in uk and ru, <c>1,850.00 UAH</c> in en — from kopiykas.</summary>
    public static string Money(long kopiykas, string language)
    {
        decimal amount = kopiykas / (decimal)KopiykasPerHryvnia;
        return language == Languages.English
            ? string.Create(CultureInfo.InvariantCulture, $"{amount:N2} UAH")
            : amount.ToString("N2", Ukrainian) + " грн";
    }

    /// <summary>
    /// <c>дд.мм</c> or <c>дд.мм.рррр</c>, as a foreman types it. A day without a year means the most recent one:
    /// on 2 January, "31.12" is last December and not a date eleven months in the future. That is right for the day
    /// something happened — a receipt, a report — and wrong for the day something is expected, which is what
    /// <paramref name="ahead"/> is for: then a day without a year is the nearest such day, so on 28 December "05.01"
    /// is next January rather than last, and "27.12" is still yesterday — a slip the caller refuses, rather than a
    /// delivery date a year away.
    /// </summary>
    public static bool TryParseDay(string? text, DateOnly today, out DateOnly day, bool ahead = false)
    {
        day = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string trimmed = text.Trim().Replace('/', '.').Replace('-', '.');
        if (DateOnly.TryParseExact(trimmed, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out day)
            || DateOnly.TryParseExact(trimmed, "d.M.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
        {
            return true;
        }

        if (!DateOnly.TryParseExact(trimmed, "dd.MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly partial)
            && !DateOnly.TryParseExact(trimmed, "d.M", CultureInfo.InvariantCulture, DateTimeStyles.None, out partial))
        {
            return false;
        }

        day = new DateOnly(today.Year, partial.Month, partial.Day);
        if (ahead)
        {
            int from = today.DayNumber;
            DateOnly[] candidates = [day, day.AddYears(1), day.AddYears(-1)];
            day = candidates.MinBy(candidate => Math.Abs(candidate.DayNumber - from));
        }
        else if (day > today)
        {
            day = day.AddYears(-1);
        }

        return true;
    }

    /// <summary>
    /// Ukrainian and Russian count in three: 1 день, 2 дні, 5 днів. The caller passes the three forms in that order;
    /// English passes two and the third is ignored.
    /// </summary>
    public static string Plural(long count, string one, string few, string many, string language)
    {
        if (language == Languages.English)
        {
            return count == 1 ? one : few;
        }

        long last = Math.Abs(count) % 100;
        long unit = last % 10;
        if (last is >= 11 and <= 14)
        {
            return many;
        }

        return unit switch
        {
            1 => one,
            2 or 3 or 4 => few,
            _ => many,
        };
    }

    /// <summary>The culture whose number format the Ukrainian and Russian texts use: a space and a comma.</summary>
    private static readonly CultureInfo Ukrainian = CreateUkrainian();

    private static CultureInfo CreateUkrainian()
    {
        CultureInfo culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberGroupSeparator = " ";
        culture.NumberFormat.NumberDecimalSeparator = ",";
        return culture;
    }

    /// <summary>
    /// The IANA name works on Linux and, since .NET 6, on Windows too; a machine without a time-zone database would
    /// otherwise make every date in the platform wrong by two hours rather than fail loudly.
    /// </summary>
    private static TimeZoneInfo Resolve()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.CreateCustomTimeZone(TimeZoneId, TimeSpan.FromHours(2), TimeZoneId, TimeZoneId);
        }
    }
}
