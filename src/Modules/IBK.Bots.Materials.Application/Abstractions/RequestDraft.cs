using IBK.Bots.Materials.Domain;

namespace IBK.Bots.Materials.Application.Abstractions;

/// <summary>What one line of a draft turned out to be once the sheet had been consulted.</summary>
public enum DraftLineKind
{
    /// <summary>A position of the current sheet, with its real name, unit and balance.</summary>
    Position,

    /// <summary>A number the current sheet does not have — ❓, and the foreman decides what to do.</summary>
    Unknown,

    /// <summary>Something not on the sheet at all — 🔴, allowed, flagged.</summary>
    Written,
}

/// <summary>
/// One line of a request as the confirmation card draws it (plan/15 §4). The card is the only place a foreman can
/// still catch a mistake cheaply, so every line carries what it resolved to, how much is left of it, and the one
/// thing wrong with it if anything is.
/// </summary>
/// <param name="Kind">What it resolved to.</param>
/// <param name="ResourceItemId">The sheet position, when it is one.</param>
/// <param name="PosNo">Its number, as written.</param>
/// <param name="Name">What it is; for an unknown number, null until the foreman says.</param>
/// <param name="Unit">Its unit; null when a written line did not say and nobody has been asked yet.</param>
/// <param name="Qty">How much.</param>
/// <param name="QtyLeft">What the sheet leaves of it, for a position.</param>
/// <param name="PricePlanKop">Its planned unit price, for a position.</param>
/// <param name="RawText">What the foreman actually wrote, for a written line.</param>
/// <param name="Problem">A duplicate number or an impossible quantity.</param>
public sealed record DraftLine(
    DraftLineKind Kind,
    long? ResourceItemId,
    string? PosNo,
    string? Name,
    string? Unit,
    decimal Qty,
    decimal? QtyLeft,
    long? PricePlanKop,
    string? RawText,
    RequestLineProblem Problem)
{
    /// <summary>🔴 nothing on the sheet answers to it.</summary>
    public bool OffSheet => Kind == DraftLineKind.Written;

    /// <summary>⚠️ more than the sheet leaves — allowed, and said out loud.</summary>
    public bool OverPlan => QtyLeft is { } left && Qty > left;

    /// <summary>⛔ the estimator marked the position as run out (plan/15 §14) — allowed, flagged, and theirs to decide.</summary>
    public bool Exhausted { get; init; }

    /// <summary>The unit it will be stored with; a written line with no unit is «шт» once the foreman confirms.</summary>
    public string UnitOrDefault => string.IsNullOrWhiteSpace(Unit) ? "шт" : Unit;

    public NewRequestItem ToItem()
    {
        // A written line is whatever the person wrote; the column holds three hundred characters (DB_SCHEMA §4), and
        // a name longer than that is cut rather than refused at the write, after the person has already confirmed it.
        string name = Name ?? RawText ?? string.Empty;
        return new(
            ResourceItemId,
            PosNo,
            name.Length > ResourceSheet.MaximumNameLength ? name[..ResourceSheet.MaximumNameLength] : name,
            UnitOrDefault,
            Qty,
            OffSheet,
            OverPlan,
            Exhausted);
    }
}

/// <summary>
/// What the foreman wrote, resolved against the object's current sheet — without a
/// cache and without a database call per line. The two lookups it needs (the named positions and their balances)
/// are handed in, so this stays a pure function and the tests read like a table.
/// </summary>
public static class RequestDraft
{
    /// <summary>The most lines one request may hold; beyond this it is a spreadsheet, not a message.</summary>
    public const int MaximumLines = 50;

    /// <summary>
    /// Resolves the parsed message into the lines of a card. One line past <see cref="MaximumLines"/> is resolved
    /// too, so the caller can tell a message that is too long from one exactly as long as allowed: until 2026-09-28
    /// the fiftieth line was the last one read, and a request of exactly fifty was refused as too long.
    /// </summary>
    /// <param name="lines">What <see cref="RequestText.Parse"/> made of the message.</param>
    /// <param name="positions">The sheet positions whose numbers were named, by number.</param>
    /// <param name="balances">What is left of each of those positions, by position id.</param>
    public static IReadOnlyList<DraftLine> Resolve(
        IReadOnlyList<RequestLine> lines,
        IReadOnlyDictionary<string, ResourceItem> positions,
        IReadOnlyDictionary<long, ResourceBalance> balances)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(balances);

        List<DraftLine> resolved = new(lines.Count);
        foreach (RequestLine line in lines.Take(MaximumLines + 1))
        {
            resolved.Add(line.Kind == RequestLineKind.Numbered
                ? Numbered(line, positions, balances)
                : Written(line));
        }

        return resolved;
    }

    /// <summary>
    /// A request asked again (🔁 Повторити останню, plan/15 §11 item 8): every line as it was sent — the quantity then —
    /// with the name, unit, price and balance the sheet has now. A line whose position has left the sheet comes back as
    /// a written line, 🔴, so the card says so; a line that was written stays written.
    /// </summary>
    /// <param name="items">The lines of the request being repeated.</param>
    /// <param name="positions">The current sheet's positions, by number.</param>
    /// <param name="balances">What is left of each, by position id.</param>
    public static IReadOnlyList<DraftLine> Repeat(
        IReadOnlyList<RequestItem> items,
        IReadOnlyDictionary<string, ResourceItem> positions,
        IReadOnlyDictionary<long, ResourceBalance> balances)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(balances);

        List<DraftLine> lines = new(items.Count);
        foreach (RequestItem item in items.OrderBy(static item => item.LineNo).Take(MaximumLines))
        {
            if (item.PosNo is { Length: > 0 } number && positions.TryGetValue(number, out ResourceItem? position))
            {
                decimal left = balances.TryGetValue(position.Id, out ResourceBalance? balance) ? balance.QtyLeft : position.QtyPlan;
                lines.Add(new DraftLine(
                    DraftLineKind.Position, position.Id, position.PosNo, position.Name, position.Unit, item.QtyOrdered, left, position.PricePlanKop, null, RequestLineProblem.None)
                {
                    Exhausted = position.IsExhausted,
                });
                continue;
            }

            lines.Add(new DraftLine(DraftLineKind.Written, null, null, item.Name, item.Unit, item.QtyOrdered, null, null, item.Name, RequestLineProblem.None));
        }

        return lines;
    }

    private static DraftLine Numbered(
        RequestLine line,
        IReadOnlyDictionary<string, ResourceItem> positions,
        IReadOnlyDictionary<long, ResourceBalance> balances)
    {
        if (!positions.TryGetValue(line.PosNo!, out ResourceItem? position))
        {
            return new DraftLine(
                DraftLineKind.Unknown, null, line.PosNo, null, null, line.Qty, null, null, null, line.Problem);
        }

        decimal left = balances.TryGetValue(position.Id, out ResourceBalance? balance)
            ? balance.QtyLeft
            : position.QtyPlan;

        // «6 500 кг» against armature planned in tonnes is five hundred tonnes on the card unless somebody stops it
        // here: a unit written beside a number has to be the sheet's.
        RequestLineProblem problem = line.Unit is { } written && !RequestText.SameUnit(written, position.Unit)
            ? line.Problem | RequestLineProblem.Unit
            : line.Problem;

        return new DraftLine(
            DraftLineKind.Position,
            position.Id,
            position.PosNo,
            position.Name,
            position.Unit,
            line.Qty,
            left,
            position.PricePlanKop,
            null,
            problem)
        {
            Exhausted = position.IsExhausted,
        };
    }

    private static DraftLine Written(RequestLine line)
    {
        (string name, decimal qty, string? unit) = RequestText.ReadWritten(line.Text ?? string.Empty);
        return new DraftLine(
            DraftLineKind.Written, null, null, name.Length > 0 ? name : null, unit, qty, null, null, line.Text, line.Problem);
    }
}
