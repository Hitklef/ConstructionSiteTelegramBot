using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Telegram;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Core.MiniApp;

/// <summary>
/// Puts a <see cref="LaunchTicket"/> on every bottom-keyboard button that opens the Mini App, for the person the
/// keyboard is going to (plan/20 §4 revision 2026-10-06). Telegram gives a page opened from such a button no init
/// data, so without the ticket the page has no way to know who opened it, and every one of the panel's lists and
/// forms answered «Відкрийте цю сторінку з Telegram» on the owner's first try.
/// <para>
/// It is done where a screen becomes a message for one chat — the engine's send — rather than where a step builds
/// the button: a step does not know which bot is sending, and nothing a module writes should have to remember to sign
/// its links. Inline <c>web_app</c> buttons get init data from Telegram and are left as they are.
/// </para>
/// </summary>
public sealed class MiniAppTickets(IBotInstanceCatalog bots, IOptionsMonitor<MiniAppOptions> options, IClock clock)
{
    /// <summary>How long a ticket is accepted: the same as Telegram's own init data here.</summary>
    public TimeSpan Lifetime => TimeSpan.FromHours(Math.Clamp(options.CurrentValue.InitDataMaxAgeHours, 1, 24 * 7));

    /// <summary>
    /// The keyboard with a ticket on each of its Mini App addresses, for <paramref name="telegramUserId"/> of
    /// <paramref name="bot"/> — the chat of a private conversation is the person's account. Unchanged when it opens
    /// nothing, or when the bot has no token to sign with (then there is nothing the door could check either).
    /// </summary>
    public ReplyKeyboard? Stamp(ReplyKeyboard? keyboard, string bot, long telegramUserId)
    {
        if (keyboard is null || keyboard.WebApps.Count == 0 || Issue(bot, telegramUserId) is not { } ticket)
        {
            return keyboard;
        }

        Dictionary<string, string> stamped = new(StringComparer.Ordinal);
        foreach ((string caption, string url) in keyboard.WebApps)
        {
            stamped[caption] = LaunchTicket.AppendTo(url, ticket);
        }

        return keyboard with { WebApps = stamped };
    }

    /// <summary>
    /// A ticket for <paramref name="telegramUserId"/> of <paramref name="bot"/>, good for <see cref="Lifetime"/>; null
    /// when the bot is not this process's or has no token to sign with. The shell signs a download address with it
    /// (2026-10-15), because Telegram's client fetches a file without the page's header.
    /// </summary>
    public string? Issue(string bot, long telegramUserId)
    {
        if (telegramUserId <= 0 || !bots.Names.Contains(bot, StringComparer.Ordinal))
        {
            return null;
        }

        string token = bots.Resolve(bot).Token;
        return token.Length == 0 ? null : LaunchTicket.Issue(bot, token, telegramUserId, LaunchTicket.ExpiresAt(clock.UtcNow, Lifetime));
    }
}
