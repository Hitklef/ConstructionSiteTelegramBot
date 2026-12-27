using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace IBK.Bots.Core.Abstractions.MiniApp;

/// <summary>
/// Who opened a page from a bottom-keyboard button (plan/20 §4 revision 2026-10-06, SECURITY §5). Telegram gives such
/// a page no init data at all — <c>Telegram.WebApp.initData</c> is empty when a Mini App is launched from a keyboard
/// button, which is the one launch that may answer into the chat with <c>sendData</c> — so the page cannot say who
/// is reading it the way every other page does. The bot says it instead: the button's address carries a ticket the
/// bot signed for the person it sent the keyboard to, and the door checks it as it checks init data.
/// <para>
/// The ticket is <c>bot.account.expires.signature</c>: the bot's name in this deployment, the person's Telegram
/// account, when it stops being accepted (Unix seconds), and <c>HMAC_SHA256(key, "bot\naccount\nexpires")</c> in
/// base64url, where <c>key = HMAC_SHA256("IbkMiniAppLaunch", bot_token)</c> — Telegram's own construction for init
/// data with a key of ours, so no new secret exists and a ticket dies with the token it was signed under. The expiry
/// is rounded up to the next hour (<see cref="ExpiresAt"/>), so the same person gets the same address for an hour and
/// a keyboard the phone already has is not sent again for a new one.
/// </para>
/// <para>
/// A ticket says who; it grants nothing a person does not have. The door resolves the account to a person exactly as
/// it does for init data — unknown or switched off is "no" — and every page checks the person's roles as before.
/// </para>
/// </summary>
public static class LaunchTicket
{
    /// <summary>The query parameter the bot puts the ticket in; the bootstrap page takes it out of the address at once.</summary>
    public const string QueryName = "ticket";

    /// <summary>The <c>Authorization</c> scheme the bootstrap page sends a ticket under, beside Telegram's <c>tma</c>.</summary>
    public const string Scheme = "ibk";

    /// <summary>The key the signing secret is derived with — a constant of this system, as "WebAppData" is Telegram's.</summary>
    private const string SecretKey = "IbkMiniAppLaunch";

    /// <summary>How far past "now plus the lifetime" an expiry may be: the rounding up to the hour, and some clock skew.</summary>
    private static readonly TimeSpan Slack = TimeSpan.FromMinutes(65);

    /// <summary>
    /// When a ticket issued now stops being accepted: the next full hour after <paramref name="now"/>, plus
    /// <paramref name="lifetime"/> — between <paramref name="lifetime"/> and an hour more.
    /// </summary>
    public static DateTimeOffset ExpiresAt(DateTimeOffset now, TimeSpan lifetime)
    {
        long hour = now.ToUnixTimeSeconds() / 3600;
        return DateTimeOffset.FromUnixTimeSeconds((hour + 1) * 3600).Add(lifetime);
    }

    /// <summary>A ticket for one person of one bot, signed under that bot's token.</summary>
    public static string Issue(string bot, string botToken, long telegramUserId, DateTimeOffset expires)
    {
        ArgumentException.ThrowIfNullOrEmpty(bot);
        ArgumentException.ThrowIfNullOrEmpty(botToken);

        string account = telegramUserId.ToString(CultureInfo.InvariantCulture);
        string until = expires.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        return string.Join('.', bot, account, until, Base64Url(Sign(botToken, bot, account, until)));
    }

    /// <summary>The address with the ticket on it, after whatever query the route already has.</summary>
    public static string AppendTo(string url, string ticket)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(ticket);

        int hash = url.IndexOf('#', StringComparison.Ordinal);
        string head = hash < 0 ? url : url[..hash];
        string tail = hash < 0 ? string.Empty : url[hash..];
        return head + (head.Contains('?', StringComparison.Ordinal) ? '&' : '?') + QueryName + "=" + Uri.EscapeDataString(ticket) + tail;
    }

    /// <summary>
    /// Checks a ticket: the bot it names must have a token (<paramref name="tokenOf"/> returns null or empty for one
    /// that has not), the signature must be that token's, and it must not have expired nor expire further ahead than
    /// a ticket issued now could (<paramref name="lifetime"/>). As with init data, every failure is the same failure
    /// from outside; the reason is for the log.
    /// </summary>
    public static LaunchTicketResult Validate(string? ticket, Func<string, string?> tokenOf, DateTimeOffset now, TimeSpan lifetime)
    {
        ArgumentNullException.ThrowIfNull(tokenOf);

        if (string.IsNullOrEmpty(ticket) || ticket.Length > 512)
        {
            return LaunchTicketResult.Failed("no ticket");
        }

        // From the right: the signature, the expiry and the account never contain a dot; the bot's name might.
        string[] parts = ticket.Split('.');
        if (parts.Length < 4)
        {
            return LaunchTicketResult.Failed("malformed ticket");
        }

        string signature = parts[^1];
        string until = parts[^2];
        string account = parts[^3];
        string bot = string.Join('.', parts[..^3]);
        if (bot.Length == 0
            || !long.TryParse(account, NumberStyles.None, CultureInfo.InvariantCulture, out long telegramUserId)
            || telegramUserId <= 0
            || !long.TryParse(until, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds))
        {
            return LaunchTicketResult.Failed("malformed ticket");
        }

        if (tokenOf(bot) is not { Length: > 0 } token)
        {
            return LaunchTicketResult.Failed("unknown bot");
        }

        byte[] expected = Sign(token, bot, account, until);
        Span<byte> actual = stackalloc byte[expected.Length];
        if (!TryFromBase64Url(signature, actual))
        {
            return LaunchTicketResult.Failed("signature is not one");
        }

        // Constant time, for the reason the init-data check gives.
        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
        {
            return LaunchTicketResult.Failed("signature does not match");
        }

        if (seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
        {
            return LaunchTicketResult.Failed("malformed ticket");
        }

        DateTimeOffset expires = DateTimeOffset.FromUnixTimeSeconds(seconds);
        if (expires <= now)
        {
            return LaunchTicketResult.Failed("expired");
        }

        if (expires > now.Add(lifetime).Add(Slack))
        {
            // Signed under this token, but longer-lived than any ticket issued now: issued under a longer lifetime
            // that has since been shortened, or a clock far wrong. Either way not believed.
            return LaunchTicketResult.Failed("expires too late");
        }

        return LaunchTicketResult.Ok(bot, telegramUserId, expires);
    }

    private static byte[] Sign(string botToken, string bot, string account, string until)
    {
        byte[] secret = HMACSHA256.HashData(Encoding.UTF8.GetBytes(SecretKey), Encoding.UTF8.GetBytes(botToken));
        return HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(bot + "\n" + account + "\n" + until));
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Base64url without padding into a buffer of exactly the signature's length; anything else is "no".</summary>
    private static bool TryFromBase64Url(string value, Span<byte> destination)
    {
        if (value.Length is 0 or > 64)
        {
            return false;
        }

        string padded = value.Replace('-', '+').Replace('_', '/');
        padded += (padded.Length % 4) switch
        {
            2 => "==",
            3 => "=",
            0 => string.Empty,
            _ => "!",
        };

        Span<byte> buffer = stackalloc byte[48];
        return Convert.TryFromBase64String(padded, buffer, out int written)
            && written == destination.Length
            && buffer[..written].TryCopyTo(destination);
    }
}

/// <summary>What came of checking a ticket: whose it is, or why it was not believed.</summary>
/// <param name="Bot">The bot that signed it; empty when the check failed.</param>
/// <param name="TelegramUserId">The account it was issued for; 0 when the check failed.</param>
/// <param name="Expires">When it stops being accepted.</param>
/// <param name="Reason">Why it was refused; null when it was not. For the log, never for the response.</param>
public sealed record LaunchTicketResult(string Bot, long TelegramUserId, DateTimeOffset Expires, string? Reason)
{
    public static LaunchTicketResult Ok(string bot, long telegramUserId, DateTimeOffset expires) =>
        new(bot, telegramUserId, expires, null);

    public static LaunchTicketResult Failed(string reason) =>
        new(string.Empty, 0, DateTimeOffset.MinValue, reason);

    public bool IsValid => Reason is null;
}
