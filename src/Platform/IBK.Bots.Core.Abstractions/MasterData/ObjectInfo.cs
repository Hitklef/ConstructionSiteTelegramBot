namespace IBK.Bots.Core.Abstractions.MasterData;

/// <summary>Status of a construction object (DB_SCHEMA §1.2 <c>core.objects.status</c>).</summary>
public static class ObjectStatuses
{
    /// <summary>In use: appears in pickers.</summary>
    public const string Active = "active";

    /// <summary>Finished or paused: stays in history and reports, disappears from pickers. Never deleted.</summary>
    public const string Archived = "archived";

    public static IReadOnlyList<string> All { get; } = [Active, Archived];

    public static bool IsKnown(string? status) => status is not null && All.Contains(status, StringComparer.Ordinal);
}

/// <summary>
/// One construction object as the hot path sees it (DB_SCHEMA §1.2 <c>core.objects</c>): the master list every module
/// keys its data by. Immutable snapshot from the master-data cache.
/// </summary>
/// <param name="Id">Primary key.</param>
/// <param name="Code">Short code an admin gave it (<c>SON</c>); unique, used in request numbers.</param>
/// <param name="Name">Full name shown to people.</param>
/// <param name="Status">active / archived.</param>
/// <param name="DriveFolderId">Google Drive folder of this object (part 12); <see langword="null"/> until then.</param>
/// <param name="ForemanIds">Users assigned to it (<c>core.user_objects</c>).</param>
public sealed record ObjectInfo(
    long Id,
    string Code,
    string Name,
    string Status,
    string? DriveFolderId,
    IReadOnlyList<long> ForemanIds)
{
    public bool IsActive => Status == ObjectStatuses.Active;
}
