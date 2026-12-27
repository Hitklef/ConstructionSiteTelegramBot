namespace IBK.Bots.Expenses.Application.Recognition;

/// <summary>One paid item or service as the model read it: what it was and what it cost.</summary>
/// <param name="Name">The visible description, untranslated and unabbreviated (MTB TASK-009 rule 3).</param>
/// <param name="Price">The line price; several items sharing one price are one line.</param>
/// <param name="Currency">ISO code when visible; <see langword="null"/> when the text named none.</param>
public sealed record RecognizedItem(string Name, decimal Price, string? Currency);

/// <summary>
/// What the model made of a submission (plan/13 §4): the items, the vendor and date when a receipt showed them, the
/// printed grand total for the consistency check, how sure it is, and — when something is missing — the question to
/// put to the person in their own language. The same record comes back from the text task and the receipt task; the
/// module does not care which road it travelled.
/// </summary>
/// <param name="Items">The paid items; empty when nothing with a price was found.</param>
/// <param name="Vendor">Who was paid, when a receipt says.</param>
/// <param name="ExpenseDate">The date on the receipt or in the text; the module falls back to the day it was received.</param>
/// <param name="ReceiptTotal">The grand total printed on the receipt; <see langword="null"/> for plain text.</param>
/// <param name="Confidence">0–1, the model's own estimate, clamped.</param>
/// <param name="MissingFields">What the model could not find and needs (<c>materials</c>, <c>currency</c>…).</param>
/// <param name="ClarificationMessage">The question for the person, in their language; <see langword="null"/> when nothing is missing.</param>
/// <param name="ClarificationExample">An example answer built from what was recognised, for the person to edit.</param>
public sealed record RecognizedExpense(
    IReadOnlyList<RecognizedItem> Items,
    string? Vendor,
    DateOnly? ExpenseDate,
    decimal? ReceiptTotal,
    double Confidence,
    IReadOnlyList<string> MissingFields,
    string? ClarificationMessage,
    string? ClarificationExample)
{
    /// <summary>
    /// Whether the person has to be asked before anything can be prepared: no priced item at all, or a field the
    /// model flagged as missing that the module cannot fill in itself (a date it can; a currency it can default).
    /// </summary>
    public bool NeedsClarification =>
        Items.Count == 0
        || MissingFields.Any(static missing => missing is "materials" or "items" or "price" or "amount" or "total_cost");
}
