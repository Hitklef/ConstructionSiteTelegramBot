using System.Text.RegularExpressions;

namespace IBK.Bots.Core.Abstractions.MasterData;

/// <summary>
/// One spelling for a phone number (DB_SCHEMA §1.2: <c>users.phone</c> is unique and E.164). People type
/// <c>0501234567</c>, <c>380501234567</c>, <c>+38 (050) 123-45-67</c> and Telegram sends <c>380501234567</c> —
/// all of them are the same person. Ukrainian numbers are completed to <c>+380…</c>; anything else must already
/// carry its country code.
/// </summary>
public static partial class PhoneNumber
{
    /// <summary>Country code the bot completes short national numbers with.</summary>
    public const string DefaultCountryCode = "+380";

    /// <summary>
    /// <see langword="true"/> and the E.164 spelling when the input is a usable phone number.
    /// Spaces, brackets, dashes and a leading <c>00</c> are removed first.
    /// </summary>
    public static bool TryNormalise(string? input, out string normalised)
    {
        normalised = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        string digits = new([.. input.Where(static c => char.IsDigit(c) || c == '+')]);
        if (digits.StartsWith("00", StringComparison.Ordinal))
        {
            digits = string.Concat("+", digits.AsSpan(2));
        }

        if (digits.StartsWith('+'))
        {
            // Already international: keep it as it is.
        }
        else if (digits.StartsWith("380", StringComparison.Ordinal))
        {
            digits = string.Concat("+", digits);
        }
        else if (digits.StartsWith('0') && digits.Length == 10)
        {
            digits = string.Concat(DefaultCountryCode, digits.AsSpan(1));
        }
        else if (digits.Length == 9 && digits[0] != '0')
        {
            // A national number without the leading zero, as some people type it. No Ukrainian operator code starts
            // with a zero, so nine digits that do are a truncated number, not a short spelling of a valid one.
            digits = string.Concat(DefaultCountryCode, digits);
        }
        else
        {
            return false;
        }

        if (!E164().IsMatch(digits))
        {
            return false;
        }

        normalised = digits;
        return true;
    }

    [GeneratedRegex(@"^\+[1-9]\d{7,14}$")]
    private static partial Regex E164();
}
