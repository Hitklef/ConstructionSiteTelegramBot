namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.settings</c> (DB_SCHEMA §1.3): the runtime tier an admin may change without a restart. The rows are seeded
/// from the catalogue in code (plan/05 §4) — the seeder only inserts what is missing, so an admin's value is never
/// overwritten by a deployment.
/// </summary>
public sealed class Setting
{
    public required string Key { get; set; }

    /// <summary>The platform-wide value, stored as text in the invariant culture.</summary>
    public string? Value { get; set; }

    /// <summary>bool / int / decimal / time / text / json.</summary>
    public required string ValueType { get; set; }

    /// <summary>The module this key belongs to; <see langword="null"/> for platform keys.</summary>
    public string? ModuleCode { get; set; }

    public required string DescriptionKey { get; set; }

    /// <summary>Whether per-object and per-user overrides are allowed at all.</summary>
    public bool IsScoped { get; set; }

    public long? UpdatedBy { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public ICollection<SettingOverride> Overrides { get; } = new List<SettingOverride>();
}
