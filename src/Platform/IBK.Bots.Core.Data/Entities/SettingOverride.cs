namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.setting_overrides</c> (DB_SCHEMA §1.3): one value of one key for one object or one person. Resolution is
/// user → object → global. Rows are never deleted: dropping an override deactivates it, so the trail stays.
/// </summary>
public sealed class SettingOverride
{
    public long Id { get; set; }

    public required string Key { get; set; }

    /// <summary>object / user.</summary>
    public required string ScopeType { get; set; }

    public long ScopeId { get; set; }

    public string? Value { get; set; }

    /// <summary>False = back to the inherited value; the row stays for the trail.</summary>
    public bool IsActive { get; set; } = true;

    public long? UpdatedBy { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public Setting? Setting { get; set; }
}
