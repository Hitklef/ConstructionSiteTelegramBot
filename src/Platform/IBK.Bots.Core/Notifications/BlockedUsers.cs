using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data.Dispatch;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Notifications;

/// <summary>
/// Somebody who blocked the bot and has come back (NOTIFICATIONS §6). Telegram tells us they blocked us only when we
/// try to write to them, so the flag is set by the outbox worker and can only be cleared by the person themselves —
/// and the one thing they always do on returning is press Start.
/// <para>
/// What was queued while they were away is offered again, but only the recent past: a status from three weeks ago is
/// not news, it is confusion. Anything older stays as it is, which is also the honest record of what they missed.
/// </para>
/// </summary>
public sealed partial class BlockedUsers(
    IUserAdministration people,
    NotificationStore store,
    IClock clock,
    ILogger<BlockedUsers> logger)
{
    /// <summary>How far back a missed message is still worth delivering.</summary>
    public static readonly TimeSpan WorthRedelivering = TimeSpan.FromDays(3);

    /// <summary>
    /// Called on every <c>/start</c>. Does nothing at all for the overwhelming majority of presses, which is why it
    /// checks the flag the caller already has rather than asking the database.
    /// </summary>
    public async Task WelcomeBackAsync(UserInfo person, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(person);

        if (person.BotBlockedAt is null)
        {
            return;
        }

        DateTimeOffset now = clock.UtcNow;
        await people.SetBotBlockedAsync(person.Id, blocked: false, cancellationToken);
        int released = await store.ReleaseBlockedAsync(person.Id, now - WorthRedelivering, now, cancellationToken);
        LogReturned(logger, person.Id, released);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} unblocked the bot; {Released} missed message(s) queued again")]
    private static partial void LogReturned(ILogger logger, long userId, int released);
}
