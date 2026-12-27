using System.Text;

namespace IBK.Bots.Staffing.Domain;

/// <summary>
/// One worker, as the foreman wrote him and as the module compares him (plan/14 §4, StaffTrackerBot's
/// <c>PersonName</c>). The owner's rule from the first day: a name is never validated, looked up or corrected —
/// there is no list of workers anywhere, and «Петро» and «Петро Іванович» are two different people if that is how
/// they were written. All this type does is collapse the whitespace somebody's thumb left behind, and keep a second
/// spelling that answers one question only: "is this the same name twice?"
/// </summary>
/// <param name="Display">What the foreman wrote, with runs of whitespace collapsed to single spaces.</param>
/// <param name="Normalized">The same, upper-cased, for comparison — never shown to anybody.</param>
public sealed record PersonName(string Display, string Normalized)
{
    /// <summary>Longer than this is not a name but a pasted paragraph; the step refuses it before the store sees it.</summary>
    public const int MaximumLength = 120;

    /// <summary>The written form as a person; <see langword="null"/> when nothing but whitespace was written.</summary>
    public static PersonName? From(string? written)
    {
        string display = Collapse(written, upperCase: false);
        return display.Length == 0 ? null : new PersonName(display, Collapse(display, upperCase: true));
    }

    public override string ToString() => Display;

    /// <summary>
    /// Runs of any whitespace become one space, the ends are trimmed, and nothing else changes — no transliteration,
    /// no case fixing, no initials expanded. Upper-casing is invariant, so «і» and «І» are the same person and a
    /// Turkish locale on somebody's server does not make them two.
    /// </summary>
    private static string Collapse(string? value, bool upperCase)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        StringBuilder result = new(value.Length);
        bool pendingSpace = false;
        foreach (char character in value)
        {
            if (char.IsWhiteSpace(character))
            {
                pendingSpace = result.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                result.Append(' ');
                pendingSpace = false;
            }

            result.Append(upperCase ? char.ToUpperInvariant(character) : character);
        }

        return result.ToString();
    }
}
