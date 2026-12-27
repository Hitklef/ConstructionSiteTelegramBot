using System.Collections.Concurrent;
using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Core.Dispatch;

/// <summary>
/// Order within a chat, independence between chats (ARCHITECTURE §3, plan/07 §4). Every chat has a queue and at most
/// one task draining it, so the second message a foreman sends can never overtake the first; chats have nothing to do
/// with each other, so fifty foremen are served by fifty tasks at once. There is no worker pool here on purpose — the
/// thing a pool would be for, "not too many at once", is <see cref="HandlerLimits"/>, and mixing the two would tie
/// how many updates may run to how many chats happen to be busy.
/// The per-bot total is bounded: past <see cref="MaxPendingPerBot"/> the oldest waiting update is dropped, because
/// a queue that grows without limit turns a burst into an outage minutes after the burst is over.
/// </summary>
internal sealed class ChatQueues(
    Func<IncomingUpdate, CancellationToken, Task> run,
    Action<IncomingUpdate> onDropped)
{
    /// <summary>The bound of one bot's waiting work (SECURITY §4).</summary>
    public const int MaxPendingPerBot = 1000;

    private readonly ConcurrentDictionary<(string Bot, long Chat), Chat> _chats = [];
    private readonly ConcurrentDictionary<string, StrongBox> _pending = new(StringComparer.Ordinal);

    /// <summary>How many updates of this bot are waiting for their turn.</summary>
    public int Pending(string bot) => _pending.TryGetValue(bot, out StrongBox? count) ? count.Value : 0;

    /// <summary>Puts one update in its chat's queue and makes sure somebody is draining it.</summary>
    public void Enqueue(IncomingUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);

        (string, long) key = (update.Bot, update.ChatId);
        while (true)
        {
            Chat chat = _chats.GetOrAdd(key, static _ => new Chat());
            bool start;
            lock (chat.Gate)
            {
                // The drain removes an empty chat under the same lock; if it did so between the lookup and here,
                // this object is no longer the chat's queue and the update would be dropped silently. Try again.
                if (chat.Removed)
                {
                    continue;
                }

                chat.Pending.Enqueue(update);
                Increment(update.Bot, 1);
                start = !chat.Draining;
                chat.Draining = true;
            }

            // Outside the lock, always: the overflow check looks at other chats, and taking a second chat's lock
            // while holding this one is how two enqueuing threads would deadlock each other.
            DropOldestIfOver(update.Bot);
            if (start)
            {
                _ = Task.Run(() => DrainAsync(key, chat, cancellationToken), CancellationToken.None);
            }

            return;
        }
    }

    private async Task DrainAsync((string Bot, long Chat) key, Chat chat, CancellationToken cancellationToken)
    {
        while (true)
        {
            IncomingUpdate next;
            lock (chat.Gate)
            {
                if (chat.Pending.Count == 0 || cancellationToken.IsCancellationRequested)
                {
                    chat.Draining = false;
                    chat.Removed = true;
                    Increment(key.Bot, -chat.Pending.Count);
                    _chats.TryRemove(key, out _);
                    return;
                }

                next = chat.Pending.Dequeue();
                Increment(key.Bot, -1);
            }

            // The boundary already turns everything into an incident; this catch only makes sure that a failure
            // nobody foresaw stops one update rather than the whole chat.
            try
            {
                await run(next, cancellationToken);
            }
#pragma warning disable CA1031 // The drain is the last line: nothing above it may escape into the thread pool.
            catch (Exception)
#pragma warning restore CA1031
            {
                // Deliberately swallowed; UpdateBoundary has already recorded whatever went wrong.
            }
        }
    }

    /// <summary>Drops the oldest waiting update of this bot's longest queue, once the bot is over its bound.</summary>
    private void DropOldestIfOver(string bot)
    {
        if (Pending(bot) <= MaxPendingPerBot)
        {
            return;
        }

        KeyValuePair<(string Bot, long Chat), Chat> longest = default;
        int depth = 0;
        foreach (KeyValuePair<(string Bot, long Chat), Chat> entry in _chats)
        {
            if (entry.Key.Bot != bot)
            {
                continue;
            }

            int count = entry.Value.Count;
            if (count > depth)
            {
                depth = count;
                longest = entry;
            }
        }

        if (longest.Value is null || !longest.Value.TryDropOldest(out IncomingUpdate? dropped) || dropped is null)
        {
            return;
        }

        Increment(bot, -1);
        onDropped(dropped);
    }

    private void Increment(string bot, int by)
    {
        StrongBox count = _pending.GetOrAdd(bot, static _ => new StrongBox());
        Interlocked.Add(ref count.Value, by);
    }

    private sealed class Chat
    {
        public Lock Gate { get; } = new();

        public Queue<IncomingUpdate> Pending { get; } = new();

        public bool Draining { get; set; }

        /// <summary>Set by the drain when it takes the chat out of the registry; an enqueuer then starts again.</summary>
        public bool Removed { get; set; }

        public int Count
        {
            get
            {
                lock (Gate)
                {
                    return Pending.Count;
                }
            }
        }

        /// <summary>
        /// Drops the oldest waiting update. The one being handled is never touched: it has already been recorded as
        /// claimed, and dropping it would leave the person waiting for an answer that will never come.
        /// </summary>
        public bool TryDropOldest([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IncomingUpdate? dropped)
        {
            lock (Gate)
            {
                if (Pending.Count == 0)
                {
                    dropped = null;
                    return false;
                }

                dropped = Pending.Dequeue();
                return true;
            }
        }
    }

    private sealed class StrongBox
    {
        public int Value;
    }
}
