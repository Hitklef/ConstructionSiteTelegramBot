namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.dialog_drafts</c> (DB_SCHEMA §1.4): what one chat is in the middle of. One row per chat, never one per
/// person — a foreman with two devices is still one conversation, and the chat is what Telegram gives us.
/// The row exists only while something is unfinished: it is written when a flow starts, replaced on every step, and
/// deleted when the flow finishes, when the person goes back to the menu, or when it expires. That is why this is one
/// of the few tables the application may delete from (<c>CoreDbContext.DeletableTables</c>): a draft is not a record
/// of anything, it is the middle of a sentence.
/// </summary>
public sealed class DialogDraft
{
    public long BotId { get; set; }

    public long ChatId { get; set; }

    /// <summary>Who it belongs to; <see langword="null"/> while the person is still being onboarded.</summary>
    public long? UserId { get; set; }

    /// <summary><c>core</c> for onboarding and the main menu, otherwise the module of the flow.</summary>
    public required string ModuleCode { get; set; }

    public required string FlowCode { get; set; }

    public required string StepCode { get; set; }

    /// <summary>The flow's own values as JSON (<c>FlowDraft</c>); ids and short strings, never binaries.</summary>
    public required string Draft { get; set; }

    /// <summary>The step codes behind this one, oldest first — what <c>◀️ Назад</c> walks back through.</summary>
    public required string Stack { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>When the idle sweeper should discard it; moved forward on every step.</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>
    /// A question the module asked that has priority over navigation until it is answered, as JSON: the text, the
    /// step to return to, and whether its reminder has already been sent.
    /// </summary>
    public string? PendingQuestion { get; set; }

    /// <summary>The message the current screen was sent as, so a card can be edited rather than repeated.</summary>
    public int? ScreenMessageId { get; set; }
}
