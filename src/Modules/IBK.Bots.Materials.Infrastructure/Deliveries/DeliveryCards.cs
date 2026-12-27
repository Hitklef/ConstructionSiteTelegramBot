using System.Globalization;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Localization;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Flows;

namespace IBK.Bots.Materials.Infrastructure.Deliveries;

/// <summary>
/// The differences card and everything else a person reads about a delivery note (plan/16 §4, UI_KIT §4). The card
/// is the whole point of this half of the module: a foreman who took a photograph of a piece of paper is shown, in
/// six lines, what the paper says against what he asked for — ✔ where they agree, ⚠️ where the quantity does not,
/// ❓ where nobody knows what a line is. Long documents stop at twelve lines and say how many more there are,
/// because a card nobody can read is worse than a number.
/// </summary>
public sealed class DeliveryCards(ITexts texts)
{
    /// <summary>Beyond this the card is unreadable on a phone; the rest is the office's screen and part 20's form.</summary>
    public const int MaximumLines = 12;

    /// <summary>The header: the document, the supplier, and which request it was attached to.</summary>
    public string Header(Delivery delivery, string? requestPublicId, string language)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        string document = delivery.DocNo is { Length: > 0 } number
            ? texts.Resolve("materials.delivery.doc", language, number, delivery.DocDate is { } date ? Formats.Day(date) : "—")
            : texts.Resolve("materials.delivery.nodoc", language, delivery.PublicId);

        string supplier = delivery.Supplier is { Length: > 0 } seller
            ? " · " + seller
            : string.Empty;

        return requestPublicId is { Length: > 0 } request
            ? document + supplier + " → " + request
            : document + supplier;
    }

    /// <summary>One line of the differences card: ✔, ⚠️ or ❓, and what it is about.</summary>
    public string Line(DeliveryLine line, string? orderedName, string language)
    {
        ArgumentNullException.ThrowIfNull(line);

        string amount = RequestCards.Amount(line.Qty, language) + (line.Unit is { Length: > 0 } unit ? " " + unit : string.Empty);

        if (line.NeedsAnswer)
        {
            return texts.Resolve("materials.line.question", language, line.NameInDoc, amount);
        }

        if ((line.SurplusQty ?? 0) > 0)
        {
            return texts.Resolve(
                "materials.line.surplus",
                language,
                line.NameInDoc,
                amount,
                RequestCards.Amount(line.SurplusQty!.Value, language));
        }

        if ((line.ShortageQty ?? 0) > 0)
        {
            return texts.Resolve(
                "materials.line.shortage",
                language,
                line.NameInDoc,
                amount,
                RequestCards.Amount(line.ShortageQty!.Value, language));
        }

        return line.IsSubstitution
            ? texts.Resolve("materials.line.substitution", language, line.NameInDoc, amount, orderedName ?? string.Empty)
            : texts.Resolve("materials.line.ok", language, line.NameInDoc, amount);
    }

    /// <summary>
    /// The whole card: the header, the lines, and what the totals say. A submission of several papers (plan/16 §10) is
    /// drawn paper by paper — each its own header, lines and total — under one line naming the submission; one paper
    /// is drawn as it always was. A document with no lines at all (the model could not be reached) says what to do.
    /// </summary>
    public IReadOnlyList<string> Differences(
        Delivery delivery,
        string? requestPublicId,
        IReadOnlyDictionary<long, string> orderedNames,
        string language)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        ArgumentNullException.ThrowIfNull(orderedNames);

        List<DeliveryLine> live = [.. delivery.Lines.Where(static line => line.Status != DeliveryLineStatuses.Rejected)];
        List<string> card = [];
        int shown = 0;
        if (delivery.Documents.Count > 1)
        {
            string papers = texts.Resolve("materials.delivery.papers", language, delivery.PublicId, delivery.Documents.Count.ToString(CultureInfo.InvariantCulture));
            card.Add(requestPublicId is { Length: > 0 } request ? papers + " → " + request : papers);
            foreach (DeliveryDocument paper in delivery.Documents)
            {
                List<DeliveryLine> lines = [.. live.Where(line => line.DocumentId == paper.Id)];
                card.Add(Header(paper, language));
                foreach (DeliveryLine line in lines.Take(Math.Max(0, MaximumLines - shown)))
                {
                    card.Add(Line(line, OrderedName(line, orderedNames), language));
                    shown++;
                }

                Total(card, paper.TotalDocKop, lines.Sum(static line => line.SumKop ?? 0), language);
            }

            // A line typed in by the estimator belongs to no paper; it is still on the card.
            foreach (DeliveryLine line in live.Where(static line => line.DocumentId is null).Take(Math.Max(0, MaximumLines - shown)))
            {
                card.Add(Line(line, OrderedName(line, orderedNames), language));
                shown++;
            }
        }
        else
        {
            card.Add(Header(delivery, requestPublicId, language));
            foreach (DeliveryLine line in live.Take(MaximumLines))
            {
                card.Add(Line(line, OrderedName(line, orderedNames), language));
                shown++;
            }

            Total(card, delivery.TotalDocKop, delivery.RowsTotalKop, language);
        }

        if (live.Count > shown)
        {
            // The totals were added under their papers; «and N more» goes after the last line shown.
            card.Add(texts.Resolve("materials.line.more", language, (live.Count - shown).ToString(CultureInfo.InvariantCulture)));
        }

        if (live.Count == 0)
        {
            card.Add(texts.Resolve("materials.review.no_lines", language));
        }

        return card;
    }

    /// <summary>One paper's header: «📄 Накладна РН-4512 від 05.10 · ТОВ «Будпостач»».</summary>
    public string Header(DeliveryDocument paper, string language)
    {
        ArgumentNullException.ThrowIfNull(paper);

        string document = paper.DocNo is { Length: > 0 } number
            ? texts.Resolve("materials.delivery.doc", language, number, paper.DocDate is { } date ? Formats.Day(date) : "—")
            : texts.Resolve("materials.delivery.paper", language, paper.No.ToString(CultureInfo.InvariantCulture));
        return paper.Supplier is { Length: > 0 } seller ? document + " · " + seller : document;
    }

    private static string? OrderedName(DeliveryLine line, IReadOnlyDictionary<long, string> orderedNames) =>
        line.RequestItemId is { } id && orderedNames.TryGetValue(id, out string? name) ? name : null;

    /// <summary>The paper's own total against what its lines add up to, when both are there.</summary>
    private void Total(List<string> card, long? totalKop, long rowsKop, string language)
    {
        if (totalKop is { } total && rowsKop > 0)
        {
            card.Add(total == rowsKop
                ? texts.Resolve("materials.delivery.total", language, Money(total, language))
                : texts.Resolve("materials.delivery.total_mismatch", language, Money(total, language), Money(rowsKop, language)));
        }
    }

    /// <summary>
    /// What the foreman is told once the document is with the estimator (plan/16 §10), drawn over his acknowledgement:
    /// read and waiting for the check — or, when the model could not be reached, waiting for the lines to be typed in.
    /// </summary>
    public FlowResult Sent(Delivery delivery, string language)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        string key = delivery.Lines.Count == 0
            ? "materials.delivery.sent.manual"
            : delivery.Source == DeliverySources.Form ? "materials.delivery.sent.form" : "materials.delivery.sent";
        return new FlowResult(
            ProcessingStates.AwaitingOffice,
            texts.Resolve(key, language, delivery.PublicId),
            texts.Resolve("materials.delivery.sent.next", language))
        {
            SubjectType = MaterialsSubjects.Delivery,
            SubjectId = delivery.Id,
        };
    }

    /// <summary>What the foreman is told when the photograph could not be read.</summary>
    public FlowResult Unreadable(Delivery delivery, string language)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        return new FlowResult(
            ProcessingStates.Failed,
            texts.Resolve("materials.delivery.unreadable", language),
            texts.Resolve("materials.delivery.unreadable.next", language))
        {
            SubjectType = MaterialsSubjects.Delivery,
            SubjectId = delivery.Id,
        };
    }

    /// <summary>The card the office decides on: the document, its lines, and what the foreman already answered.</summary>
    public IReadOnlyList<string> Review(
        Delivery delivery,
        string? requestPublicId,
        IReadOnlyDictionary<long, string> orderedNames,
        string author,
        string language)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        return
        [
            texts.Resolve("materials.review.from", language, author, Formats.Time(delivery.CreatedAt)),
            .. Differences(delivery, requestPublicId, orderedNames, language),
        ];
    }

    /// <summary>One line of «що я надсилав сьогодні» and of the office's list.</summary>
    public string Line(Delivery delivery, string language)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        return texts.Resolve(
            "materials.delivery.line",
            language,
            delivery.PublicId,
            delivery.DocNo is { Length: > 0 } number ? number : "—",
            Status(delivery, language));
    }

    /// <summary>Where the document stands, in the person's language; an unknown state reads as "being read".</summary>
    public string Status(Delivery delivery, string language)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        return texts.Resolve(
            DeliveryStatuses.IsKnown(delivery.Status) ? "materials.delivery.at." + delivery.Status : "materials.delivery.at.recognizing",
            language);
    }

    private static string Money(long kopecks, string language) => Formats.Money(kopecks, language);
}
