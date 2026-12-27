using System.Globalization;

namespace IBK.Bots.Core.Abstractions.Incidents;

/// <summary>
/// The short code a person reads out over the phone (<c>EX-3F7K</c>, ARCHITECTURE §5): the module's two letters and
/// the <c>core.app_log</c> id in Crockford base32 — no <c>I</c>, <c>L</c>, <c>O</c> or <c>U</c>, so nothing is
/// mistaken for a digit and nothing accidentally spells a word. An admin types it back and gets the record and the
/// whole correlation chain.
/// </summary>
public static class IncidentCode
{
    /// <summary>Crockford's alphabet: digits first, then the letters it keeps.</summary>
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>The module prefix of an unknown or platform-wide event.</summary>
    public const string CorePrefix = "CO";

    /// <summary>The two uppercase letters of a module code (UI_KIT §3: the same letters as its callback prefix).</summary>
    public static string Prefix(string? moduleCode) => moduleCode switch
    {
        ModuleCodes.Expenses => "EX",
        ModuleCodes.Staffing => "ST",
        ModuleCodes.Materials => "MT",
        ModuleCodes.Office => "OF",
        ModuleCodes.Admin => "AD",
        _ => CorePrefix,
    };

    /// <summary>The code of one log record.</summary>
    public static string For(string? moduleCode, long appLogId) => $"{Prefix(moduleCode)}-{Encode(appLogId)}";

    /// <summary>The id part, Crockford base32, upper case, without padding.</summary>
    public static string Encode(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        if (value == 0)
        {
            return "0";
        }

        Span<char> buffer = stackalloc char[13];
        int index = buffer.Length;
        for (long rest = value; rest > 0; rest /= 32)
        {
            buffer[--index] = Alphabet[(int)(rest % 32)];
        }

        return new string(buffer[index..]);
    }

    /// <summary>
    /// The record id behind a code, or <see langword="null"/> when the text is not one. Accepts it the way people
    /// retype it: lower case, with or without the prefix, with <c>O</c> for zero and <c>I</c>/<c>L</c> for one.
    /// </summary>
    public static long? Decode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        string text = code.Trim();
        int dash = text.IndexOf('-', StringComparison.Ordinal);
        if (dash >= 0)
        {
            text = text[(dash + 1)..];
        }

        if (text.Length is 0 or > 13)
        {
            return null;
        }

        long value = 0;
        foreach (char character in text)
        {
            int digit = Alphabet.IndexOf(char.ToUpperInvariant(Forgive(character)), StringComparison.Ordinal);
            if (digit < 0)
            {
                return null;
            }

            value = (value * 32) + digit;
            if (value < 0)
            {
                return null;
            }
        }

        return value;
    }

    /// <summary>Whether a text looks like an incident code at all (the admin screen decides what to search for).</summary>
    public static bool IsCode(string? text) =>
        text is not null && text.Contains('-', StringComparison.Ordinal) && Decode(text) is not null;

    /// <summary>The characters people confuse, mapped the way Crockford prescribes.</summary>
    private static char Forgive(char character) => char.ToUpperInvariant(character) switch
    {
        'O' => '0',
        'I' or 'L' => '1',
        'U' => 'V',
        _ => character,
    };

    /// <summary>The number as the log writes it, for a message parameter.</summary>
    public static string Format(long appLogId) => appLogId.ToString(CultureInfo.InvariantCulture);
}
