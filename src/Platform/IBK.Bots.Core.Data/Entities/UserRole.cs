namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.user_roles</c> (DB_SCHEMA §1.2): the roles one person holds — several, set from the admin panel since
/// 2026-09-28. A role taken away is not deleted (the table forbids it, SECURITY §2): its row gets <see cref="RevokedAt"/>
/// and the administrator who did it, and a role given back clears them again.
/// </summary>
public sealed class UserRole
{
    public long UserId { get; set; }

    public required string RoleCode { get; set; }

    public long? GrantedBy { get; set; }

    public DateTimeOffset GrantedAt { get; set; }

    /// <summary>When the role was taken away; <see langword="null"/> while the person holds it.</summary>
    public DateTimeOffset? RevokedAt { get; set; }

    public long? RevokedBy { get; set; }

    public User? User { get; set; }

    public Role? Role { get; set; }
}
