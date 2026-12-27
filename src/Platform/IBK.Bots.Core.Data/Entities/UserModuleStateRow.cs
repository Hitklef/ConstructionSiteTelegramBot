namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.user_module_state</c> (DB_SCHEMA §1.2): the last object a person used in a module — offered as the first
/// button so a foreman taps once — plus small per-user module preferences as JSON (the last report parameters use
/// module <c>core</c>).
/// </summary>
public sealed class UserModuleStateRow
{
    public long UserId { get; set; }

    public required string ModuleCode { get; set; }

    public long? LastObjectId { get; set; }

    public DateTimeOffset? LastUsedAt { get; set; }

    public string? State { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public User? User { get; set; }

    public RegisteredModule? Module { get; set; }

    public ConstructionObject? LastObject { get; set; }
}
