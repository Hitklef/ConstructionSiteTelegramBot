using System.Text.RegularExpressions;

namespace IBK.Bots.Core.Logging;

/// <summary>
/// The last line of defence for secrets (SECURITY §4, part 24): whatever reaches the database sink or the monitoring
/// group is scrubbed of anything shaped like a credential — a Telegram bot token, a PEM private key, an API key, a
/// bearer token, a Google refresh/access token — whoever put it there: a developer's log line, an exception message
/// that quotes a request, or a foreman pasting the bot's own token into a chat. The shape is what is matched, not the
/// value, so a secret nobody configured yet is masked all the same. The mask keeps four characters so that two
/// different tokens can still be told apart in a trail.
/// </summary>
public static partial class SecretMasker
{
    public const string Mask = "•••";

    /// <summary>What a text becomes when the masker could not finish reading it: nothing of it is kept.</summary>
    public const string Unreadable = "[" + Mask + " text withheld: too long to scrub]";

    /// <summary>Whether a text contains something shaped like a secret (or could not be read to the end, which counts).</summary>
    public static bool Contains(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        try
        {
            return Secrets().IsMatch(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }

    /// <summary>
    /// The text with every secret-shaped run replaced by its first four characters and the mask. A text the masker
    /// cannot finish within its budget is withheld whole rather than passed on unread: a lost log line is cheaper than
    /// a token in one.
    /// </summary>
    public static string Scrub(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        try
        {
            return Secrets().Replace(text, Replacement);
        }
        catch (RegexMatchTimeoutException)
        {
            return Unreadable;
        }
    }

    private static string Replacement(Match match)
    {
        string value = match.Value;
        // A PEM block is masked whole; a token keeps a recognisable head.
        if (value.StartsWith("-----BEGIN", StringComparison.Ordinal))
        {
            return "-----BEGIN PRIVATE KEY-----" + Mask + "-----END PRIVATE KEY-----";
        }

        // "Bearer …" keeps its scheme so the log still says what kind of header it was.
        if (value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return "Bearer " + Head(value[7..]) + Mask;
        }

        return Head(value) + Mask;
    }

    private static string Head(string value) => value.Length > 8 ? value[..4] : string.Empty;

    // Telegram bot token: 8-10 digits, a colon, 30 or more characters of the base64url alphabet (35 today; the shape is
    // matched loosely on purpose — a masker that misses a token by one character is worse than one that masks a little more).
    // PEM private key block, including its body and the END line (greedy but bounded by the END marker).
    // OpenAI-style keys (sk-…), Google OAuth tokens (ya29.…, 1//…), Bearer headers.
    [GeneratedRegex(
        @"\b\d{8,10}:[A-Za-z0-9_-]{30,}" +
        @"|-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z ]*PRIVATE KEY-----" +
        @"|-----BEGIN [A-Z ]*PRIVATE KEY-----[^\n]*" +
        @"|\bsk-[A-Za-z0-9_-]{20,}\b" +
        @"|\bya29\.[A-Za-z0-9_-]{20,}\b" +
        @"|\b1//[A-Za-z0-9_-]{20,}\b" +
        @"|\bBearer\s+[A-Za-z0-9._~+/=-]{16,}",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        matchTimeoutMilliseconds: 5_000)]
    private static partial Regex Secrets();
}
