namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.tg_updates</c> (DB_SCHEMA §1.4): the proof that an update was seen. The row is written before anything is
/// done with the update, and its primary key is the update's own id — so a redelivery after a restart, a network blip
/// or a second process cannot make the same photo become two expenses. It doubles as the trace of what the platform
/// did with it: when it finished, how long it took, and which incident it ended in.
/// Purge-only: kept for <c>tg_updates.retention_days</c> (7) and then deleted, never edited by a person.
/// </summary>
public sealed class TelegramUpdate
{
    /// <summary><c>core.bots.id</c> — the same update id from two bots is two different updates.</summary>
    public long BotId { get; set; }

    /// <summary>Telegram's own update id.</summary>
    public long UpdateId { get; set; }

    public DateTimeOffset ReceivedAt { get; set; }

    public long ChatId { get; set; }

    public long? TgUserId { get; set; }

    /// <summary>What it was — <c>text</c>, <c>photo</c>, <c>callback</c> … (the platform's own <c>IncomingKind</c>).</summary>
    public required string Kind { get; set; }

    /// <summary>When the handler finished; <see langword="null"/> while it is running or if the process died first.</summary>
    public DateTimeOffset? HandledAt { get; set; }

    public int? DurationMs { get; set; }

    /// <summary>The event code it ended in, when it did not end well.</summary>
    public string? ErrorCode { get; set; }

    /// <summary>The id everything logged while handling this update carries.</summary>
    public Guid? CorrelationId { get; set; }
}
