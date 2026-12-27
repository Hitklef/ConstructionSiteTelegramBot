using Telegram.Bot.Exceptions;

namespace IBK.Bots.Telegram;

/// <summary>
/// The few Telegram failures the platform above this project has to tell apart, without that platform taking a
/// dependency on the client library's exception types (ARCHITECTURE §3: the transport is the only place that knows
/// what Telegram is).
/// </summary>
public static class TelegramErrors
{
    private const int Conflict = 409;

    /// <summary>
    /// Two processes are polling the same token (plan/21 §8). It is the one polling failure that never fixes itself
    /// by waiting, because the other poller is not going to stop on its own — and it is exactly what a cutover does
    /// when the old container is still running. Telling it apart from an ordinary stumble is the difference between
    /// a yellow line nobody reads and a red one that names the problem.
    /// </summary>
    public static bool IsConflict(Exception? exception) =>
        exception is ApiRequestException { ErrorCode: Conflict };
}
