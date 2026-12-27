using System.Collections.Concurrent;
using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Core.Dispatch;

/// <summary>
/// Telegram has no such thing as "an album": it sends one update per photo and leaves it to the receiver to notice
/// that they share a <c>media_group_id</c>. A foreman who sends four photos of one receipt means one receipt, so the
/// platform waits a moment and hands the handler one update with four photos (plan/07 §4).
/// The window runs from the <b>first</b> photo of the group, not from the last: album updates arrive within a few
/// hundred milliseconds of each other, and a window that restarted with every photo could be held open for as long as
/// somebody kept sending.
/// </summary>
internal sealed class MediaGroupCollector(TimeSpan window, Func<IncomingUpdate, CancellationToken, Task> deliver)
{
    /// <summary>Long enough for Telegram to finish sending an album, short enough that nobody notices (plan/07 §8).</summary>
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMilliseconds(1500);

    private readonly ConcurrentDictionary<(string Bot, string Group), Album> _albums = [];

    /// <summary>How many albums are currently being collected.</summary>
    public int Collecting => _albums.Count;

    /// <summary>
    /// <see langword="true"/> when the update was taken into an album and will be delivered later; <see langword="false"/>
    /// when it is not part of one and the caller should carry on with it now.
    /// </summary>
    public bool Offer(IncomingUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (update.MediaGroupId is not { Length: > 0 } group || update.Photos.Count == 0)
        {
            return false;
        }

        (string, string) key = (update.Bot, group);
        while (true)
        {
            Album album = _albums.GetOrAdd(key, static _ => new Album());
            lock (album.Gate)
            {
                if (album.Closed)
                {
                    continue;
                }

                album.Parts.Add(update);
                if (album.Parts.Count > 1)
                {
                    return true;
                }
            }

            _ = Task.Run(() => FlushAsync(key, album, cancellationToken), CancellationToken.None);
            return true;
        }
    }

    private async Task FlushAsync((string Bot, string Group) key, Album album, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(window, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Shutting down: the album's photos stay claimed in tg_updates and are not delivered, which is the same
            // outcome as the process dying one update earlier.
        }

        IncomingUpdate merged;
        lock (album.Gate)
        {
            album.Closed = true;
            _albums.TryRemove(key, out _);
            merged = Merge(album.Parts);
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            await deliver(merged, cancellationToken);
        }
    }

    /// <summary>
    /// The album as one update: the first part, because it carries the caption and is the message to reply to, with
    /// every photo of the group in the order they were sent.
    /// </summary>
    private static IncomingUpdate Merge(List<IncomingUpdate> parts)
    {
        parts.Sort(static (left, right) => left.UpdateId.CompareTo(right.UpdateId));
        IncomingUpdate first = parts[0];
        if (parts.Count == 1)
        {
            return first;
        }

        return first with
        {
            Photos = [.. parts.SelectMany(static part => part.Photos)],
            Text = parts.Select(static part => part.Text).FirstOrDefault(static text => !string.IsNullOrWhiteSpace(text)),
            AlbumUpdateIds = [.. parts.Select(static part => part.UpdateId)],
        };
    }

    private sealed class Album
    {
        public Lock Gate { get; } = new();

        public List<IncomingUpdate> Parts { get; } = [];

        public bool Closed { get; set; }
    }
}
