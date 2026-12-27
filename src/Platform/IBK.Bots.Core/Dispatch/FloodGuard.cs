using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Core.Dispatch;

/// <summary>What the dispatcher should do with an update the flood guard has looked at.</summary>
/// <param name="Allowed">Whether it may be handled at all.</param>
/// <param name="Notify">Whether to tell the person they are too fast — at most once a minute, so the notice itself is not a flood.</param>
/// <param name="Abuse">Whether this has been going on for three minutes and somebody should look (plan/07 §4).</param>
public sealed record FloodDecision(bool Allowed, bool Notify = false, bool Abuse = false)
{
    public static FloodDecision Allow { get; } = new(true);
}

/// <summary>
/// No single person may cost the bot its ability to serve everybody else (SECURITY §4). Two sliding windows per
/// Telegram account — twenty updates in ten seconds, five photos in a minute — and an update over either of them is
/// dropped, not queued: queueing it would move the cost from the guard to the dispatcher, which is precisely what
/// the guard exists to prevent. The person is told once a minute; three minutes of it in a row is reported as
/// possible abuse, because at that point it is no longer a slip of the thumb.
/// The limits are settings, so part 24 can tune them against real traffic without a deployment.
/// </summary>
public sealed class FloodGuard(ISettings settings, IClock clock)
{
    public const string UpdatesKey = "flood.updates_per_10s";

    public const string PhotosKey = "flood.photos_per_minute";

    /// <summary>The window of the update limit.</summary>
    public static readonly TimeSpan UpdateWindow = TimeSpan.FromSeconds(10);

    /// <summary>The window of the photo limit.</summary>
    public static readonly TimeSpan PhotoWindow = TimeSpan.FromMinutes(1);

    /// <summary>How often a person who is over the limit is told about it.</summary>
    public static readonly TimeSpan NoticeInterval = TimeSpan.FromMinutes(1);

    /// <summary>Minutes of continuous flooding before it is reported as possible abuse.</summary>
    public const int AbuseMinutes = 3;

    /// <summary>A person with nothing on record for this long is forgotten, so the guard does not grow for ever.</summary>
    public static readonly TimeSpan Idle = TimeSpan.FromMinutes(5);

    private readonly Dictionary<long, Sender> _senders = [];
    private readonly Lock _gate = new();

    /// <summary>How many accounts the guard is currently watching.</summary>
    public int Watching
    {
        get
        {
            lock (_gate)
            {
                return _senders.Count;
            }
        }
    }

    /// <summary>Counts one update and says what to do with it.</summary>
    public FloodDecision Check(IncomingUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);

        DateTimeOffset now = clock.UtcNow;
        int updateLimit = Math.Max(1, settings.Resolve<int>(UpdatesKey));
        int photoLimit = Math.Max(1, settings.Resolve<int>(PhotosKey));
        bool isPhoto = update.Kind == IncomingKind.Photo;

        lock (_gate)
        {
            if (!_senders.TryGetValue(update.TelegramUserId, out Sender? sender))
            {
                sender = new Sender();
                _senders[update.TelegramUserId] = sender;
            }

            sender.LastSeen = now;
            bool overUpdates = !sender.Updates.Admit(now, UpdateWindow, updateLimit);
            bool overPhotos = isPhoto && !sender.Photos.Admit(now, PhotoWindow, photoLimit);
            if (!overUpdates && !overPhotos)
            {
                return FloodDecision.Allow;
            }

            bool notify = sender.LastNotice is not { } last || now - last >= NoticeInterval;
            if (notify)
            {
                sender.LastNotice = now;
            }

            return new FloodDecision(false, notify, Abuse: sender.CountMinute(now));
        }
    }

    /// <summary>Forgets the accounts that have been quiet; called by the dispatcher's own minute tick.</summary>
    public void Sweep()
    {
        DateTimeOffset now = clock.UtcNow;
        lock (_gate)
        {
            foreach (long telegramUserId in _senders.Where(entry => now - entry.Value.LastSeen > Idle).Select(static entry => entry.Key).ToList())
            {
                _senders.Remove(telegramUserId);
            }
        }
    }

    /// <summary>One account's history — kept only while it is sending.</summary>
    private sealed class Sender
    {
        public Window Updates { get; } = new();

        public Window Photos { get; } = new();

        public DateTimeOffset LastSeen { get; set; }

        public DateTimeOffset? LastNotice { get; set; }

        private long _lastOffendingMinute = long.MinValue;

        private int _consecutiveMinutes;

        /// <summary>
        /// Whether this is the third minute in a row with a refusal in it. Counting minutes rather than updates keeps
        /// the signal honest: twenty updates in one burst are a slip, three minutes of bursts are a pattern.
        /// </summary>
        public bool CountMinute(DateTimeOffset now)
        {
            long minute = now.ToUnixTimeSeconds() / 60;
            if (minute == _lastOffendingMinute)
            {
                return false;
            }

            _consecutiveMinutes = minute == _lastOffendingMinute + 1 ? _consecutiveMinutes + 1 : 1;
            _lastOffendingMinute = minute;
            if (_consecutiveMinutes < AbuseMinutes)
            {
                return false;
            }

            // Report once per run of minutes, not once per minute of a long one.
            _consecutiveMinutes = 0;
            return true;
        }
    }

    /// <summary>A sliding window of at most <c>limit</c> timestamps; admitting is what counts an event.</summary>
    private sealed class Window
    {
        private readonly Queue<DateTimeOffset> _events = new();

        public bool Admit(DateTimeOffset now, TimeSpan window, int limit)
        {
            while (_events.Count > 0 && now - _events.Peek() >= window)
            {
                _events.Dequeue();
            }

            if (_events.Count >= limit)
            {
                return false;
            }

            _events.Enqueue(now);
            return true;
        }
    }
}
