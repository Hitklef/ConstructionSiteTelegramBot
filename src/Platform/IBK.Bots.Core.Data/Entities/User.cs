namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.users</c> (DB_SCHEMA §1.2): one row per person for every module and bot. The identity is the phone number
/// (E.164, unique); the Telegram account is bound to it at the first <c>/start</c>. Rows are never deleted — a person
/// is deactivated (SECURITY §2).
/// </summary>
public sealed class User
{
    public long Id { get; set; }

    public required string FullName { get; set; }

    /// <summary>E.164, unique: the identity an admin enters and Telegram confirms.</summary>
    public string? Phone { get; set; }

    /// <summary>Telegram id, unique when set; <see langword="null"/> until the person shares their contact.</summary>
    public long? TgUserId { get; set; }

    public string? TgUsername { get; set; }

    /// <summary>uk / en / ru.</summary>
    public required string Lang { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Works on every object, later ones included, without a row in <c>user_objects</c> for each (owner's decision
    /// 2026-09-28): what lets an administrator act as a foreman or an estimator anywhere.
    /// </summary>
    public bool AllObjects { get; set; }

    /// <summary>When the bot noticed this person blocked it; cleared on the next <c>/start</c>.</summary>
    public DateTimeOffset? BotBlockedAt { get; set; }

    public long? CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? DeactivatedAt { get; set; }

    public long? DeactivatedBy { get; set; }

    public ICollection<UserRole> Roles { get; } = new List<UserRole>();

    public ICollection<UserObject> Objects { get; } = new List<UserObject>();
}
