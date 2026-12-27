using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Flows;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Materials.Infrastructure.Deliveries;

/// <summary>What a whole document's matching came to, for the log and the card.</summary>
/// <param name="Matched">Lines bound to something that was ordered.</param>
/// <param name="Questions">Lines somebody has to speak about.</param>
/// <param name="Substitutions">Lines matched through an analogue both sides once confirmed.</param>
public sealed record MatchSummary(int Matched, int Questions, int Substitutions);

/// <summary>
/// Matching a read delivery note against what the site ordered (plan/16 §4). The order is the whole design: what
/// has been seen before is not asked about again, what is obvious is not asked about either, and only what is left
/// is worth a question. The domain does the arithmetic (<see cref="InvoiceMatch"/>); this fetches what it needs,
/// asks the questions the office will answer, and writes the result in one go.
/// <para>
/// The model is asked **once per document** and only about the lines nothing else settled, with the candidates
/// already chosen by name — so the call is bounded, cheap and repeatable. It decides nothing: a verdict below the
/// threshold, or a candidate it invented, becomes a question for the office exactly as if it had not been asked,
/// and a model that is unavailable costs the document nothing but a few more questions (SECURITY §4, plan/16 §4).
/// </para>
/// </summary>
public sealed partial class InvoiceMatcher(
    IRequestStore requests,
    IResourceStore resources,
    IMatchingMemory memory,
    IDeliveryStore deliveries,
    IAi ai,
    ISettings settings,
    IClock clock,
    ITexts texts,
    ILogger<InvoiceMatcher> logger)
{
    /// <summary>plan/05 §4: how alike two names have to be before a match is written without asking.</summary>
    public const string ThresholdSetting = "materials.match_threshold";

    public async Task<MatchSummary> MatchAsync(Delivery delivery, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        IReadOnlyList<DeliveryLine> lines =
            [.. delivery.Lines.Where(static line => line.Status != DeliveryLineStatuses.Posted && line.RequestItemId is null)];
        if (lines.Count == 0)
        {
            return new MatchSummary(0, 0, 0);
        }

        IReadOnlyList<ResourceItem> sheet = await resources.PositionsAsync(delivery.ObjectId, cancellationToken);
        IReadOnlyList<OpenRequestItem> open = await requests.OpenItemsAsync(delivery.ObjectId, cancellationToken);
        IReadOnlyList<DictionaryEntry> dictionary = await memory.DictionaryAsync(delivery.ObjectId, cancellationToken);
        IReadOnlyList<Substitution> substitutions = await memory.SubstitutionsAsync(delivery.ObjectId, cancellationToken);
        Dictionary<string, ResourceItem> byNumber = sheet.ToDictionary(static item => item.PosNo, static item => item, StringComparer.Ordinal);
        string supplier = NameMatch.Normalize(delivery.Supplier);
        double threshold = Threshold();

        // First pass: everything the memory and the names settle on their own, and a shortlist for what they do not.
        Dictionary<long, (MatchCandidate? Candidate, string Kind, double Confidence, long? SubstitutionId)> verdicts = [];
        Dictionary<long, IReadOnlyList<MatchCandidate>> shortlists = [];
        List<DeliveryLine> unclear = [];
        foreach (DeliveryLine line in lines)
        {
            (MatchCandidate? candidate, string kind, double confidence, long? substitutionId) =
                Recognise(NameMatch.Normalize(line.NameInDoc), supplier, byNumber, open, dictionary, substitutions);
            if (candidate is not null)
            {
                verdicts[line.Id] = (candidate, kind, confidence, substitutionId);
                shortlists[line.Id] = [candidate];
                continue;
            }

            IReadOnlyList<MatchCandidate> shortlist = InvoiceMatch.Shortlist(
                line.NameInDoc,
                line.Unit,
                sheet.Select(static item => (item.Id, item.PosNo, item.Name, item.Unit)),
                open);
            shortlists[line.Id] = shortlist;
            if (InvoiceMatch.IsObvious(shortlist))
            {
                verdicts[line.Id] = (shortlist[0], MatchKinds.Model, shortlist[0].Score, null);
                continue;
            }

            unclear.Add(line);
        }

        // Second pass: one call for the whole document, about the lines nothing else settled.
        if (unclear.Count > 0)
        {
            await AskModelAsync(delivery, unclear, shortlists, verdicts, cancellationToken);
        }

        // Third pass: the threshold, then FIFO, then the surplus — and a question for anything left over.
        List<LineMatch> decided = [];
        Dictionary<long, decimal> claimed = [];
        int matched = 0;
        int questions = 0;
        int replaced = 0;
        foreach (DeliveryLine line in lines)
        {
            (MatchCandidate? candidate, string kind, double confidence, long? substitutionId) =
                verdicts.TryGetValue(line.Id, out var verdict) ? verdict : (null, MatchKinds.Unmatched, 0, null);
            IReadOnlyList<MatchCandidate> shortlist = shortlists.TryGetValue(line.Id, out var options) ? options : [];

            if (candidate is null || confidence < threshold)
            {
                decided.Add(new LineMatch(line.Id, null, null, MatchKinds.Unmatched, confidence, 0, 0, texts.Resolve("materials.match.unknown", language)));
                await memory.AskAsync(
                    line.Id,
                    delivery.ObjectId,
                    "choose_position",
                    texts.Resolve("materials.question.choose", language, line.NameInDoc),
                    shortlist,
                    clock.UtcNow,
                    cancellationToken);
                questions++;
                continue;
            }

            OpenRequestItem? owed = InvoiceMatch.NextOpen(open, candidate.PosNo, candidate.ResourceItemId, candidate.RequestItemId, claimed);
            if (owed is null)
            {
                decided.Add(new LineMatch(line.Id, candidate, null, kind, confidence, line.Qty, 0, texts.Resolve("materials.match.unordered", language, candidate.Name)));
                await memory.AskAsync(
                    line.Id,
                    delivery.ObjectId,
                    "unordered",
                    texts.Resolve("materials.question.unordered", language, line.NameInDoc, candidate.Name),
                    shortlist,
                    clock.UtcNow,
                    cancellationToken);
                questions++;
                continue;
            }

            decimal already = claimed.GetValueOrDefault(owed.Id);
            (decimal surplus, decimal shortage) = InvoiceMatch.Compare(line.Qty, owed.QtyLeft - already);
            claimed[owed.Id] = already + line.Qty;

            decided.Add(new LineMatch(line.Id, candidate, owed.Id, kind, confidence, surplus, shortage, Note(kind, confidence, owed.Name, language)));
            matched++;
            if (kind == MatchKinds.Substitution)
            {
                replaced++;
                if (substitutionId is { } used)
                {
                    await memory.UsedAsync(used, cancellationToken);
                }
            }
        }

        await deliveries.ApplyMatchesAsync(decided, cancellationToken);
        LogMatched(logger, delivery.PublicId, matched, questions, replaced);
        return new MatchSummary(matched, questions, replaced);
    }

    /// <summary>
    /// One call for the whole document. A model that is off, over budget or unreachable simply leaves the lines
    /// unclear, and they become questions — which is what they would have been anyway.
    /// </summary>
    private async Task AskModelAsync(
        Delivery delivery,
        List<DeliveryLine> unclear,
        Dictionary<long, IReadOnlyList<MatchCandidate>> shortlists,
        Dictionary<long, (MatchCandidate? Candidate, string Kind, double Confidence, long? SubstitutionId)> verdicts,
        CancellationToken cancellationToken)
    {
        if (!ai.Enabled)
        {
            return;
        }

        MatchShortlist input = new(
            delivery.Supplier,
            [
                .. unclear.Select((line, index) => new MatchQuestion(
                    index,
                    line.NameInDoc,
                    line.Unit,
                    line.Qty,
                    shortlists.TryGetValue(line.Id, out IReadOnlyList<MatchCandidate>? options) ? options : [])),
            ]);

        AiResult<IReadOnlyList<MatchVerdict>> answer = await ai.ExecuteAsync(
            new MatchShortlistTask(),
            input,
            new AiCall(MaterialsSubjects.Delivery, delivery.Id, delivery.ReportedBy),
            cancellationToken);

        if (!answer.IsSuccess || answer.Output is not { } given)
        {
            LogModelUnavailable(logger, delivery.PublicId, answer.Error?.Code ?? string.Empty);
            return;
        }

        foreach (MatchVerdict verdict in given)
        {
            if (verdict.Index < 0 || verdict.Index >= unclear.Count || verdict.CandidateKey is not { } key)
            {
                continue;
            }

            DeliveryLine line = unclear[verdict.Index];
            if (shortlists.TryGetValue(line.Id, out IReadOnlyList<MatchCandidate>? options)
                && options.FirstOrDefault(candidate => string.Equals(candidate.Key, key, StringComparison.Ordinal)) is { } chosen)
            {
                verdicts[line.Id] = (chosen, MatchKinds.Model, verdict.Confidence, null);
            }
        }
    }

    private string Note(string kind, double confidence, string orderedName, string language) => kind switch
    {
        MatchKinds.Dictionary => texts.Resolve("materials.match.dictionary", language),
        MatchKinds.Substitution => texts.Resolve("materials.match.substitution", language, orderedName),
        MatchKinds.Exact => texts.Resolve("materials.match.exact", language),
        _ => texts.Resolve("materials.match.similar", language, (confidence * 100).ToString("0", CultureInfo.InvariantCulture)),
    };

    /// <summary>
    /// The three things that answer a line without anybody being asked, in the order of how much they are worth:
    /// an analogue both sides confirmed, this supplier's remembered wording, and an exact name.
    /// </summary>
    private static (MatchCandidate? Candidate, string Kind, double Confidence, long? SubstitutionId) Recognise(
        string normalized,
        string supplier,
        IReadOnlyDictionary<string, ResourceItem> byNumber,
        IReadOnlyList<OpenRequestItem> open,
        IReadOnlyList<DictionaryEntry> dictionary,
        IReadOnlyList<Substitution> substitutions)
    {
        Substitution? analogue = substitutions.FirstOrDefault(candidate =>
            candidate.IsConfirmed
            && string.Equals(candidate.DeliveredNameNormalized, normalized, StringComparison.Ordinal)
            && (candidate.SupplierNormalized is null || string.Equals(candidate.SupplierNormalized, supplier, StringComparison.Ordinal)));
        if (analogue is not null)
        {
            ResourceItem? position = analogue.OrderedResourceItemId is { } id
                ? byNumber.Values.FirstOrDefault(item => item.Id == id)
                : null;
            OpenRequestItem? request = position is null
                ? open.FirstOrDefault(item => string.Equals(NameMatch.Normalize(item.Name), analogue.OrderedNameNormalized, StringComparison.Ordinal))
                : null;
            if (position is not null)
            {
                return (new MatchCandidate("pos:" + position.PosNo, position.PosNo, position.Id, null, position.Name, position.Unit, 1), MatchKinds.Substitution, 1, analogue.Id);
            }

            if (request is not null)
            {
                return (new MatchCandidate("req:" + request.Id.ToString(CultureInfo.InvariantCulture), null, null, request.Id, request.Name, request.Unit, 1), MatchKinds.Substitution, 1, analogue.Id);
            }
        }

        DictionaryEntry? remembered = dictionary.FirstOrDefault(entry =>
            string.Equals(entry.DocTextNormalized, normalized, StringComparison.Ordinal)
            && (entry.SupplierNormalized is null || string.Equals(entry.SupplierNormalized, supplier, StringComparison.Ordinal)));
        if (remembered is not null && byNumber.TryGetValue(remembered.ResourceItemPosNo, out ResourceItem? known))
        {
            return (new MatchCandidate("pos:" + known.PosNo, known.PosNo, known.Id, null, known.Name, known.Unit, 1), MatchKinds.Dictionary, 1, null);
        }

        ResourceItem? exact = byNumber.Values.FirstOrDefault(item =>
            string.Equals(NameMatch.Normalize(item.Name), normalized, StringComparison.Ordinal));
        if (exact is not null)
        {
            return (new MatchCandidate("pos:" + exact.PosNo, exact.PosNo, exact.Id, null, exact.Name, exact.Unit, 1), MatchKinds.Exact, 1, null);
        }

        OpenRequestItem? written = open.FirstOrDefault(item =>
            item.PosNo is null && string.Equals(NameMatch.Normalize(item.Name), normalized, StringComparison.Ordinal));
        return written is not null
            ? (new MatchCandidate("req:" + written.Id.ToString(CultureInfo.InvariantCulture), null, null, written.Id, written.Name, written.Unit, 1), MatchKinds.Exact, 1, null)
            : (null, MatchKinds.Unmatched, 0, null);
    }

    private double Threshold()
    {
        decimal configured = settings.Resolve<decimal>(ThresholdSetting, null, null);
        return configured is > 0 and <= 1 ? (double)configured : 0.85;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Delivery {PublicId} matched: {Matched} line(s), {Questions} question(s), {Substitutions} substitution(s)")]
    private static partial void LogMatched(ILogger logger, string publicId, int matched, int questions, int substitutions);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Delivery {PublicId}: the model could not help with the unclear lines ({Code}); they become questions")]
    private static partial void LogModelUnavailable(ILogger logger, string publicId, string code);
}
