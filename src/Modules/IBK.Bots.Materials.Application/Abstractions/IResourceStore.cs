using IBK.Bots.Materials.Domain;

namespace IBK.Bots.Materials.Application.Abstractions;

/// <summary>One version of an object's resource sheet (DB_SCHEMA §4 <c>resource_versions</c>).</summary>
/// <param name="Id">Its id.</param>
/// <param name="ObjectId">Whose sheet it is.</param>
/// <param name="VersionNo">1 for the first import, 2 for the next, and so on — never reused.</param>
/// <param name="IsCurrent">Whether requests resolve against it; exactly one version of an object is.</param>
/// <param name="LoadedBy">Who uploaded it.</param>
/// <param name="LoadedAt">When.</param>
/// <param name="SourceFileId">The <c>core.files</c> row of the uploaded workbook, when there was one.</param>
/// <param name="Note">What the reader made of the file, for the record.</param>
/// <param name="Positions">How many positions it holds.</param>
public sealed record ResourceVersion(
    long Id,
    long ObjectId,
    int VersionNo,
    bool IsCurrent,
    long? LoadedBy,
    DateTimeOffset LoadedAt,
    long? SourceFileId,
    string? Note,
    int Positions);

/// <summary>A position of a resource sheet as it is stored (DB_SCHEMA §4 <c>resource_items</c>).</summary>
/// <param name="Id">Its id; a request item points at this, so an old request keeps meaning what it meant.</param>
/// <param name="VersionId">Which version it belongs to.</param>
/// <param name="ObjectId">Whose sheet.</param>
/// <param name="PosNo">The number a foreman types.</param>
/// <param name="Name">What it is, as the estimate wrote it.</param>
/// <param name="Unit">Its unit.</param>
/// <param name="QtyPlan">How much the estimate plans for.</param>
/// <param name="PricePlanKop">The planned unit price in kopecks; zero when the estimate has no prices.</param>
public sealed record ResourceItem(
    long Id,
    long VersionId,
    long ObjectId,
    string PosNo,
    string Name,
    string Unit,
    decimal QtyPlan,
    long PricePlanKop)
{
    /// <summary>When the estimator added it by hand (plan/15 §14); null for a position the file brought.</summary>
    public DateTimeOffset? AddedAt { get; init; }

    /// <summary>When the estimator said it had run out — ⛔ on a foreman's line, still a position of the sheet.</summary>
    public DateTimeOffset? ExhaustedAt { get; init; }

    /// <summary>
    /// When the estimator struck it off (plan/15 §14): a foreman no longer finds it by its number, the number is free
    /// for a new material, and what was asked for under it stays in the reports as its own row.
    /// </summary>
    public DateTimeOffset? RemovedAt { get; init; }

    public bool IsExhausted => ExhaustedAt is not null;

    public bool IsRemoved => RemovedAt is not null;
}

/// <summary>What the estimator did to one position of the sheet by hand (plan/15 §14).</summary>
public enum SheetEditKind
{
    /// <summary>🗑 struck off the sheet; the number is free again.</summary>
    Removed,

    /// <summary>⛔ there is no more of it; a request for it goes through flagged.</summary>
    Exhausted,

    /// <summary>↩️ back as it was — a removal or an exhaustion undone.</summary>
    Restored,

    /// <summary>➕ a new position written under a free number.</summary>
    Added,
}

/// <summary>Why a hand edit of the sheet was refused.</summary>
public enum SheetEditRefusal
{
    /// <summary>The position is not on the current sheet — struck off or gone with a new version.</summary>
    Gone,

    /// <summary>Another position already carries the number on the current sheet.</summary>
    NumberTaken,

    /// <summary>The object has no sheet at all yet.</summary>
    NoSheet,

    /// <summary>The position is already in the state asked for.</summary>
    Unchanged,
}

/// <summary>The outcome of a hand edit: the position as it now is, or why nothing was done.</summary>
public sealed record SheetEdit(ResourceItem? Item, SheetEditRefusal? Refusal)
{
    public bool IsDone => Item is not null && Refusal is null;

    public static SheetEdit Done(ResourceItem item) => new(item, null);

    public static SheetEdit Refused(SheetEditRefusal why) => new(null, why);
}

/// <summary>How much of a position is still free to ask for (view <c>v_resource_balance</c>).</summary>
/// <param name="ResourceItemId">The position.</param>
/// <param name="QtyPlan">What the estimate plans.</param>
/// <param name="QtyRequested">What standing requests have already asked for.</param>
public sealed record ResourceBalance(long ResourceItemId, decimal QtyPlan, decimal QtyRequested)
{
    /// <summary>What is left before a request goes over plan; never below zero on the screen.</summary>
    public decimal QtyLeft => Math.Max(0, QtyPlan - QtyRequested);
}

/// <summary>
/// What changed between the version that was current and the one just imported (plan/15 §4). It is the whole point
/// of keeping versions: whoever uploads a corrected estimate is told what they have just done to the site.
/// </summary>
/// <param name="Added">Positions the new sheet has and the old one did not.</param>
/// <param name="Changed">Positions whose name, unit or planned quantity moved, as «pos: before → after».</param>
/// <param name="Vanished">Positions the old sheet had and the new one does not.</param>
/// <param name="IsFirst">There was no version before this one, so there was nothing to compare it with.</param>
public sealed record SheetDiff(
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Changed,
    IReadOnlyList<string> Vanished,
    bool IsFirst = false)
{
    /// <summary>The first sheet of an object.</summary>
    public static SheetDiff First { get; } = new([], [], [], IsFirst: true);

    /// <summary>
    /// A new version that changed nothing — the same file sent twice, most often. It is not "the first one": until
    /// 2026-09-28 an empty difference was read as a first import, and the second upload of the same estimate told
    /// the office there had been nothing to compare it with.
    /// </summary>
    public bool IsSame => !IsFirst && Total == 0;

    public int Total => Added.Count + Changed.Count + Vanished.Count;
}

/// <summary>An import that has happened: the new version and what it changed.</summary>
public sealed record SheetImport(ResourceVersion Version, SheetDiff Diff, int Skipped, int Duplicates);

/// <summary>
/// The resource sheet of an object, stored (plan/15 §5). Versions are immutable: importing a corrected estimate
/// writes a new one and leaves the old where it is, so a request made last month still points at the position it
/// was made against.
/// </summary>
public interface IResourceStore
{
    /// <summary>Writes a new current version in one transaction and answers with what changed.</summary>
    Task<SheetImport> ImportAsync(
        long objectId,
        IReadOnlyList<SheetPosition> positions,
        long? loadedBy,
        long? sourceFileId,
        string? note,
        int skipped,
        int duplicates,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    /// <summary>The version requests resolve against, or <see langword="null"/> when nothing was ever imported.</summary>
    Task<ResourceVersion?> CurrentAsync(long objectId, CancellationToken cancellationToken = default);

    /// <summary>Every position of the current version that is still on the sheet, in the order of the estimate.</summary>
    Task<IReadOnlyList<ResourceItem>> PositionsAsync(long objectId, CancellationToken cancellationToken = default);

    /// <summary>The same, with the positions struck off by hand when <paramref name="includeRemoved"/> asks for them.</summary>
    Task<IReadOnlyList<ResourceItem>> PositionsAsync(long objectId, bool includeRemoved, CancellationToken cancellationToken = default);

    /// <summary>One position of the current version by its id, struck off or not; null when it is not on that version.</summary>
    Task<ResourceItem?> FindByIdAsync(long objectId, long itemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Strikes a position off (plan/15 §14). The mark goes onto every row of the object that carries the same number
    /// and unit, in every version — «this material, as it existed until now» — so neither the balance nor the report
    /// adds what was asked for under it to whatever is written under the number next. The open requests on it are
    /// left alone.
    /// </summary>
    Task<SheetEdit> RemoveAsync(long objectId, long itemId, long by, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>Marks a position as run out: it stays on the sheet, and a request for it is flagged ⛔.</summary>
    Task<SheetEdit> ExhaustAsync(long objectId, long itemId, long by, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>
    /// Undoes a removal or an exhaustion. A removal is undone only while nothing else has taken the number on the
    /// current sheet; the mark leaves every row the removal marked.
    /// </summary>
    Task<SheetEdit> RestoreAsync(long objectId, long itemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes a new position into the current version under a number no live position has (plan/15 §14) — the way
    /// the estimator puts a new material where a struck-off one was.
    /// </summary>
    Task<SheetEdit> AddAsync(long objectId, SheetPosition position, long by, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>The positions a foreman named, by their numbers; the ones that do not exist are simply absent.</summary>
    Task<IReadOnlyDictionary<string, ResourceItem>> FindAsync(
        long objectId,
        IReadOnlyCollection<string> posNumbers,
        CancellationToken cancellationToken = default);

    /// <summary>What is left of each position of the current version, by position id.</summary>
    Task<IReadOnlyDictionary<long, ResourceBalance>> BalancesAsync(
        long objectId,
        CancellationToken cancellationToken = default);
}
