using IBK.Bots.Materials.Domain;

namespace IBK.Bots.Materials.Application.Abstractions;

/// <summary>
/// One act of completed work, as uploaded (DB_SCHEMA §4 <c>materials.acts</c>, plan/15 §13). An act is the one
/// document that takes material <em>off</em> a site: what the report calls «заактовано» is the sum of these, and the
/// remainder on site is what arrived minus what the acts closed.
/// </summary>
/// <param name="Id">Its id.</param>
/// <param name="ObjectId">Whose site.</param>
/// <param name="ActNo">The act's number as the estimator wrote it — «3», «Акт №3».</param>
/// <param name="ActDate">The act's date.</param>
/// <param name="UploadedBy">Who uploaded it.</param>
/// <param name="UploadedAt">When.</param>
/// <param name="SourceFileId">The <c>core.files</c> row of the uploaded workbook, when there was one.</param>
/// <param name="Positions">How many positions it holds.</param>
/// <param name="SupersededAt">When a later upload of the same act replaced this one; <see langword="null"/> while it counts.</param>
public sealed record Act(
    long Id,
    long ObjectId,
    string ActNo,
    DateOnly ActDate,
    long? UploadedBy,
    DateTimeOffset UploadedAt,
    long? SourceFileId,
    int Positions,
    DateTimeOffset? SupersededAt)
{
    /// <summary>Whether the report counts it: the latest upload of its number.</summary>
    public bool IsCurrent => SupersededAt is null;
}

/// <summary>An upload that has happened: the act, and whether it took the place of an earlier upload of the same number.</summary>
/// <param name="Act">The act as stored.</param>
/// <param name="Replaced">An earlier upload of this number was superseded by this one.</param>
/// <param name="OffSheet">Positions whose number the current sheet does not have; they count against off-sheet lines by name.</param>
public sealed record ActImport(Act Act, bool Replaced, int OffSheet);

/// <summary>
/// The acts of an object, stored (plan/15 §13). Uploading the same number again writes a new act and marks the old
/// one superseded — nothing is deleted, as nowhere in this schema — so the report reads the latest upload and the
/// trail keeps the earlier one.
/// </summary>
public interface IActStore
{
    /// <summary>Writes the act and its positions in one transaction, superseding an earlier upload of the same number.</summary>
    Task<ActImport> ImportAsync(
        long objectId,
        string actNo,
        DateOnly actDate,
        IReadOnlyList<SheetPosition> positions,
        long? uploadedBy,
        long? sourceFileId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    /// <summary>The acts that count, newest first.</summary>
    Task<IReadOnlyList<Act>> CurrentAsync(long objectId, CancellationToken cancellationToken = default);
}
