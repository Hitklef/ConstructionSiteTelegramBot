using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Deliveries;
using IBK.Bots.Materials.Infrastructure.Flows;

namespace IBK.Bots.Materials.Infrastructure.Approvals;

/// <summary>
/// The office deciding on a delivery note. The three kinds differ only in the sentence at the top of the card —
/// a photographed document, a delivery somebody described in words, a document nobody ordered — because the decision
/// itself, and what it does, is the same one in all three: approve and the lines are posted, reject and the document
/// is closed with the reason, correct a line (✏️, the Mini App form of <see cref="DeliveryCorrectionFlow"/>, plan/17
/// §10) and the correction is what gets posted. Whatever the kind, the verdict is applied on Core's own connection
/// inside Core's own transaction (plan/25 §4).
/// </summary>
internal abstract class DeliveryApprovalHandler(DeliveryService deliveries, DeliveryCorrectionFlow correction, ITexts texts) : IApprovalHandler
{
    /// <summary>The module's behaviour, for the kinds that add a veto of their own.</summary>
    protected DeliveryService Deliveries { get; } = deliveries;

    /// <summary>The texts, for the kinds that add a veto of their own.</summary>
    protected ITexts Texts { get; } = texts;

    public abstract string Kind { get; }

    public string ModuleCode => ModuleCodes.Materials;

    /// <summary>The resource key of the one line that says what kind of document this is.</summary>
    protected abstract string WhatKey { get; }

    public async Task<Screen> RenderCardAsync(Approval approval, UserInfo viewer, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(approval);

        Delivery? delivery = await Deliveries.FindAsync(approval.SubjectId, cancellationToken);
        if (delivery is null)
        {
            return new Screen(string.Empty, Texts.Resolve("materials.toast.expired", language));
        }

        List<string> details =
        [
            .. Deliveries.Cards.Review(
                delivery,
                await Deliveries.RequestNumberAsync(delivery, cancellationToken),
                await Deliveries.OrderedNamesAsync(delivery, cancellationToken),
                Deliveries.AuthorName(delivery.ReportedBy),
                language),
        ];

        // A photograph that is on no paper the model found is said, so nobody wonders where its lines went.
        if (await Deliveries.PagesOnNoPaperAsync(delivery, cancellationToken) is { Count: > 0 } stray)
        {
            details.Add(Texts.Resolve("materials.review.not_a_paper", language, string.Join(", ", stray)));
        }

        Screen card = new(
            string.Empty,
            Texts.Resolve(WhatKey, language, delivery.DocNo ?? delivery.PublicId, Deliveries.ObjectName(delivery.ObjectId)),
            Texts.Resolve("materials.review.next", language))
        {
            Details = details,
        };

        // A decided approval is no longer an offer: the card becomes the record of what was decided.
        return approval.IsOpen
            ? card
            : card with { Hint = Texts.Resolve("materials.review.decided", language, Deliveries.Cards.Status(delivery, language)) };
    }

    public Task ApplyAsync(ApprovalContext context, CancellationToken cancellationToken) =>
        Deliveries.ApplyReviewAsync(context, cancellationToken);

    /// <summary>✏️ for every kind: the estimator is the one who answers for a line now (plan/16 §10, plan/17 §10).</summary>
    public IFlow? CorrectionFlow(Approval approval) => correction;

    /// <summary>
    /// A posted document is announced by the posting itself — what arrived against which request, with the estimator's
    /// comment — so Core's «✅ Провів …» would be the same news twice (plan/16 §10: the foreman hears «прийнято» and
    /// the result). A rejection keeps Core's message: who refused and why is the whole of it.
    /// </summary>
    public Task<string?> RequesterMessageAsync(Approval approval, UserInfo requester, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(approval);

        return Task.FromResult<string?>(approval.Status is ApprovalStatuses.Approved or ApprovalStatuses.Corrected ? string.Empty : null);
    }

    /// <summary>
    /// What stops ✅: posting is of the lines bound to a request, and a line nobody has answered for (❓) would be left
    /// behind on a «posted» document — never counted, never asked about again (2026-10-02; until then ✅ posted the
    /// rest and the ❓ lines were lost). A ❓ line is answered by binding it to a request line or by not counting it;
    /// a verdict that does neither leaves it a question (2026-10-07: until then any verdict counted as its answer). A
    /// document with nothing left to post — the model could not be reached and nobody typed the lines in — is not
    /// «posted» either. A rejection is always allowed.
    /// </summary>
    public async Task<string?> RefuseAsync(Approval approval, ApprovalDecision decision, UserInfo actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(approval);
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentNullException.ThrowIfNull(actor);

        if (decision.Status() == ApprovalStatuses.Rejected || await Deliveries.FindAsync(approval.SubjectId, cancellationToken) is not { } delivery)
        {
            return null;
        }

        Dictionary<long, ItemVerdict> verdicts = Verdicts(decision);
        int open = delivery.Questions.Count(line => !Answers(verdicts.GetValueOrDefault(line.Id)));
        if (open > 0)
        {
            return Texts.Resolve("materials.review.open_questions", actor.Language, open.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        bool typedIn = (decision.Items ?? []).Any(static item => item.ItemId <= 0 && item.Verdict == ItemVerdicts.Change);
        bool kept = delivery.Lines.Any(line =>
            line.Status is DeliveryLineStatuses.Pending or DeliveryLineStatuses.Question
            && verdicts.GetValueOrDefault(line.Id)?.Verdict != ItemVerdicts.Reject);
        return typedIn || kept
            ? Veto(delivery, verdicts, actor.Language)
            : Texts.Resolve("materials.review.no_lines.refuse", actor.Language);
    }

    /// <summary>
    /// A kind's own reason not to post, after the ❓ lines; <see langword="null"/> by default. It is given the decision's
    /// verdicts by line, so that what the estimator corrected counts — a price typed on the form is a price.
    /// </summary>
    protected virtual string? Veto(Delivery delivery, IReadOnlyDictionary<long, ItemVerdict> verdicts, string language) => null;

    /// <summary>The verdicts on the document's own lines, by line; a line named twice keeps its last verdict.</summary>
    private static Dictionary<long, ItemVerdict> Verdicts(ApprovalDecision decision)
    {
        Dictionary<long, ItemVerdict> verdicts = [];
        foreach (ItemVerdict verdict in decision.Items ?? [])
        {
            if (verdict.ItemId > 0)
            {
                verdicts[verdict.ItemId] = verdict;
            }
        }

        return verdicts;
    }

    /// <summary>Whether a verdict answers a ❓: it binds the line to a request line, or says it is not to be counted.</summary>
    private static bool Answers(ItemVerdict? verdict) =>
        verdict is not null
        && (verdict.Verdict == ItemVerdicts.Reject
            || (verdict.Changes?.TryGetValue(DeliveryChanges.RequestItem, out string? bound) == true && bound.Length > 0));
}

/// <summary>A photographed delivery note, read and matched; the estimator is the one who checks it (plan/16 §10).</summary>
internal sealed class InvoiceReviewHandler(DeliveryService deliveries, DeliveryCorrectionFlow correction, ITexts texts) : DeliveryApprovalHandler(deliveries, correction, texts)
{
    public override string Kind => ApprovalKinds.InvoiceReview;

    protected override string WhatKey => "materials.review.what";
}

/// <summary>
/// «✍️ Без документа»: the foreman said what arrived and the office puts the price on it. The paper follows later,
/// or never; either way somebody has to be able to say that the material is on site.
/// </summary>
internal sealed class DeliveryByWordsHandler(DeliveryService deliveries, DeliveryCorrectionFlow correction, ITexts texts) : DeliveryApprovalHandler(deliveries, correction, texts)
{
    public override string Kind => ApprovalKinds.DeliveryByWords;

    protected override string WhatKey => "materials.review.what_words";

    /// <summary>
    /// A line reported in words has no price, and <c>office.allow_post_without_price</c> (off by default) says whether
    /// such a line may be posted at all: when it may not, the office hears where the price goes in — ✏️ Виправити, the
    /// form's price field (2026-10-07; «🚚 Поставка вручну» before) — instead of the line being posted without it
    /// (plan/16 §4; until 2026-10-02 the setting was read only by the manual delivery). A line the decision prices, or
    /// does not count, is not without a price.
    /// </summary>
    protected override string? Veto(Delivery delivery, IReadOnlyDictionary<long, ItemVerdict> verdicts, string language) =>
        !Deliveries.AllowsPostWithoutPrice
        && delivery.Lines.Any(line =>
            line.Status == DeliveryLineStatuses.Pending
            && line.PriceKop is null
            && !Priced(verdicts.GetValueOrDefault(line.Id)))
            ? Texts.Resolve("materials.review.no_price", language)
            : null;

    private static bool Priced(ItemVerdict? verdict) =>
        verdict is not null
        && (verdict.Verdict == ItemVerdicts.Reject || verdict.Changes?.ContainsKey(DeliveryChanges.Price) == true);
}

/// <summary>
/// «📦 Без заявки»: a lorry arrived against nothing anybody asked for. The office decides where it belongs — an
/// existing request, one written retroactively, or unplanned consumption of the object (the screens are part 17's).
/// </summary>
internal sealed class UnrequestedDeliveryHandler(DeliveryService deliveries, DeliveryCorrectionFlow correction, ITexts texts) : DeliveryApprovalHandler(deliveries, correction, texts)
{
    public override string Kind => ApprovalKinds.UnrequestedDelivery;

    protected override string WhatKey => "materials.review.what_unrequested";
}
