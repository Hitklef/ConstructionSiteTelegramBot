namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.roles</c> (DB_SCHEMA §1.2): roles as data, seeded from <see cref="Abstractions.MasterData.RoleCodes"/>.
/// An admin cannot invent one; <c>is_system</c> marks the rows the platform owns.
/// </summary>
public sealed class Role
{
    public required string Code { get; set; }

    public required string NameKey { get; set; }

    public bool IsSystem { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }
}
