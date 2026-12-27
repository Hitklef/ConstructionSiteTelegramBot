using System.Globalization;
using IBK.Bots.Core.Localization;

namespace IBK.Bots.Core.Jobs;

/// <summary>
/// The five-field cron this platform understands, evaluated in Kyiv time (plan/10 §4, ARCHITECTURE §4). It is ours
/// rather than a package for the same reason the snake_case convention is: it is eighty lines, it is exactly the
/// subset the schedules in this solution use, and it can be read in one sitting by whoever is debugging a job that
/// did not run.
/// <para>
/// Fields, in order: minute (0-59), hour (0-23), day of month (1-31), month (1-12), day of week (0-7, where both 0
/// and 7 are Sunday). Each field is <c>*</c>, a number, a list <c>a,b</c>, a range <c>a-b</c>, or a step
/// <c>*&#47;n</c> or <c>a-b&#47;n</c>. When both day-of-month and day-of-week are restricted, a day matching either
/// is a match — which is what every other cron does, however odd it reads.
/// </para>
/// <para>
/// Kyiv means the schedule survives daylight saving the way a person expects: "16:00" is 16:00 on the wall both in
/// January and in July. The hour that does not exist on the spring change is skipped, and the hour that happens twice
/// in autumn runs once, because the search walks forward in local time and never goes back.
/// </para>
/// </summary>
public sealed class Cron
{
    /// <summary>How far ahead the search gives up; four years covers 29 February and every sane schedule.</summary>
    private const int MaximumDaysAhead = 366 * 4;

    private readonly bool[] _minutes;
    private readonly bool[] _hours;
    private readonly bool[] _daysOfMonth;
    private readonly bool[] _months;
    private readonly bool[] _daysOfWeek;
    private readonly bool _dayOfMonthRestricted;
    private readonly bool _dayOfWeekRestricted;

    private Cron(string expression, bool[] minutes, bool[] hours, bool[] daysOfMonth, bool[] months, bool[] daysOfWeek,
        bool dayOfMonthRestricted, bool dayOfWeekRestricted)
    {
        Expression = expression;
        _minutes = minutes;
        _hours = hours;
        _daysOfMonth = daysOfMonth;
        _months = months;
        _daysOfWeek = daysOfWeek;
        _dayOfMonthRestricted = dayOfMonthRestricted;
        _dayOfWeekRestricted = dayOfWeekRestricted;
    }

    /// <summary>The expression as it was written; what a log line and an admin screen show.</summary>
    public string Expression { get; }

    /// <summary>Parses, or throws with the field that is wrong: a bad cron is a deployment mistake, not a runtime one.</summary>
    public static Cron Parse(string expression)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);

        string[] fields = expression.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (fields.Length != 5)
        {
            throw new FormatException(
                $"\"{expression}\" is not a cron expression: five fields are needed (minute hour day-of-month month day-of-week), {fields.Length} given.");
        }

        return new Cron(
            expression,
            Field(fields[0], 0, 59, "minute"),
            Field(fields[1], 0, 23, "hour"),
            Field(fields[2], 1, 31, "day of month"),
            Field(fields[3], 1, 12, "month"),
            DaysOfWeek(fields[4]),
            fields[2] != "*",
            fields[4] != "*");
    }

    public static bool TryParse(string? expression, out Cron? cron)
    {
        try
        {
            cron = expression is null ? null : Parse(expression);
            return cron is not null;
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            cron = null;
            return false;
        }
    }

    /// <summary>
    /// The first moment strictly after <paramref name="after"/> that this expression matches, as an instant. The
    /// search is minute by minute in Kyiv time, which is slow in theory and instant in practice: the next match of
    /// any schedule anybody writes is within a day, and the loop does nothing but compare five booleans.
    /// </summary>
    public DateTimeOffset Next(DateTimeOffset after)
    {
        DateTime local = Formats.Local(after).DateTime;
        local = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0, DateTimeKind.Unspecified).AddMinutes(1);

        DateTime limit = local.AddDays(MaximumDaysAhead);
        while (local < limit)
        {
            if (Matches(local))
            {
                return Formats.FromKyiv(local);
            }

            // Skipping a whole day when the date cannot match is what keeps "once a year" from walking a year of minutes.
            local = MatchesDate(local) ? local.AddMinutes(1) : local.Date.AddDays(1);
        }

        throw new InvalidOperationException($"The cron expression \"{Expression}\" has no next occurrence within four years.");
    }

    private bool Matches(DateTime local) =>
        MatchesDate(local) && _hours[local.Hour] && _minutes[local.Minute];

    /// <summary>
    /// The day part. When both day-of-month and day-of-week are restricted a day matching <b>either</b> is a match —
    /// the rule every cron implementation has, so that "1st of the month, and every Monday" can be written at all.
    /// </summary>
    private bool MatchesDate(DateTime local)
    {
        if (!_months[local.Month])
        {
            return false;
        }

        bool byDay = _daysOfMonth[local.Day];
        bool byWeekday = _daysOfWeek[(int)local.DayOfWeek];
        return _dayOfMonthRestricted && _dayOfWeekRestricted ? byDay || byWeekday : byDay && byWeekday;
    }

    /// <summary>Day of week accepts 0 and 7 for Sunday, and stores both so the lookup is a plain index.</summary>
    private static bool[] DaysOfWeek(string field)
    {
        bool[] allowed = Field(field, 0, 7, "day of week");
        bool[] week = new bool[7];
        for (int day = 0; day < 7; day++)
        {
            week[day] = allowed[day];
        }

        week[0] |= allowed[7];
        return week;
    }

    private static bool[] Field(string field, int min, int max, string name)
    {
        bool[] allowed = new bool[max + 1];
        foreach (string part in field.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            Apply(part, min, max, name, allowed);
        }

        if (Array.IndexOf(allowed, true) < 0)
        {
            throw new FormatException($"The {name} field \"{field}\" of a cron expression matches nothing.");
        }

        return allowed;
    }

    private static void Apply(string part, int min, int max, string name, bool[] allowed)
    {
        int step = 1;
        string range = part;
        if (part.Split('/') is [string left, string right])
        {
            range = left;
            step = Number(right, name, part);
            if (step <= 0)
            {
                throw new FormatException($"The step in \"{part}\" ({name}) must be a positive number.");
            }
        }
        else if (part.Contains('/', StringComparison.Ordinal))
        {
            throw new FormatException($"\"{part}\" is not a valid {name} field of a cron expression.");
        }

        (int from, int to) = range switch
        {
            "*" => (min, max),
            _ when range.Split('-') is [string a, string b] => (Number(a, name, part), Number(b, name, part)),
            _ => (Number(range, name, part), Number(range, name, part)),
        };

        if (from < min || to > max || from > to)
        {
            throw new FormatException($"\"{part}\" is outside the {name} range {min}-{max} of a cron expression.");
        }

        for (int value = from; value <= to; value += step)
        {
            allowed[value] = true;
        }
    }

    private static int Number(string text, string name, string part) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            ? value
            : throw new FormatException($"\"{part}\" is not a valid {name} field of a cron expression.");
}
