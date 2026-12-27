using System.Collections.Concurrent;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Core.Dispatch;

/// <summary>What one bot's polling looks like from the outside.</summary>
/// <param name="Bot">The instance name.</param>
/// <param name="HasPolled">Whether Telegram has ever answered this bot — the token works.</param>
/// <param name="LastPollAt">When Telegram last answered.</param>
/// <param name="Restarts">How many times the loop has been restarted since the process started.</param>
/// <param name="LastError">Why it was restarted the last time.</param>
public sealed record BotStatus(string Bot, bool HasPolled, DateTimeOffset? LastPollAt, int Restarts, string? LastError);

/// <summary>
/// Whether the bots are actually talking to Telegram (plan/07 §4). It is a readiness probe, and that is the useful
/// part: a container whose token is wrong, or that cannot reach Telegram at all, answers <c>/readyz</c> with 503 and
/// says which bot and why — so an orchestrator does not send it traffic and a person does not have to read logs to
/// find out that the bot has been silent since the last deployment.
/// </summary>
public sealed class BotHealth(ITelegramTransports transports, IClock clock) : IReadinessProbe
{
    private readonly ConcurrentDictionary<string, State> _bots = new(StringComparer.Ordinal);

    public string Name => "telegram";

    /// <summary>Telegram answered this bot. The first one opens the readiness gate for it.</summary>
    public void Polled(string bot)
    {
        State state = _bots.GetOrAdd(bot, static _ => new State());
        state.LastPollAt = clock.UtcNow;
        state.HasPolled = true;
        state.LastError = null;
    }

    /// <summary>The loop died; the supervisor will restart it after a wait.</summary>
    public void Failed(string bot, string reason)
    {
        State state = _bots.GetOrAdd(bot, static _ => new State());
        state.LastError = reason;
        state.Restarts++;
    }

    /// <summary>Whether this bot has ever polled successfully — what the first incident distinguishes.</summary>
    public bool HasPolled(string bot) => _bots.TryGetValue(bot, out State? state) && state.HasPolled;

    /// <summary>How many times this bot's loop has been restarted.</summary>
    public int Restarts(string bot) => _bots.TryGetValue(bot, out State? state) ? state.Restarts : 0;

    public IReadOnlyList<BotStatus> Snapshot() =>
    [
        .. transports.Names.Select(bot =>
        {
            State? state = _bots.GetValueOrDefault(bot);
            return new BotStatus(bot, state?.HasPolled ?? false, state?.LastPollAt, state?.Restarts ?? 0, state?.LastError);
        }),
    ];

    /// <summary>
    /// <c>/readyz</c> is 200 only once every configured bot has had one answer from Telegram (plan/07 §4). A process
    /// with no bots at all — a migration-only run, a test — is ready, because there is nothing to wait for.
    /// </summary>
    public ValueTask<string?> CheckAsync(CancellationToken cancellationToken)
    {
        foreach (string bot in transports.Names)
        {
            if (!HasPolled(bot))
            {
                string reason = _bots.GetValueOrDefault(bot)?.LastError is { } error
                    ? $"the bot \"{bot}\" cannot reach Telegram ({error})"
                    : $"the bot \"{bot}\" has not polled yet";
                return ValueTask.FromResult<string?>(reason);
            }
        }

        return ValueTask.FromResult<string?>(null);
    }

    private sealed class State
    {
        public bool HasPolled;

        public DateTimeOffset? LastPollAt;

        public int Restarts;

        public string? LastError;
    }
}
