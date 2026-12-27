namespace IBK.Bots.Core.Data.Entities;

/// <summary>One row of <c>core.files</c> (DB_SCHEMA §1.7): a binary the platform holds — on disk, on Drive, or both.</summary>
public sealed class FileRow
{
    public long Id { get; set; }

    public required string ModuleCode { get; set; }

    public long? ObjectId { get; set; }

    public required string Kind { get; set; }

    public string? TgFileId { get; set; }

    public string? TgFileUniqueId { get; set; }

    public required string Mime { get; set; }

    public long Bytes { get; set; }

    public string? LocalPath { get; set; }

    public string? DriveFileId { get; set; }

    public string? DriveUrl { get; set; }

    public required string UploadStatus { get; set; }

    public DateTimeOffset? UploadedAt { get; set; }

    public string? SubjectType { get; set; }

    public long? SubjectId { get; set; }

    /// <summary>The human part of the Drive name (<c>exp-000123</c>); the module may change it after recognition.</summary>
    public required string SubjectLabel { get; set; }

    /// <summary>The page within the subject; 0 for a file without pages.</summary>
    public int PageNo { get; set; }

    /// <summary>The business date the name and the month folder carry.</summary>
    public DateOnly FileDate { get; set; }

    public long? CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
