namespace IBK.Bots.Core.Data.Entities;

/// <summary><c>core.user_objects</c> (DB_SCHEMA §1.2): which objects a person works on.</summary>
public sealed class UserObject
{
    public long UserId { get; set; }

    public long ObjectId { get; set; }

    public long? AssignedBy { get; set; }

    public DateTimeOffset AssignedAt { get; set; }

    public User? User { get; set; }

    public ConstructionObject? ConstructionObject { get; set; }
}
