namespace IBK.Bots.Materials.Infrastructure.Persistence.Entities;

/// <summary>
/// <c>materials.acts</c> (DB_SCHEMA §4, plan/15 §13): one upload of one act of completed work. The same number
/// uploaded again is a new row that supersedes this one; the report reads the rows that nothing has superseded.
/// </summary>
public sealed class ActRow
{
    public long Id { get; set; }

    public long ObjectId { get; set; }

    /// <summary>The act's number as written, trimmed; the key a re-upload is matched by, case-insensitively.</summary>
    public string ActNo { get; set; } = string.Empty;

    public DateOnly ActDate { get; set; }

    public long? UploadedBy { get; set; }

    public DateTimeOffset UploadedAt { get; set; }

    /// <summary>The <c>core.files</c> row of the uploaded workbook, when it came as a file.</summary>
    public long? SourceFileId { get; set; }

    public int Positions { get; set; }

    /// <summary>Set on the earlier upload when a later one of the same number arrives.</summary>
    public DateTimeOffset? SupersededAt { get; set; }

    public long? SupersededBy { get; set; }
}

/// <summary><c>materials.act_items</c>: the positions of one act, with the quantity that act closes.</summary>
public sealed class ActItemRow
{
    public long Id { get; set; }

    public long ActId { get; set; }

    /// <summary>Denormalised from the act: the report filters by object first.</summary>
    public long ObjectId { get; set; }

    public string PosNo { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Unit { get; set; } = string.Empty;

    public decimal Qty { get; set; }
}
