namespace IBK.Bots.Materials.Infrastructure.Deliveries;

/// <summary>
/// What a «change» verdict on a delivery line carries (plan/25 §4: a module's data travels in
/// <c>ItemVerdict.Changes</c>, in the module's own shape), as the estimator's correction (✏️, plan/17 §10) and the
/// office tests write it. A verdict whose item id is zero or less is a line the estimator typed in — the model missed
/// it, or could not be reached — and carries its name and unit as well.
/// </summary>
public static class DeliveryChanges
{
    /// <summary>The request line it is counted against.</summary>
    public const string RequestItem = "request_item_id";

    /// <summary>How much arrived, invariant: <c>12.5</c>.</summary>
    public const string Qty = "qty";

    /// <summary>The unit price in kopecks, VAT included.</summary>
    public const string Price = "price_kop";

    /// <summary><c>1</c> for an analogue of what was ordered, <c>0</c> for the thing itself; absent leaves it as it was.</summary>
    public const string Substitution = "substitution";

    /// <summary>A typed-in line's name, as the paper has it.</summary>
    public const string Name = "name";

    /// <summary>A typed-in line's unit; the request line's when absent.</summary>
    public const string Unit = "unit";
}

/// <summary>One request line a delivery line may be counted against — a choice on the correction form (plan/17 §10).</summary>
/// <param name="RequestItemId">The request line.</param>
/// <param name="RequestPublicId">Its request: <c>SON-00045</c>.</param>
/// <param name="Name">What was asked for.</param>
/// <param name="Unit">In what.</param>
/// <param name="Left">How much of it is still owed.</param>
public sealed record DeliveryLineOption(long RequestItemId, string RequestPublicId, string Name, string Unit, decimal Left);
