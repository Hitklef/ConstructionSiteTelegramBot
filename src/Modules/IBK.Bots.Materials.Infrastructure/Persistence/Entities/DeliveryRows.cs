namespace IBK.Bots.Materials.Infrastructure.Persistence.Entities;

/// <summary><c>materials.deliveries</c> (DB_SCHEMA §4): one document — photographed, spoken or entered by hand.</summary>
public sealed class DeliveryRow
{
    public long Id { get; set; }

    /// <summary><c>D-00012</c>, for the office to refer to.</summary>
    public string PublicId { get; set; } = string.Empty;

    public long ObjectId { get; set; }

    /// <summary>The request the foreman attached it to, when he attached it to one.</summary>
    public long? RequestId { get; set; }

    public string Source { get; set; } = string.Empty;

    public string? DocNo { get; set; }

    public DateOnly? DocDate { get; set; }

    public string? Supplier { get; set; }

    public long? TotalDocKop { get; set; }

    public bool VatIncluded { get; set; }

    public long ReportedBy { get; set; }

    public string Status { get; set; } = string.Empty;

    /// <summary>Why it was refused — by the foreman or by the office; neither may refuse without saying.</summary>
    public string? RejectReason { get; set; }

    public long? RejectedBy { get; set; }

    /// <summary>The <c>core.ai_runs</c> row that read it, when a model did.</summary>
    public long? AiRunId { get; set; }

    /// <summary>The <c>core.approvals</c> row the office decides on.</summary>
    public long? ApprovalId { get; set; }

    /// <summary>Nobody ordered this; the office decides where it belongs (plan/16 §4).</summary>
    public bool IsUnrequested { get; set; }

    /// <summary>The Telegram file that arrived, for the "you already sent this" guard.</summary>
    public string? TelegramFileUniqueId { get; set; }

    /// <summary>The card on the foreman's phone, so every later state is drawn over it.</summary>
    public int? CardMessageId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? PostedAt { get; set; }

    public long? PostedBy { get; set; }

    /// <summary>When the posting was taken back (plan/16 §11), by whom and why.</summary>
    public DateTimeOffset? ReversedAt { get; set; }

    public long? ReversedBy { get; set; }

    public string? ReverseReason { get; set; }
}

/// <summary><c>materials.delivery_items</c>: one line of a document and what it turned out to be.</summary>
public sealed class DeliveryItemRow
{
    public long Id { get; set; }

    public long DeliveryId { get; set; }

    public int LineNo { get; set; }

    /// <summary>The name exactly as the document writes it — never corrected, it is the evidence.</summary>
    public string NameInDoc { get; set; } = string.Empty;

    public string? Unit { get; set; }

    public decimal Qty { get; set; }

    public long? PriceKop { get; set; }

    public long? SumKop { get; set; }

    /// <summary>The request line it was counted against.</summary>
    public long? RequestItemId { get; set; }

    /// <summary>The sheet position it answers to.</summary>
    public long? ResourceItemId { get; set; }

    public string MatchKind { get; set; } = string.Empty;

    public decimal MatchConfidence { get; set; }

    public bool IsSubstitution { get; set; }

    public long? SubstitutionId { get; set; }

    /// <summary>More than was still owed.</summary>
    public decimal? SurplusQty { get; set; }

    /// <summary>How much of the order this line leaves outstanding.</summary>
    public decimal? ShortageQty { get; set; }

    public string Status { get; set; } = string.Empty;

    /// <summary>One line of why it was matched the way it was, for the card and the office.</summary>
    public string? Note { get; set; }

    /// <summary>The paper of the submission it is on (plan/16 §10); null for lines typed in.</summary>
    public long? DocumentId { get; set; }

    /// <summary>Where the price came from (plan/16 §11, <c>PriceSources</c>); null on rows written before 2026-10-27.</summary>
    public string? PriceSource { get; set; }
}

/// <summary>
/// <c>materials.delivery_documents</c>: one paper of a submission (plan/16 §10, 2026-10-07). A foreman may photograph
/// several delivery notes at once; each is a row here with its own number, date, supplier and total, and its lines
/// point at it.
/// </summary>
public sealed class DeliveryDocumentRow
{
    public long Id { get; set; }

    public long DeliveryId { get; set; }

    /// <summary>Its place in the submission, from 1.</summary>
    public int No { get; set; }

    public string? DocNo { get; set; }

    public DateOnly? DocDate { get; set; }

    public string? Supplier { get; set; }

    public long? TotalDocKop { get; set; }

    public bool VatIncluded { get; set; }

    public int FirstPage { get; set; }

    public int LastPage { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary><c>materials.delivery_files</c>: the pages of a document.</summary>
public sealed class DeliveryFileRow
{
    public long DeliveryId { get; set; }

    public long FileId { get; set; }

    public int PageNo { get; set; }
}

/// <summary>
/// <c>materials.substitutions</c>: an analogue both sides agreed to. The foreman says «привезли янтарну замість
/// червоної», the office confirms, and from then on this supplier's wording matches itself.
/// </summary>
public sealed class SubstitutionRow
{
    public long Id { get; set; }

    /// <summary>Null means "on every site".</summary>
    public long? ObjectId { get; set; }

    /// <summary>Null means "from every supplier".</summary>
    public string? SupplierNormalized { get; set; }

    public long? OrderedResourceItemId { get; set; }

    public string OrderedNameNormalized { get; set; } = string.Empty;

    public string DeliveredNameNormalized { get; set; } = string.Empty;

    public long? ConfirmedByForeman { get; set; }

    public long? ConfirmedByOffice { get; set; }

    public DateTimeOffset? ConfirmedAt { get; set; }

    public int TimesUsed { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// <c>materials.match_dictionary</c>: what a supplier's wording means here. It is written by the office's answers
/// and by confirmed substitutions, and read before anything else — a document that was understood once is never
/// asked about again.
/// </summary>
public sealed class MatchDictionaryRow
{
    public long Id { get; set; }

    public string DocTextNormalized { get; set; } = string.Empty;

    public string? SupplierNormalized { get; set; }

    public long? ObjectId { get; set; }

    public string ResourceItemPosNo { get; set; } = string.Empty;

    public string TargetName { get; set; } = string.Empty;

    public string Source { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary><c>materials.questions</c>: what the matcher could not settle, surfaced to the office as an approval.</summary>
public sealed class QuestionRow
{
    public long Id { get; set; }

    public long DeliveryItemId { get; set; }

    public long ObjectId { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string Question { get; set; } = string.Empty;

    /// <summary>The candidates, as JSON, so the office answers by pressing rather than by typing.</summary>
    public string? Options { get; set; }

    public string? Answer { get; set; }

    public string Status { get; set; } = string.Empty;

    public long? ApprovalId { get; set; }

    public DateTimeOffset AskedAt { get; set; }

    public long? ResolvedBy { get; set; }

    public DateTimeOffset? ResolvedAt { get; set; }
}
