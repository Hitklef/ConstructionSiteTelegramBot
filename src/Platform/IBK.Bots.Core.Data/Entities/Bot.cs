namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.bots</c> (DB_SCHEMA §1.1): one row per configured bot instance (<c>Bots:Instances:&lt;name&gt;</c>), upserted from
/// configuration on every start. A bot removed from configuration keeps its row with <see cref="IsEnabled"/> = false.
/// </summary>
public sealed class Bot
{
    public long Id { get; set; }

    /// <summary>The instance name from configuration (<c>main</c>); unique.</summary>
    public required string Code { get; set; }

    /// <summary>Display name; the instance name until the bot's Telegram username is known (part 07).</summary>
    public required string Name { get; set; }

    /// <summary>Telegram's numeric bot id — the part of the token before the colon; <see langword="null"/> without a token.</summary>
    public long? TgBotId { get; set; }

    public bool IsEnabled { get; set; } = true;

    /// <summary>Set by the database (<c>now()</c>) when the row is inserted.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Which modules this bot exposes (<c>core.bot_modules</c>), in menu order.</summary>
    public ICollection<BotModule> Modules { get; } = new List<BotModule>();
}
