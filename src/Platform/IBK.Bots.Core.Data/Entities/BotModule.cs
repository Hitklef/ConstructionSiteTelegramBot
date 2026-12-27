namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.bot_modules</c> (DB_SCHEMA §1.1): a module exposed by a bot, in menu order. Synchronised from the bot's
/// <c>Modules</c> list on every start — the one registry table whose rows are removed (by the seeder, under the owner role)
/// when configuration changes, so it carries no forbid-delete trigger.
/// </summary>
public sealed class BotModule
{
    public long BotId { get; set; }

    public required string ModuleCode { get; set; }

    /// <summary>Position in the bot's main menu (0-based, the order of the configured list).</summary>
    public int SortOrder { get; set; }

    /// <summary>Set by the database (<c>now()</c>) when the row is inserted.</summary>
    public DateTimeOffset CreatedAt { get; set; }

    public Bot? Bot { get; set; }

    public RegisteredModule? Module { get; set; }
}
