using IBK.Bots.Materials.Application.Abstractions;

namespace IBK.Bots.Materials.Infrastructure.Deliveries;

/// <summary>One line of the request on the form «📦 Що прийшло» (plan/16 §11): which, and how much of it arrived.</summary>
/// <param name="RequestItemId">The request line.</param>
/// <param name="Qty">How much arrived.</param>
public sealed record DeliveryFormPick(long RequestItemId, decimal Qty);

/// <summary>A line the form added — what arrived that the request did not ask for.</summary>
/// <param name="Name">What it is, as the foreman wrote it.</param>
/// <param name="Qty">How much.</param>
/// <param name="Unit">In what, from the list.</param>
/// <param name="SumKop">The whole line's money as the paper says it, when the foreman typed it.</param>
/// <param name="InsteadOfItemId">The request line this came instead of, when the foreman said so.</param>
public sealed record DeliveryFormLine(string Name, decimal Qty, string Unit, long? SumKop, long? InsteadOfItemId);

/// <summary>What became of a form: refused with a reason, posted on its own, or handed to the estimator.</summary>
/// <param name="Delivery">The document, when one was written.</param>
/// <param name="Problem">Why nothing was written, in the person's language; null when something was.</param>
/// <param name="IsPosted">The rule of the rails held: the document is posted.</param>
public sealed record DeliveryFormOutcome(Delivery? Delivery, string? Problem, bool IsPosted)
{
    public static DeliveryFormOutcome Refused(string problem) => new(null, problem, false);

    public static DeliveryFormOutcome Posted(Delivery delivery) => new(delivery, null, true);

    public static DeliveryFormOutcome Handed(Delivery delivery) => new(delivery, null, false);
}
