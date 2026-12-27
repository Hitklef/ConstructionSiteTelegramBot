using System.Globalization;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Localization;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;

namespace IBK.Bots.Materials.Infrastructure.Flows;

/// <summary>
/// Every line this module puts in front of a person: the confirmation card before a request is created, the result
/// afterwards, how one request reads in «Стан заявок», and the card the office decides on. Kept in one class so the
/// wording of a request is decided once and the flow, the handler, the approval card and the status provider cannot
/// drift apart.
/// </summary>
public sealed class RequestCards(ITexts texts, IMiniAppLinks links)
{
    /// <summary>A quantity as a person writes one: no trailing zeros, a comma for the decimal.</summary>
    public static string Amount(decimal value, string language) =>
        (value == decimal.Truncate(value)
            ? ((long)value).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.###", CultureInfo.InvariantCulture))
        .Replace('.', language == Languages.English ? '.' : ',');

    /// <summary>The confirmation card: where it goes, then one line per position with what is wrong with it.</summary>
    /// <param name="objectName">The object.</param>
    /// <param name="lines">The resolved lines.</param>
    /// <param name="language">The reader's.</param>
    /// <param name="prices">Whether the sheet's plan prices are shown (<c>materials.foreman_sees_prices</c>, plan/15 §11 item 1).</param>
    public IReadOnlyList<string> Summary(string objectName, IReadOnlyList<DraftLine> lines, string language, bool prices = false)
    {
        ArgumentNullException.ThrowIfNull(lines);

        List<string> card = [texts.Resolve("materials.card.where", language, objectName)];
        for (int index = 0; index < lines.Count; index++)
        {
            card.Add(Line(index + 1, lines[index], language, prices));
        }

        return card;
    }

    /// <summary>
    /// One line of the card, with its flags underneath rather than crammed into it. A sheet line names its position and,
    /// when prices are shown, its plan price — «1) поз. 12 · Цемент ПЦ І-500 — 50 шт × 215,00 грн · залишок 320»
    /// (plan/15 §11 item 1); a line off the sheet has neither.
    /// </summary>
    public string Line(int number, DraftLine line, string language, bool prices = false)
    {
        ArgumentNullException.ThrowIfNull(line);

        string position = number.ToString(CultureInfo.InvariantCulture);
        if (line.Kind == DraftLineKind.Unknown)
        {
            return texts.Resolve("materials.card.unknown", language, position, line.PosNo ?? string.Empty);
        }

        string name = line.Name ?? line.RawText ?? string.Empty;
        string unit = line.Unit ?? string.Empty;
        if (line.Kind == DraftLineKind.Position && line.PosNo is { Length: > 0 } pos)
        {
            name = texts.Resolve("materials.card.pos", language, pos, name);
            if (prices && line.PricePlanKop is > 0 and long price)
            {
                unit += texts.Resolve("materials.card.price", language, Formats.Money(price, language));
            }
        }

        string text = texts.Resolve(
            "materials.card.position",
            language,
            position,
            name,
            Amount(line.Qty, language),
            unit);

        List<string> flags = [];
        if (line.OffSheet)
        {
            flags.Add(texts.Resolve("materials.card.off_sheet", language));
        }

        if (line.Exhausted)
        {
            flags.Add(texts.Resolve("materials.card.exhausted", language));
        }

        if (line.OverPlan && line.QtyLeft is { } left)
        {
            flags.Add(texts.Resolve("materials.card.over_plan", language, Amount(left, language)));
        }
        else if (line.QtyLeft is { } rest)
        {
            flags.Add(texts.Resolve("materials.card.left", language, Amount(rest, language)));
        }

        if (line.Kind == DraftLineKind.Written && string.IsNullOrWhiteSpace(line.Unit))
        {
            flags.Add(texts.Resolve("materials.card.no_unit", language));
        }

        if (line.Problem.HasFlag(RequestLineProblem.Duplicate))
        {
            flags.Add(texts.Resolve("materials.card.duplicate", language));
        }

        if (line.Qty <= 0 || line.Problem.HasFlag(RequestLineProblem.Quantity))
        {
            flags.Add(texts.Resolve("materials.card.bad_qty", language));
        }

        return flags.Count == 0 ? text : text + "  " + string.Join(" · ", flags);
    }

    /// <summary>
    /// What the foreman reads once the request exists and the estimator has been asked — and, one tap away, the next
    /// thing he is likely to do on the same object: «➕ Ще заявка» or «📋 Стан заявок» (plan/15 §11 item 7).
    /// </summary>
    public FlowResult Created(Request request, string language)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new FlowResult(
            ProcessingStates.AwaitingOffice,
            texts.Resolve("materials.result.created", language, request.PublicId),
            texts.Resolve("materials.result.next", language))
        {
            Details =
            [
                texts.Resolve("materials.result.lines", language, request.Items.Count.ToString(CultureInfo.InvariantCulture)),
                .. request.Items.Select(item => Item(item, language)),
            ],
            Actions =
            [
                new ScreenButton(texts.Resolve("materials.result.more", language), Callbacks.MaterialsCallbacks.More(request.ObjectId)),
                // Where the app is published the page itself (plan/15 §17); an inline button cannot answer into the
                // chat, so the page it opens has no ❌ — that one is a tap away through the sub-menu.
                links.Button(texts.Resolve("materials.action.statuses", language), MiniApp.RequestsPage.MineRoute(request.ObjectId, cancel: false))
                    ?? new ScreenButton(texts.Resolve("materials.action.statuses", language), Callbacks.MaterialsCallbacks.Statuses(request.ObjectId)),
            ],
            SubjectType = MaterialsSubjects.Request,
            SubjectId = request.Id,
        };
    }

    /// <summary>
    /// One position of a request, as «Стан заявок» and the result card draw it: its number when the sheet has one,
    /// always its name. Until 2026-09-28 the name was left out, and a line off the sheet read «— — 10 мішок».
    /// </summary>
    public string Item(RequestItem item, string language)
    {
        ArgumentNullException.ThrowIfNull(item);

        string line = texts.Resolve(
            "materials.statuses.item",
            language,
            item.PosNo is { Length: > 0 } pos ? pos + ". " + item.Name : item.Name,
            Amount(item.QtyOrdered, language),
            item.Unit,
            Status(item.Status, language));

        if (item.RejectComment is { Length: > 0 } comment)
        {
            return line + " · " + texts.Resolve("materials.statuses.comment", language, comment);
        }

        // Closed by hand (plan/15 §10): done, and how much of it that was.
        if (item.ClosedAt is not null)
        {
            return line + " · " + texts.Resolve(
                "materials.statuses.closed",
                language,
                Amount(item.QtyDelivered, language),
                Amount(item.QtyOrdered, language),
                item.Unit);
        }

        // The day it is expected on is news only while it is still expected: a line delivered in full, refused or
        // taken back does not «очікується 28.09» any more (until 2026-09-28 a done line still said so).
        return item.ExpectedDate is { } expected && !RequestStatuses.IsClosed(item.Status)
            ? line + " · " + texts.Resolve("materials.statuses.expected", language, Formats.Day(expected))
            : line;
    }

    /// <summary>The header of one request in a list: its number, when it was sent, and where it stands.</summary>
    public string Header(Request request, string language)
    {
        ArgumentNullException.ThrowIfNull(request);

        return texts.Resolve(
            "materials.statuses.line",
            language,
            request.PublicId,
            Formats.Day(DateOnly.FromDateTime(Formats.Local(request.CreatedAt).DateTime)),
            Status(request.Status, language));
    }

    /// <summary>A status in the person's language; an unknown one reads as "waiting", which is the safe answer.</summary>
    public string Status(string status, string language) =>
        texts.Resolve(RequestStatuses.IsKnown(status) ? "materials.status." + status : "materials.status.new", language);

    /// <summary>
    /// The card the estimator decides on: the request, who sent it, every position with its flags, and what it comes
    /// to at the sheet's plan prices (plan/15 §11 item 2: «3 позиції, ~16 300 грн»).
    /// </summary>
    public IReadOnlyList<string> Approval(Request request, string objectName, string author, string language, PlanTotal? total = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        List<string> lines = [];

        // Over the object's limit: the estimator's first line, and his only notification of it (plan/15 §12). The
        // foreman's cards never draw it.
        if (total is { OverLimit: true } over)
        {
            lines.Add(texts.Resolve("materials.approval.over_limit", language, Formats.Money(over.Kopecks, language), Formats.Money(over.LimitKop, language)));
        }

        lines.Add(texts.Resolve("materials.approval.from", language, author, Formats.Time(request.CreatedAt)));

        foreach (RequestItem item in request.Items)
        {
            string flags = string.Empty;
            if (item.OffSheet)
            {
                flags += "  " + texts.Resolve("materials.card.off_sheet", language);
            }

            if (item.OverPlan)
            {
                flags += "  ⚠️";
            }

            if (item.Exhausted)
            {
                flags += "  " + texts.Resolve("materials.card.exhausted", language);
            }

            // Once decided, the card is the record of the decision: each line says what it got (plan/15 §10).
            if (item.RejectedAt is not null)
            {
                flags += " · " + texts.Resolve("materials.approval.line.no", language, item.RejectComment ?? string.Empty);
            }
            else if (item.OrderedAt is not null)
            {
                flags += " · " + (item.ExpectedDate is { } day
                    ? texts.Resolve("materials.approval.line.day", language, Formats.Day(day))
                    : texts.Resolve("materials.approval.line.skip", language));
            }

            lines.Add(texts.Resolve(
                "materials.approval.line",
                language,
                item.LineNo.ToString(CultureInfo.InvariantCulture),
                item.Name,
                Amount(item.QtyOrdered, language),
                item.Unit,
                flags));
        }

        if (total is { Kopecks: > 0 } sum)
        {
            lines.Add(texts.Resolve("materials.approval.total", language, Formats.Money(sum.Kopecks, language))
                + (sum.OffSheet > 0 ? texts.Resolve("materials.approval.total.off", language, sum.OffSheet.ToString(CultureInfo.InvariantCulture)) : string.Empty));
        }

        return lines;
    }

    /// <summary>One line waiting for a date, as the decision flow names it: «1) Цемент М500 — 20 мішок».</summary>
    public string Waiting(RequestItem item, string language)
    {
        ArgumentNullException.ThrowIfNull(item);

        return texts.Resolve(
            "materials.approval.line",
            language,
            item.LineNo.ToString(CultureInfo.InvariantCulture),
            item.Name,
            Amount(item.QtyOrdered, language),
            item.Unit,
            string.Empty);
    }

    /// <summary>
    /// What a request's decision gave each line, one line each: the day it is expected, «дату повідомлять», or why it
    /// is not ordered. The estimator reads it when the flow ends and the foreman in his message (plan/15 §10).
    /// </summary>
    public IReadOnlyList<string> Decided(Request request, string language)
    {
        ArgumentNullException.ThrowIfNull(request);

        List<string> lines = [];
        foreach (RequestItem item in request.Items.OrderBy(static item => item.LineNo))
        {
            if (item.RejectedAt is not null)
            {
                lines.Add(texts.Resolve("materials.decided.no", language, item.Name, item.RejectComment ?? string.Empty));
            }
            else if (item.OrderedAt is not null)
            {
                lines.Add(item.ExpectedDate is { } day
                    ? texts.Resolve("materials.decided.day", language, item.Name, Formats.Day(day))
                    : texts.Resolve("materials.decided.skip", language, item.Name));
            }
        }

        return lines;
    }

    /// <summary>The foreman's message once his request has its dates: the request, every line's day, what to do next.</summary>
    public string DecisionMessage(Request request, string language)
    {
        ArgumentNullException.ThrowIfNull(request);

        bool anyOrdered = request.Items.Any(static item => item.OrderedAt is not null);
        List<string> lines =
        [
            texts.Resolve(anyOrdered ? "materials.notify.decided" : "materials.notify.decided.none", language, request.PublicId),
            .. Decided(request, language),
        ];

        if (anyOrdered)
        {
            lines.Add(texts.Resolve("materials.notify.decided.next", language));
        }

        return string.Join("\n", lines);
    }

    /// <summary>What the uploader of a resource sheet is told: the version, and what it changed.</summary>
    public IReadOnlyList<string> Imported(string objectName, SheetImport import, string language)
    {
        ArgumentNullException.ThrowIfNull(import);

        List<string> lines =
        [
            texts.Resolve(
                "materials.import.done",
                language,
                objectName,
                import.Version.VersionNo.ToString(CultureInfo.InvariantCulture),
                import.Version.Positions.ToString(CultureInfo.InvariantCulture)),
        ];

        if (import.Diff.IsFirst)
        {
            lines.Add(texts.Resolve("materials.import.first", language));
        }
        else if (import.Diff.IsSame)
        {
            lines.Add(texts.Resolve("materials.import.same", language));
        }
        else
        {
            Add(lines, "materials.import.added", import.Diff.Added, language);
            Add(lines, "materials.import.changed", import.Diff.Changed, language);
            Add(lines, "materials.import.vanished", import.Diff.Vanished, language);
        }

        if (import.Skipped > 0 || import.Duplicates > 0)
        {
            lines.Add(texts.Resolve(
                "materials.import.skipped",
                language,
                import.Skipped.ToString(CultureInfo.InvariantCulture),
                import.Duplicates.ToString(CultureInfo.InvariantCulture)));
        }

        return lines;
    }

    /// <summary>At most five of a kind: a discrepancy report is read on a phone, not audited on it.</summary>
    private void Add(List<string> lines, string key, IReadOnlyList<string> items, string language)
    {
        if (items.Count == 0)
        {
            return;
        }

        IEnumerable<string> shown = items.Take(5);
        string more = items.Count > 5
            ? $" … +{(items.Count - 5).ToString(CultureInfo.InvariantCulture)}"
            : string.Empty;
        lines.Add(texts.Resolve(key, language, string.Join("; ", shown) + more));
    }
}

/// <summary>What a request comes to at the sheet's plan prices, and how many of its lines have no price because they are off the sheet.</summary>
/// <param name="Kopecks">Σ quantity × plan price over the sheet lines.</param>
/// <param name="OffSheet">Lines with no position on the sheet.</param>
/// <param name="LimitKop">The object's limit of one request, <c>0</c> for none (plan/15 §12).</param>
public sealed record PlanTotal(long Kopecks, int OffSheet, long LimitKop = 0)
{
    /// <summary>The sum is over the limit — equal to it is not.</summary>
    public bool OverLimit => LimitKop > 0 && Kopecks > LimitKop;
}

/// <summary>What this module calls its records when the platform asks (NOTIFICATIONS §2).</summary>
public static class MaterialsSubjects
{
    public const string Request = "request";

    public const string Delivery = "delivery";
}
