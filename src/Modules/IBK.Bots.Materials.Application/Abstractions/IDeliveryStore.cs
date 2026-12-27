using IBK.Bots.Materials.Domain;

namespace IBK.Bots.Materials.Application.Abstractions;

/// <summary>One line of a delivery note, as it is stored and read back (DB_SCHEMA §4 <c>delivery_items</c>).</summary>
/// <param name="Id">Its id.</param>
/// <param name="DeliveryId">Which document.</param>
/// <param name="LineNo">Its place in the document.</param>
/// <param name="NameInDoc">What the document calls it — never corrected; it is the evidence.</param>
/// <param name="Unit">In what, when the document says.</param>
/// <param name="Qty">How much arrived.</param>
/// <param name="PriceKop">The unit price, when the document has one.</param>
/// <param name="SumKop">The line's total.</param>
/// <param name="RequestItemId">The request line it is counted against.</param>
/// <param name="ResourceItemId">The sheet position it answers to.</param>
/// <param name="MatchKind">How it was matched (<see cref="MatchKinds"/>).</param>
/// <param name="MatchConfidence">How sure, 0…1.</param>
/// <param name="IsSubstitution">It is an analogue of what was ordered, not the thing itself.</param>
/// <param name="SurplusQty">More than was owed.</param>
/// <param name="ShortageQty">How much of the order it leaves outstanding.</param>
/// <param name="Status">Where it stands (<see cref="DeliveryLineStatuses"/>).</param>
/// <param name="Note">One line of why it was matched the way it was.</param>
/// <param name="DocumentId">Which paper of the submission it is on (plan/16 §10); null for lines typed in or read before 2026-10-07.</param>
/// <param name="PriceSource">Where the price came from (<see cref="PriceSources"/>, plan/16 §11); null on rows written before 2026-10-27.</param>
public sealed record DeliveryLine(
    long Id,
    long DeliveryId,
    int LineNo,
    string NameInDoc,
    string? Unit,
    decimal Qty,
    long? PriceKop,
    long? SumKop,
    long? RequestItemId,
    long? ResourceItemId,
    string MatchKind,
    decimal MatchConfidence,
    bool IsSubstitution,
    decimal? SurplusQty,
    decimal? ShortageQty,
    string Status,
    string? Note,
    long? DocumentId = null,
    string? PriceSource = null)
{
    /// <summary>✔ it matches what was ordered and the quantity agrees.</summary>
    public bool IsClean =>
        Status == DeliveryLineStatuses.Pending
        && RequestItemId is not null
        && !IsSubstitution
        && (SurplusQty ?? 0) == 0
        && (ShortageQty ?? 0) == 0;

    /// <summary>❓ somebody has to say what this is.</summary>
    public bool NeedsAnswer => Status == DeliveryLineStatuses.Question;
}

/// <summary>A delivery note as everybody sees it (DB_SCHEMA §4 <c>deliveries</c>).</summary>
/// <param name="Id">Its id.</param>
/// <param name="PublicId"><c>D-00012</c>.</param>
/// <param name="ObjectId">Which site it arrived at.</param>
/// <param name="RequestId">The request the foreman attached it to, when he did.</param>
/// <param name="Source">Where it came from (<see cref="DeliverySources"/>).</param>
/// <param name="DocNo">The number on the paper.</param>
/// <param name="DocDate">The date on the paper.</param>
/// <param name="Supplier">Who brought it.</param>
/// <param name="TotalDocKop">The document's total, VAT included.</param>
/// <param name="ReportedBy">The foreman who sent it.</param>
/// <param name="Status">Where it stands (<see cref="DeliveryStatuses"/>).</param>
/// <param name="RejectReason">Why it was refused, by whichever side refused it.</param>
/// <param name="IsUnrequested">Nobody ordered this.</param>
/// <param name="CardMessageId">The message on the foreman's phone that every later state is drawn over.</param>
/// <param name="CreatedAt">When it was sent.</param>
/// <param name="PostedAt">When the office posted it.</param>
/// <param name="Lines">Its lines.</param>
/// <param name="ReversedAt">When the posting was taken back (plan/16 §11), if it was.</param>
public sealed record Delivery(
    long Id,
    string PublicId,
    long ObjectId,
    long? RequestId,
    string Source,
    string? DocNo,
    DateOnly? DocDate,
    string? Supplier,
    long? TotalDocKop,
    long ReportedBy,
    string Status,
    string? RejectReason,
    bool IsUnrequested,
    int? CardMessageId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PostedAt,
    IReadOnlyList<DeliveryLine> Lines,
    DateTimeOffset? ReversedAt = null)
{
    /// <summary>What the lines add up to, from the lines themselves.</summary>
    public long RowsTotalKop => Lines.Sum(static line => line.SumKop ?? 0);

    /// <summary>A document with nothing to argue about — what <c>office.auto_post</c> may post by itself.</summary>
    public bool IsClean => Lines.Count > 0 && Lines.All(static line => line.IsClean);

    /// <summary>The lines somebody still has to speak about.</summary>
    public IEnumerable<DeliveryLine> Questions => Lines.Where(static line => line.NeedsAnswer);

    /// <summary>
    /// The papers this submission turned out to be (plan/16 §10): one for one delivery note, several when the foreman
    /// photographed several at once. Empty for a submission typed in or read before 2026-10-07 — then the header above
    /// is the one paper there is.
    /// </summary>
    public IReadOnlyList<DeliveryDocument> Documents { get; init; } = [];

    /// <summary>The numbers on the papers, for the foreman's message: «РН-4512, РН-4519»; empty when there are none.</summary>
    public IReadOnlyList<string> DocumentNumbers =>
        Documents.Count > 0
            ? [.. Documents.Select(static document => document.DocNo).OfType<string>().Where(static number => number.Length > 0)]
            : DocNo is { Length: > 0 } number ? [number] : [];
}

/// <summary>One paper of a submission, as it was read (DB_SCHEMA §8 <c>delivery_documents</c>).</summary>
/// <param name="Id">Its id.</param>
/// <param name="No">Its place in the submission, from 1.</param>
/// <param name="DocNo">The number on it.</param>
/// <param name="DocDate">The date on it.</param>
/// <param name="Supplier">Who issued it.</param>
/// <param name="TotalDocKop">Its total, VAT included.</param>
/// <param name="FirstPage">The first photograph it is on.</param>
/// <param name="LastPage">The last one.</param>
public sealed record DeliveryDocument(long Id, int No, string? DocNo, DateOnly? DocDate, string? Supplier, long? TotalDocKop, int FirstPage, int LastPage);

/// <summary>One paper as recognition read it, before it is stored: its header and the pages it is on.</summary>
public sealed record DeliveryDocumentRead(DeliveryHeader Header, int FirstPage, int LastPage);

/// <summary>A document about to be created.</summary>
public sealed record NewDelivery(
    long ObjectId,
    long? RequestId,
    string Source,
    long ReportedBy,
    bool IsUnrequested = false,
    string? TelegramFileUniqueId = null);

/// <summary>A line about to be written, before anything has been matched.</summary>
/// <param name="NameInDoc">The name as written.</param>
/// <param name="Unit">The unit as written.</param>
/// <param name="Qty">How much.</param>
/// <param name="PriceKop">The unit price, VAT included.</param>
/// <param name="SumKop">The line total, VAT included.</param>
/// <param name="Document">Which of the submission's papers it is on, from 0 (plan/16 §10).</param>
/// <param name="PriceSource">Where the price came from (<see cref="PriceSources"/>); null when there is none.</param>
public sealed record NewDeliveryLine(
    string NameInDoc,
    string? Unit,
    decimal Qty,
    long? PriceKop,
    long? SumKop,
    int Document = 0,
    string? PriceSource = null);

/// <summary>
/// What the estimator said a line is (plan/17 §10, ✏️ Виправити): the request line it is counted against, how much,
/// at what price, and whether it is an analogue of what was ordered. A null leaves that value as it was; a line given a
/// request line is no longer a question.
/// </summary>
/// <param name="RequestItemId">The request line, when it is (re)bound.</param>
/// <param name="ResourceItemId">That line's sheet position, when it has one.</param>
/// <param name="Qty">How much arrived.</param>
/// <param name="PriceKop">The unit price, VAT included.</param>
/// <param name="SumKop">The line's total, worked out from the two above by whoever changed either.</param>
/// <param name="IsSubstitution">An analogue, not the thing ordered.</param>
/// <param name="SurplusQty">More than was owed on the line it is bound to.</param>
/// <param name="ShortageQty">How much of that line it leaves outstanding.</param>
/// <param name="Note">Why — the estimator's comment.</param>
public sealed record LineRevision(
    long? RequestItemId,
    long? ResourceItemId,
    decimal? Qty,
    long? PriceKop,
    long? SumKop,
    bool? IsSubstitution,
    decimal? SurplusQty,
    decimal? ShortageQty,
    string? Note);

/// <summary>What the header of a read document turned out to say.</summary>
public sealed record DeliveryHeader(string? DocNo, DateOnly? DocDate, string? Supplier, long? TotalDocKop, long? AiRunId);

/// <summary>
/// The delivery notes of an object, stored (plan/16 §5). A document is written once and then changes state — read,
/// matched, confirmed by the foreman, decided by the office, posted — and every state is a fact the office may be
/// asked about weeks later, so nothing is removed and the reasons travel with the rows.
/// </summary>
public interface IDeliveryStore
{
    Task<Delivery> CreateAsync(NewDelivery delivery, string publicId, DateTimeOffset at, CancellationToken cancellationToken = default);

    Task<Delivery?> FindAsync(long deliveryId, CancellationToken cancellationToken = default);

    /// <summary>Whether this exact photograph has already been sent, and to which document.</summary>
    Task<Delivery?> FindByFileAsync(string telegramFileUniqueId, CancellationToken cancellationToken = default);

    /// <summary>What this person sent today, for «що я надсилав сьогодні» (NOTIFICATIONS §2).</summary>
    Task<IReadOnlyList<Delivery>> OfDayAsync(long userId, DateOnly day, CancellationToken cancellationToken = default);

    /// <summary>Everything of an object in one state — what the office's screens of part 17 will list.</summary>
    Task<IReadOnlyList<Delivery>> OfObjectAsync(long objectId, string? status, int limit, CancellationToken cancellationToken = default);

    /// <summary>Replaces the document's lines with what was read, and records what the header says.</summary>
    Task<Delivery> ReadAsync(
        long deliveryId,
        DeliveryHeader header,
        IReadOnlyList<NewDeliveryLine> lines,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The same, for a submission of one or more papers (plan/16 §10): each paper is a row of its own, and each line
    /// remembers its paper (<see cref="NewDeliveryLine.Document"/> indexes <paramref name="documents"/>).
    /// </summary>
    Task<Delivery> ReadAsync(
        long deliveryId,
        DeliveryHeader header,
        IReadOnlyList<NewDeliveryLine> lines,
        IReadOnlyList<DeliveryDocumentRead> documents,
        CancellationToken cancellationToken = default);

    /// <summary>Writes what the matcher decided about every line, in one transaction.</summary>
    Task ApplyMatchesAsync(IReadOnlyList<LineMatch> matches, CancellationToken cancellationToken = default);

    /// <summary>One line, changed by a person: bound elsewhere, re-quantified, struck off.</summary>
    Task<bool> AmendLineAsync(
        long deliveryItemId,
        long? requestItemId,
        long? resourceItemId,
        decimal? qty,
        string? status,
        bool? isSubstitution,
        string? note,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// One line as the estimator corrected it (plan/17 §10): bound, re-quantified, re-priced. Only a line still pending
    /// or in question is changed; false when there was no such line.
    /// </summary>
    Task<bool> ReviseLineAsync(long deliveryItemId, LineRevision revision, CancellationToken cancellationToken = default);

    /// <summary>
    /// A line the model missed — or every line, when it could not be reached — typed in by the estimator (plan/17 §10):
    /// written after the document's other lines, on no paper, matched by hand. Returns its id.
    /// </summary>
    Task<long> AddLineAsync(long deliveryId, NewDeliveryLine line, LineRevision revision, CancellationToken cancellationToken = default);

    /// <summary>Moves the document to a new state; refuses when it is no longer in the one it was expected in.</summary>
    Task<bool> SetStatusAsync(
        long deliveryId,
        string expected,
        string status,
        long? actorUserId = null,
        string? reason = null,
        long? approvalId = null,
        CancellationToken cancellationToken = default);

    Task<bool> SetCardMessageAsync(long deliveryId, int messageId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Posts the document: every matched line becomes <c>posted</c> and the document with it, in one transaction —
    /// so the delivered quantities that <c>v_request_items</c> reads can never be half of a decision.
    /// </summary>
    Task<int> PostAsync(long deliveryId, long actorUserId, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes a posting back (plan/16 §11): the document becomes <c>reversed</c> with who, when and why, and every
    /// posted line of it <c>reversed</c> too — so nothing reads it as delivered any more. Returns how many lines
    /// that was; zero when the document was not posted.
    /// </summary>
    Task<int> ReverseAsync(long deliveryId, long actorUserId, string reason, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>Attaches a stored file to the document as one of its pages.</summary>
    Task AttachFileAsync(long deliveryId, long fileId, int pageNo, CancellationToken cancellationToken = default);

    /// <summary>The document's pages, in order — the ids the reader turns into paths.</summary>
    Task<IReadOnlyList<long>> FilesAsync(long deliveryId, CancellationToken cancellationToken = default);
}
