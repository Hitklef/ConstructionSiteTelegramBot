namespace IBK.Bots.Materials.Domain;

/// <summary>
/// What has happened to one position of a request (DB_SCHEMA §4, <c>v_request_items</c>). It is never
/// stored: a row records the facts — approved at, rejected at, ordered at, cancelled at, how much has arrived — and
/// the status is read off them, so a status can never disagree with the trail underneath it.
/// </summary>
public static class RequestStatuses
{
    /// <summary>Waiting for the office to look at it.</summary>
    public const string New = "new";

    /// <summary>The office said yes; nobody has ordered it yet.</summary>
    public const string Approved = "approved";

    /// <summary>Ordered from a supplier, usually with a date it is expected on.</summary>
    public const string Ordered = "ordered";

    /// <summary>Some of it has arrived.</summary>
    public const string Partial = "partial";

    /// <summary>All of it has arrived.</summary>
    public const string Done = "done";

    /// <summary>The office said no, with a reason.</summary>
    public const string Rejected = "rejected";

    /// <summary>Taken back by the foreman before anything happened to it.</summary>
    public const string Cancelled = "cancelled";

    /// <summary>The order the statuses are drawn in on «📋 Стан заявок» — what needs attention first.</summary>
    public static readonly string[] Display = [New, Approved, Ordered, Partial, Done, Rejected, Cancelled];

    public static bool IsKnown(string? status) =>
        status is New or Approved or Ordered or Partial or Done or Rejected or Cancelled;

    /// <summary>A foreman may still take back what nobody has acted on (plan/15 §4, release 1).</summary>
    public static bool CanCancel(string? status) => status is New or Approved;

    /// <summary>Nothing more will happen to it.</summary>
    public static bool IsClosed(string? status) => status is Done or Rejected or Cancelled;

    /// <summary>
    /// A delivery note may still be attached to it (plan/16 §4). <c>done</c> is here on purpose: a supplier who
    /// delivers the rest of an order the day after it was closed is a lorry at a gate, not an error, and the office
    /// would rather see a surplus line than a foreman with nowhere to put the paper.
    /// </summary>
    public static bool IsOpenForDelivery(string? status) => status is Approved or Ordered or Partial or Done;

    /// <summary>
    /// The precedence: a refusal outranks everything, then a withdrawal, then what arrived,
    /// then what was ordered, then what was approved. Read the row and say where it stands.
    /// </summary>
    public static string Of(RequestItemFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        if (facts.RejectedAt is not null)
        {
            return Rejected;
        }

        if (facts.CancelledAt is not null)
        {
            return Cancelled;
        }

        if (facts.QtyDelivered >= facts.QtyOrdered && facts.QtyDelivered > 0)
        {
            return Done;
        }

        // Closed by hand with less than was ordered (plan/15 §10): nothing more will come, so it is done.
        if (facts.ClosedAt is not null)
        {
            return Done;
        }

        if (facts.QtyDelivered > 0)
        {
            return Partial;
        }

        if (facts.OrderedAt is not null)
        {
            return Ordered;
        }

        return facts.ApprovedAt is not null ? Approved : New;
    }

    /// <summary>
    /// The one status of a whole request: the worst of its items, in the order of <see cref="Display"/>, ignoring
    /// the ones nobody is waiting for. A request whose every item is closed takes the best of those, so a foreman
    /// does not see «відхилено» over a request that was mostly delivered — he sees it on the line that was.
    /// </summary>
    public static string Worst(IEnumerable<string> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        string? best = null;
        foreach (string status in items)
        {
            int rank = Array.IndexOf(Display, status);
            if (rank < 0)
            {
                continue;
            }

            if (best is null || rank < Array.IndexOf(Display, best))
            {
                best = status;
            }
        }

        return best ?? New;
    }
}

/// <summary>What the row of a request item records; <see cref="RequestStatuses.Of"/> turns it into a status.</summary>
/// <param name="QtyOrdered">How much was asked for.</param>
/// <param name="QtyDelivered">How much of it has been posted from deliveries (part 16); zero until then.</param>
/// <param name="ApprovedAt">When the office approved it.</param>
/// <param name="RejectedAt">When the office refused it.</param>
/// <param name="OrderedAt">When somebody ordered it from a supplier.</param>
/// <param name="CancelledAt">When the foreman took it back.</param>
/// <param name="ClosedAt">When the estimator or an administrator closed it by hand (plan/15 §10).</param>
public sealed record RequestItemFacts(
    decimal QtyOrdered,
    decimal QtyDelivered = 0,
    DateTimeOffset? ApprovedAt = null,
    DateTimeOffset? RejectedAt = null,
    DateTimeOffset? OrderedAt = null,
    DateTimeOffset? CancelledAt = null,
    DateTimeOffset? ClosedAt = null);
