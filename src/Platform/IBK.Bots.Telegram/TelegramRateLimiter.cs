using System.Diagnostics;

namespace IBK.Bots.Telegram;

/// <summary>
/// Telegram's own pacing and nothing else (plan/07 §5). Two rules, both Telegram's: no more than about thirty
/// messages a second across all chats, and when Telegram answers <c>429</c> with a <c>retry_after</c>, everything
/// waits that long — not just the call that was refused, because the limit belongs to the bot, not to the message.
/// Per-chat spacing and retries are the outbox's business, one layer up: this class only makes sure the platform
/// never asks Telegram for more than Telegram allows.
/// </summary>
internal sealed class TelegramRateLimiter : IDisposable
{
    /// <summary>Telegram's documented ceiling is thirty a second; the platform stays under it on purpose.</summary>
    public const int MessagesPerSecond = 25;

    private static readonly long TicksPerSecond = Stopwatch.Frequency;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Queue<long> _recent = new();
    private long _pausedUntil;

    /// <summary>Waits until one more call may be made, then counts it.</summary>
    public async Task WaitAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            while (true)
            {
                long now = Stopwatch.GetTimestamp();
                TimeSpan wait = NextSlot(now);
                if (wait <= TimeSpan.Zero)
                {
                    _recent.Enqueue(now);
                    return;
                }

                await Task.Delay(wait, cancellationToken);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Telegram asked the bot to stop for a while; every caller waits, not only the refused one.</summary>
    public void PauseFor(TimeSpan retryAfter)
    {
        if (retryAfter <= TimeSpan.Zero)
        {
            return;
        }

        long until = Stopwatch.GetTimestamp() + (long)(retryAfter.TotalSeconds * TicksPerSecond);
        long current = Interlocked.Read(ref _pausedUntil);
        while (until > current)
        {
            long previous = Interlocked.CompareExchange(ref _pausedUntil, until, current);
            if (previous == current)
            {
                return;
            }

            current = previous;
        }
    }

    /// <summary>How long the caller still has to wait: the pause, or the oldest of the last <see cref="MessagesPerSecond"/> calls.</summary>
    private TimeSpan NextSlot(long now)
    {
        long pausedUntil = Interlocked.Read(ref _pausedUntil);
        if (pausedUntil > now)
        {
            return Span(pausedUntil - now);
        }

        while (_recent.Count > 0 && now - _recent.Peek() >= TicksPerSecond)
        {
            _recent.Dequeue();
        }

        return _recent.Count < MessagesPerSecond ? TimeSpan.Zero : Span(TicksPerSecond - (now - _recent.Peek()));
    }

    private static TimeSpan Span(long ticks) =>
        TimeSpan.FromMilliseconds(Math.Max(1, ticks * 1000.0 / TicksPerSecond));

    public void Dispose() => _gate.Dispose();
}
