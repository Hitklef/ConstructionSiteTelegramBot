using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;

namespace IBK.Bots.MiniApp;

/// <summary>
/// Telegram's <c>initData</c>, checked (plan/20 §4). This is the whole of the Mini App's authentication: Telegram
/// signs a query string with a key derived from the bot's own token, and a server that verifies the signature knows
/// both who the person is and that Telegram said so. There is no cookie, no session and no password anywhere in this
/// app, which means there is none of any of those to steal.
/// <para>
/// The algorithm is Telegram's and is followed exactly, because every shortcut in it is a way in:
/// <c>secret = HMAC_SHA256("WebAppData", bot_token)</c> — note the key and the message are the way round that reads
/// backwards — and the signature is <c>HMAC_SHA256(secret, data_check_string)</c>, where the check string is every
/// field but <c>hash</c>, written <c>key=value</c>, sorted by key, joined with newlines. Telegram's newer
/// <c>signature</c> field (its Ed25519 key for third parties) is a field like any other here: it is left out only of
/// the third-party check string, which is not this one. Until 2026-10-06 it was left out of this one too, and since
/// Telegram sends it with every init data, every real request was refused with "signature does not match".
/// </para>
/// </summary>
internal static class InitData
{
    /// <summary>The key Telegram derives the signing secret with; a constant of the protocol, not of this system.</summary>
    private const string SecretKey = "WebAppData";

    /// <summary>
    /// Checks the signature and the age, and returns who it says the person is. Every failure is the same failure
    /// from outside — <see cref="InitDataResult.Failed"/> carries a reason for the log and nothing reaches the
    /// caller but "no" — because an attacker who learns *why* their forgery was refused learns how to improve it.
    /// </summary>
    public static InitDataResult Validate(string? initData, string botToken, TimeSpan maxAge, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(initData))
        {
            return InitDataResult.Failed("no init data");
        }

        if (string.IsNullOrEmpty(botToken))
        {
            return InitDataResult.Failed("no bot token configured");
        }

        // Telegram sends a query string. Parsing it by hand keeps the decoding in one place: a value is percent-
        // decoded exactly once, and the check string is built from the decoded values, which is what Telegram signed.
        Dictionary<string, string> fields = new(StringComparer.Ordinal);
        foreach (string pair in initData.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = pair.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                return InitDataResult.Failed("malformed field");
            }

            string name = HttpUtility.UrlDecode(pair[..equals]);
            string value = HttpUtility.UrlDecode(pair[(equals + 1)..]);
            if (!fields.TryAdd(name, value))
            {
                // A repeated field is how a forger tries to make the check string and the parsed values disagree.
                return InitDataResult.Failed("repeated field");
            }
        }

        if (!fields.TryGetValue("hash", out string? provided) || provided.Length == 0)
        {
            return InitDataResult.Failed("no hash");
        }

        // Everything but "hash" — "signature" included: Telegram signs it with the rest (see the summary).
        string check = string.Join(
            '\n',
            fields
                .Where(static field => field.Key is not "hash")
                .OrderBy(static field => field.Key, StringComparer.Ordinal)
                .Select(static field => $"{field.Key}={field.Value}"));

        byte[] secret = HMACSHA256.HashData(Encoding.UTF8.GetBytes(SecretKey), Encoding.UTF8.GetBytes(botToken));
        byte[] expected = HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(check));

        Span<byte> actual = stackalloc byte[expected.Length];
        if (!TryDecodeHex(provided, actual))
        {
            return InitDataResult.Failed("hash is not a signature");
        }

        // Constant time: a comparison that returns early tells an attacker how much of a guess was right.
        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
        {
            return InitDataResult.Failed("signature does not match");
        }

        if (!fields.TryGetValue("auth_date", out string? authDate)
            || !long.TryParse(authDate, NumberStyles.Integer, CultureInfo.InvariantCulture, out long seconds))
        {
            return InitDataResult.Failed("no auth_date");
        }

        DateTimeOffset signed = DateTimeOffset.FromUnixTimeSeconds(seconds);
        if (signed > now.AddMinutes(5))
        {
            // Signed in the future: either a clock is wrong or somebody is trying to mint a token that never expires.
            return InitDataResult.Failed("auth_date is in the future");
        }

        if (now - signed > maxAge)
        {
            return InitDataResult.Failed("expired");
        }

        if (!fields.TryGetValue("user", out string? user) || user.Length == 0)
        {
            return InitDataResult.Failed("no user");
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(user);
            if (!document.RootElement.TryGetProperty("id", out JsonElement id) || !id.TryGetInt64(out long telegramUserId))
            {
                return InitDataResult.Failed("user without an id");
            }

            string? language = document.RootElement.TryGetProperty("language_code", out JsonElement code)
                ? code.GetString()
                : null;

            return InitDataResult.Ok(telegramUserId, language, signed);
        }
        catch (JsonException)
        {
            return InitDataResult.Failed("user is not JSON");
        }
    }

    /// <summary>
    /// Telegram writes the hash as lower-case hex. <see cref="Convert.FromHexString(string)"/> would do, but it
    /// throws on bad input and allocates; this says no instead, which is what every other parser in this system does.
    /// </summary>
    private static bool TryDecodeHex(string value, Span<byte> destination)
    {
        if (value.Length != destination.Length * 2)
        {
            return false;
        }

        for (int at = 0; at < destination.Length; at++)
        {
            if (!TryHex(value[at * 2], out int high) || !TryHex(value[(at * 2) + 1], out int low))
            {
                return false;
            }

            destination[at] = (byte)((high << 4) | low);
        }

        return true;

        static bool TryHex(char character, out int value)
        {
            value = character switch
            {
                >= '0' and <= '9' => character - '0',
                >= 'a' and <= 'f' => character - 'a' + 10,
                >= 'A' and <= 'F' => character - 'A' + 10,
                _ => -1,
            };

            return value >= 0;
        }
    }
}

/// <summary>What came of checking init data: who Telegram says it is, or why it was not believed.</summary>
/// <param name="TelegramUserId">The account Telegram signed for; 0 when the check failed.</param>
/// <param name="Language">The client's language tag, before the person's own setting is known.</param>
/// <param name="SignedAt">When Telegram signed it.</param>
/// <param name="Reason">Why it was refused; null when it was not. For the log, never for the response.</param>
internal sealed record InitDataResult(long TelegramUserId, string? Language, DateTimeOffset SignedAt, string? Reason)
{
    public static InitDataResult Ok(long telegramUserId, string? language, DateTimeOffset signedAt) =>
        new(telegramUserId, language, signedAt, null);

    public static InitDataResult Failed(string reason) =>
        new(0, null, DateTimeOffset.MinValue, reason);

    public bool IsValid => Reason is null;
}
