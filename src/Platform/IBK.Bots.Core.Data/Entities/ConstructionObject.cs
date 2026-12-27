namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.objects</c> (DB_SCHEMA §1.2): the master list of construction sites every module keys its data by.
/// Named <c>ConstructionObject</c> because <c>Object</c> is the root of the type system (AGENT_GUIDE §4 2026-09-17).
/// Archived instead of deleted; <c>request_seq</c> hands out the request numbers of part 16.
/// </summary>
public sealed class ConstructionObject
{
    public long Id { get; set; }

    /// <summary>Short unique code an admin gave it (<c>SON</c>); appears in request numbers.</summary>
    public required string Code { get; set; }

    public required string Name { get; set; }

    /// <summary>active / archived.</summary>
    public required string Status { get; set; }

    public string? DriveFolderId { get; set; }

    /// <summary>Per-module technical data (Drive sub-folder ids, …) as JSON; <see langword="null"/> when unused.</summary>
    public string? State { get; set; }

    /// <summary>Last request number handed out for this object (part 16).</summary>
    public int RequestSeq { get; set; }

    public long? CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ArchivedAt { get; set; }

    public long? ArchivedBy { get; set; }

    public ICollection<UserObject> Foremen { get; } = new List<UserObject>();
}
