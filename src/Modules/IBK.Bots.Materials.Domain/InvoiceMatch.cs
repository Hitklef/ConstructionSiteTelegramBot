using System.Globalization;

namespace IBK.Bots.Materials.Domain;

/// <summary>How a delivery line found the thing it was ordered as (DB_SCHEMA §4 <c>delivery_items.match_kind</c>).</summary>
public static class MatchKinds
{
    /// <summary>The names are the same once normalised.</summary>
    public const string Exact = "exact";

    /// <summary>This supplier's wording has been seen before and mapped (<c>match_dictionary</c>).</summary>
    public const string Dictionary = "dictionary";

    /// <summary>Close enough on its own, with nothing else near it.</summary>
    public const string Model = "model";

    /// <summary>An analogue both the foreman and the office once confirmed (<c>substitutions</c>).</summary>
    public const string Substitution = "substitution";

    /// <summary>Somebody said so — the foreman on the differences card or the office on the review.</summary>
    public const string Manual = "manual";

    /// <summary>Nothing answered to it.</summary>
    public const string Unmatched = "unmatched";

    public static bool IsKnown(string? kind) =>
        kind is Exact or Dictionary or Model or Substitution or Manual or Unmatched;
}

/// <summary>Where one line of a document stands (DB_SCHEMA §4 <c>delivery_items.status</c>).</summary>
public static class DeliveryLineStatuses
{
    /// <summary>Matched, waiting for the document to be posted.</summary>
    public const string Pending = "pending";

    /// <summary>Counted against a request item; nothing more will happen to it.</summary>
    public const string Posted = "posted";

    /// <summary>Somebody has to say what it is before it can be posted.</summary>
    public const string Question = "question";

    /// <summary>Struck off — not this document's, or not this site's.</summary>
    public const string Rejected = "rejected";

    /// <summary>Was posted, and the posting was taken back (plan/16 §11): no longer counted anywhere.</summary>
    public const string Reversed = "reversed";

    public static bool IsKnown(string? status) => status is Pending or Posted or Question or Rejected or Reversed;
}

/// <summary>Where a whole document stands (DB_SCHEMA §4 <c>deliveries.status</c>, NOTIFICATIONS §2).</summary>
public static class DeliveryStatuses
{
    /// <summary>The photos are in; the model has not answered yet.</summary>
    public const string Recognizing = "recognizing";

    /// <summary>The foreman confirmed what arrived; the office decides.</summary>
    public const string AwaitingOffice = "awaiting_office";

    /// <summary>The office posted it; the request items moved.</summary>
    public const string Posted = "posted";

    /// <summary>Refused — by the foreman («це не моя накладна») or by the office, with a reason either way.</summary>
    public const string Rejected = "rejected";

    /// <summary>The photos could not be read at all; the person is told what to send instead.</summary>
    public const string Unreadable = "unreadable";

    /// <summary>Was posted; the estimator took the posting back (plan/16 §11). Its lines count for nothing.</summary>
    public const string Reversed = "reversed";

    public static bool IsKnown(string? status) =>
        status is Recognizing or AwaitingOffice or Posted or Rejected or Unreadable or Reversed;

    /// <summary>Nothing more will happen to it.</summary>
    public static bool IsClosed(string? status) => status is Posted or Rejected or Reversed;
}

/// <summary>Where a document came from (DB_SCHEMA §4 <c>deliveries.source</c>).</summary>
public static class DeliverySources
{
    /// <summary>A photographed delivery note, read by the model.</summary>
    public const string Invoice = "invoice_ai";

    /// <summary>The foreman said what arrived, without a document.</summary>
    public const string Words = "foreman_words";

    /// <summary>The office entered it by hand.</summary>
    public const string Office = "office_manual";

    /// <summary>The foreman filled the form of plan/16 §11: the request's lines with quantities, and what else arrived.</summary>
    public const string Form = "foreman_form";

    public static bool IsKnown(string? source) => source is Invoice or Words or Office or Form;
}

/// <summary>
/// Where a line's price came from (DB_SCHEMA §4 <c>delivery_items.price_source</c>, plan/16 §11): money is never
/// silently plan money. Null on rows written before 2026-10-27 — read as <see cref="Document"/> where a price exists.
/// </summary>
public static class PriceSources
{
    /// <summary>Read off the paper by the model, or typed by the office from it.</summary>
    public const string Document = "document";

    /// <summary>The sheet position's plan price — an estimate, not what was paid.</summary>
    public const string Plan = "plan";

    /// <summary>Typed by the foreman on the form, as the paper in his hand says.</summary>
    public const string Foreman = "foreman";

    /// <summary>The estimator's correction.</summary>
    public const string Office = "office";

    public static bool IsKnown(string? source) => source is Document or Plan or Foreman or Office;
}

/// <summary>One thing a delivery line might be: a position of the sheet, or an off-sheet line of an open request.</summary>
/// <param name="Key">How the model and the buttons refer to it: <c>pos:12</c> or <c>req:345</c>.</param>
/// <param name="PosNo">The sheet's number, when it is a sheet position.</param>
/// <param name="ResourceItemId">That position's row, when it is a sheet position.</param>
/// <param name="RequestItemId">The request line, when it is one.</param>
/// <param name="Name">What it is called where it came from.</param>
/// <param name="Unit">Its unit.</param>
/// <param name="Score">How alike the names are, 0…1, already adjusted for the units.</param>
public sealed record MatchCandidate(string Key, string? PosNo, long? ResourceItemId, long? RequestItemId, string Name, string Unit, double Score);

/// <summary>An open request line, as the matcher needs to see one.</summary>
/// <param name="Id">The request item.</param>
/// <param name="RequestId">Its request.</param>
/// <param name="PosNo">Its sheet number, when it has one.</param>
/// <param name="ResourceItemId">Its sheet position, when it has one.</param>
/// <param name="Name">What was asked for.</param>
/// <param name="Unit">In what.</param>
/// <param name="QtyLeft">How much of it is still owed — ordered minus already delivered.</param>
/// <param name="OrderedAt">When it was ordered; the oldest is served first.</param>
public sealed record OpenRequestItem(
    long Id,
    long RequestId,
    string? PosNo,
    long? ResourceItemId,
    string Name,
    string Unit,
    decimal QtyLeft,
    DateTimeOffset? OrderedAt);

/// <summary>What the matcher decided about one line, before anything is written.</summary>
/// <param name="DeliveryItemId">The line.</param>
/// <param name="Candidate">What it was matched to, or null when nothing was.</param>
/// <param name="RequestItemId">The request line it was bound to by FIFO, when one was open.</param>
/// <param name="Kind">How it was matched.</param>
/// <param name="Confidence">How sure, 0…1.</param>
/// <param name="Surplus">How much of it is more than was ordered.</param>
/// <param name="Shortage">How much of the ordered amount this line leaves outstanding.</param>
/// <param name="Note">One line of why, for the card and the log.</param>
public sealed record LineMatch(
    long DeliveryItemId,
    MatchCandidate? Candidate,
    long? RequestItemId,
    string Kind,
    double Confidence,
    decimal Surplus,
    decimal Shortage,
    string Note)
{
    /// <summary>A line nobody can post until somebody says what it is.</summary>
    public bool NeedsAnswer => Candidate is null || RequestItemId is null;

    public string Status => NeedsAnswer ? DeliveryLineStatuses.Question : DeliveryLineStatuses.Pending;
}

/// <summary>
/// Matching a read delivery note against what the site actually ordered (plan/16 §4). The
/// order is the point: what has been seen before is not asked about again (the dictionary and the confirmed
/// substitutions), what is obvious on its own is not asked about either, and only what is left is worth a model
/// call or a question. Then FIFO — the oldest open request for that position is served first, because that is what
/// anybody counting deliveries by hand would do.
/// <para>
/// Nothing here reads a database or calls a model: the memory, the candidates and the model's verdicts are handed
/// in. That is what lets the whole matrix of plan/16 §7 be a table of tests.
/// </para>
/// </summary>
public static class InvoiceMatch
{
    /// <summary>How many candidates a line offers the model or the person.</summary>
    public const int ShortlistSize = 5;

    /// <summary>Quantities below this apart are the same quantity (a note rounds, a sheet does not).</summary>
    public const decimal Tolerance = 0.0005m;

    /// <summary>The best few things a line could be, most alike first.</summary>
    public static IReadOnlyList<MatchCandidate> Shortlist(
        string documentName,
        string? documentUnit,
        IEnumerable<(long Id, string PosNo, string Name, string Unit)> sheet,
        IEnumerable<OpenRequestItem> openRequests)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(openRequests);

        string normalized = NameMatch.Normalize(documentName);
        List<MatchCandidate> scored = [];
        foreach ((long id, string posNo, string name, string unit) in sheet)
        {
            double score = NameMatch.AdjustForUnit(NameMatch.Similarity(normalized, NameMatch.Normalize(name)), documentUnit, unit);
            if (score >= NameMatch.CandidateFloor)
            {
                scored.Add(new MatchCandidate("pos:" + posNo, posNo, id, null, name, unit, score));
            }
        }

        // Off-sheet request lines are candidates too: «руберойд» was asked for in words and arrives in words.
        foreach (OpenRequestItem request in openRequests.Where(static item => item.PosNo is null && item.ResourceItemId is null))
        {
            double score = NameMatch.AdjustForUnit(
                NameMatch.Similarity(normalized, NameMatch.Normalize(request.Name)),
                documentUnit,
                request.Unit);
            if (score >= NameMatch.CandidateFloor)
            {
                scored.Add(new MatchCandidate(
                    "req:" + request.Id.ToString(CultureInfo.InvariantCulture),
                    null,
                    null,
                    request.Id,
                    request.Name,
                    request.Unit,
                    score));
            }
        }

        return
        [
            .. scored
                .OrderByDescending(static candidate => candidate.Score)
                .ThenBy(static candidate => candidate.Key, StringComparer.Ordinal)
                .Take(ShortlistSize),
        ];
    }

    /// <summary>Whether the best candidate is so far ahead that nobody needs to be asked about it.</summary>
    public static bool IsObvious(IReadOnlyList<MatchCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        return candidates.Count > 0
            && candidates[0].Score >= NameMatch.ObviousScore
            && (candidates.Count == 1 || candidates[0].Score - candidates[1].Score >= NameMatch.ObviousGap);
    }

    /// <summary>
    /// The oldest open request for this position that still owes something, counting what earlier lines of the same
    /// document have already claimed. When everything is claimed, the oldest takes the surplus rather than the line
    /// becoming a question — the material did arrive, and somebody ordered it.
    /// </summary>
    public static OpenRequestItem? NextOpen(
        IReadOnlyList<OpenRequestItem> openRequests,
        string? posNo,
        long? resourceItemId,
        long? requestItemId,
        IReadOnlyDictionary<long, decimal> claimed)
    {
        ArgumentNullException.ThrowIfNull(openRequests);
        ArgumentNullException.ThrowIfNull(claimed);

        if (requestItemId is { } direct)
        {
            return openRequests.FirstOrDefault(item => item.Id == direct);
        }

        List<OpenRequestItem> matching =
        [
            .. openRequests.Where(item =>
                (resourceItemId is not null && item.ResourceItemId == resourceItemId)
                || (posNo is not null && string.Equals(item.PosNo, posNo, StringComparison.Ordinal))),
        ];

        return matching.FirstOrDefault(item => item.QtyLeft - claimed.GetValueOrDefault(item.Id) > Tolerance)
            ?? matching.FirstOrDefault();
    }

    /// <summary>How much of this delivery is more than was still owed, and how much of the order it leaves open.</summary>
    public static (decimal Surplus, decimal Shortage) Compare(decimal delivered, decimal owed)
    {
        decimal difference = delivered - owed;
        return difference > Tolerance
            ? (difference, 0)
            : difference < -Tolerance ? (0, -difference) : (0, 0);
    }
}
