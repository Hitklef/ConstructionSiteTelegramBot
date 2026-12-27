namespace IBK.Bots.Staffing.Domain;

/// <summary>Why a written list could not become a report (plan/14 §4); the module turns each into a sentence.</summary>
public enum NameListProblem
{
    /// <summary>Nothing but separators and whitespace was written.</summary>
    Empty,

    /// <summary>More names than a construction site has people; a pasted document, not a list.</summary>
    TooMany,

    /// <summary>One of the entries is longer than a name can be.</summary>
    TooLong,
}

/// <summary>
/// What the foreman typed, read as people (plan/14 §4). One message, names separated by commas, semicolons or new
/// lines — which is how they were written to StaffTrackerBot and how they will keep being written. The rules are
/// deliberately few: split, trim, drop what is empty, drop what repeats (by the normalised spelling, so «петро» after
/// «Петро» is not a second man), keep the order and the original spelling of the first time each name appeared.
/// <para>
/// Nothing here rejects a name for what it says. The two refusals are about the shape of the message — no names at
/// all, or so many that somebody pasted the wrong thing — because a report of 300 people is a mistake worth catching
/// before it is written, and a report of «Петро» is nobody's business but the foreman's.
/// </para>
/// </summary>
public static class NameList
{
    /// <summary>The most people one report may name; a brigade is tens, not hundreds.</summary>
    public const int MaximumPeople = 100;

    private static readonly char[] Separators = [',', ';', '\n', '\r'];

    /// <summary>
    /// The people of a written list, in the order written; <paramref name="problem"/> says why the result is empty.
    /// </summary>
    public static IReadOnlyList<PersonName> Parse(string? written, out NameListProblem? problem)
    {
        problem = null;
        List<PersonName> people = [];
        HashSet<string> seen = new(StringComparer.Ordinal);

        foreach (string part in (written ?? string.Empty).Split(Separators, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (PersonName.From(part) is not { } person)
            {
                continue;
            }

            if (person.Display.Length > PersonName.MaximumLength)
            {
                problem = NameListProblem.TooLong;
                return [];
            }

            if (seen.Add(person.Normalized))
            {
                people.Add(person);
            }
        }

        if (people.Count == 0)
        {
            problem = NameListProblem.Empty;
            return [];
        }

        if (people.Count > MaximumPeople)
        {
            problem = NameListProblem.TooMany;
            return [];
        }

        return people;
    }

    /// <summary>
    /// The list as one line to put back in front of the person — what «👥 Як учора» offers for editing and what the
    /// card shows. Commas, because that is what most foremen type.
    /// </summary>
    public static string Write(IEnumerable<PersonName> people)
    {
        ArgumentNullException.ThrowIfNull(people);
        return string.Join(", ", people.Select(static person => person.Display));
    }
}
