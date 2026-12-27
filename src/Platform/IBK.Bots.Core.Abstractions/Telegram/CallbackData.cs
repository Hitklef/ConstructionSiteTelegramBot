using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace IBK.Bots.Core.Abstractions.Telegram;

/// <summary>
/// The two letters that open every <c>callback_data</c> and name the owner of the button (UI_KIT §3). The same letters
/// uppercase are the incident-code prefixes, so a person who reports <c>EX-3F7K</c> and a person who pressed
/// <c>ex:ok:17</c> are talking about the same module.
/// </summary>
public static class CallbackPrefixes
{
    public const string Expenses = "ex";
    public const string Staffing = "st";
    public const string Materials = "mt";
    public const string Office = "of";
    public const string Admin = "ad";

    /// <summary>Core's own components: the menu, the pickers, corrections.</summary>
    public const string Core = "co";

    /// <summary>Decisions on approvals (part 25).</summary>
    public const string Approvals = "ap";

    /// <summary>Answers to reminders (part 10).</summary>
    public const string Reminders = "rm";

    /// <summary>Report actions (part 19).</summary>
    public const string Reports = "rp";

    /// <summary>Every prefix Core or a module may claim.</summary>
    public static IReadOnlyList<string> All { get; } =
        [Expenses, Staffing, Materials, Office, Admin, Core, Approvals, Reminders, Reports];

    /// <summary>The prefixes Core owns itself; a module registering one of these fails startup.</summary>
    public static IReadOnlyList<string> CoreOwned { get; } = [Core, Approvals, Reminders, Reports];

    /// <summary>The module whose limits a button press counts against; <see cref="ModuleCodes.Core"/> for Core's own.</summary>
    public static string ModuleOf(string? prefix) => prefix switch
    {
        Expenses => ModuleCodes.Expenses,
        Staffing => ModuleCodes.Staffing,
        Materials => ModuleCodes.Materials,
        Office => ModuleCodes.Office,
        Admin => ModuleCodes.Admin,
        _ => ModuleCodes.Core,
    };

    public static bool IsKnown(string? prefix) => prefix is not null && All.Contains(prefix, StringComparer.Ordinal);
}

/// <summary>
/// The canonical <c>callback_data</c> layout <c>&lt;prefix&gt;:&lt;action&gt;:&lt;id&gt;[:&lt;arg&gt;]</c> (UI_KIT §3).
/// Two rules make it safe: it never carries anything but a prefix, a short action name, a number and one optional
/// short argument — so nothing a user could forge reaches a query — and parsing it cannot throw on any input
/// (SECURITY §4: every parser returns a typed failure). Telegram allows 64 bytes; longer data is refused when the
/// button is built, not when it is pressed.
/// </summary>
/// <param name="Prefix">Two lower-case letters from <see cref="CallbackPrefixes"/>.</param>
/// <param name="Action">What to do — lower-case letters, digits and underscores.</param>
/// <param name="Id">The record the action is about; 0 when the action needs none.</param>
/// <param name="Argument">One extra value (a page number, a choice), same character rules as the action.</param>
public sealed record CallbackData(string Prefix, string Action, long Id, string? Argument = null)
{
    /// <summary>Telegram's own limit on <c>callback_data</c>, in bytes of UTF-8.</summary>
    public const int MaxBytes = 64;

    public const int PrefixLength = 2;

    private const int MaxActionLength = 16;

    private const int MaxArgumentLength = 24;

    /// <summary>The module whose handler limits this press counts against.</summary>
    public string Module => CallbackPrefixes.ModuleOf(Prefix);

    /// <summary>The text to put on the button. Throws when the parts are not renderable — a programming error.</summary>
    public static string Render(string prefix, string action, long id, string? argument = null)
    {
        CallbackData data = new(prefix, action, id, argument);
        return data.Render();
    }

    /// <summary>The text to put on the button.</summary>
    public string Render()
    {
        if (!IsRenderable(out string? problem))
        {
            throw new ArgumentException($"\"{Prefix}:{Action}:{Id}\" is not a valid callback payload: {problem}");
        }

        string text = Argument is null
            ? string.Create(CultureInfo.InvariantCulture, $"{Prefix}:{Action}:{Id}")
            : string.Create(CultureInfo.InvariantCulture, $"{Prefix}:{Action}:{Id}:{Argument}");
        return text;
    }

    /// <summary>Whether this payload may be put on a button, and why not when it may not.</summary>
    public bool IsRenderable([NotNullWhen(false)] out string? problem)
    {
        if (!CallbackPrefixes.IsKnown(Prefix))
        {
            problem = $"\"{Prefix}\" is not one of the prefixes in UI_KIT §3";
            return false;
        }

        if (!IsName(Action, MaxActionLength))
        {
            problem = "the action must be 1-16 characters of a-z, 0-9 and _";
            return false;
        }

        if (Id < 0)
        {
            problem = "the id must not be negative";
            return false;
        }

        if (Argument is not null && !IsName(Argument, MaxArgumentLength))
        {
            problem = "the argument must be 1-24 characters of a-z, 0-9 and _";
            return false;
        }

        int length = PrefixLength + 1 + Action.Length + 1 + Digits(Id) + (Argument is null ? 0 : 1 + Argument.Length);
        if (length > MaxBytes)
        {
            problem = $"it is {length} bytes and Telegram allows {MaxBytes}";
            return false;
        }

        problem = null;
        return true;
    }

    /// <summary>
    /// Reads what a user pressed. Everything is suspect: the data may come from a button this version never drew, from
    /// an old keyboard still on someone's screen, or from a client that sent whatever it liked. Anything that does not
    /// fit the layout exactly is simply not a callback (the router answers it with a toast).
    /// </summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out CallbackData? data)
    {
        data = null;
        if (string.IsNullOrEmpty(text) || Encoding.UTF8.GetByteCount(text) > MaxBytes)
        {
            return false;
        }

        // Exactly three or four parts: an argument may not contain a colon, so a longer split is malformed.
        string[] parts = text.Split(':');
        if (parts.Length is < 3 or > 4)
        {
            return false;
        }

        if (!CallbackPrefixes.IsKnown(parts[0])
            || !IsName(parts[1], MaxActionLength)
            || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out long id))
        {
            return false;
        }

        string? argument = parts.Length == 4 ? parts[3] : null;
        if (argument is not null && !IsName(argument, MaxArgumentLength))
        {
            return false;
        }

        data = new CallbackData(parts[0], parts[1], id, argument);
        return true;
    }

    /// <summary>The prefix of a raw payload without parsing the rest — what the router needs to pick a handler.</summary>
    public static string? PrefixOf(string? text) =>
        text is { Length: > PrefixLength } && text[PrefixLength] == ':' && CallbackPrefixes.IsKnown(text[..PrefixLength])
            ? text[..PrefixLength]
            : null;

    private static bool IsName(string value, int maximumLength)
    {
        if (value.Length == 0 || value.Length > maximumLength)
        {
            return false;
        }

        foreach (char character in value)
        {
            if (character is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static int Digits(long value)
    {
        int digits = 1;
        while (value >= 10)
        {
            value /= 10;
            digits++;
        }

        return digits;
    }
}
