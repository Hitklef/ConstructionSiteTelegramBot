namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.invites</c> (DB_SCHEMA §1.2): a single-use join invitation issued by an administrator (plan/18 §4). The
/// row is never deleted — a spent code keeps its <see cref="UsedAt"/>, because "who invited this person and when did
/// they join" is the one question a card about a foreman is always asked.
/// </summary>
public sealed class InviteRow
{
    public long Id { get; set; }

    /// <summary>What travels in <c>t.me/&lt;bot&gt;?start=inv_&lt;code&gt;</c>; unique, and unguessable.</summary>
    public string Code { get; set; } = string.Empty;

    public long UserId { get; set; }

    /// <summary>The administrator who issued it; null when the platform did (a seeded first admin).</summary>
    public long? CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>When it was spent; null while it is still open.</summary>
    public DateTimeOffset? UsedAt { get; set; }

    public User? User { get; set; }
}
