namespace IBK.Bots.Materials.Application.Abstractions;

/// <summary>How a document's reading ended.</summary>
public enum RecognitionOutcome
{
    /// <summary>It was read; <see cref="RecognizedDelivery.Lines"/> is what it says.</summary>
    Read,

    /// <summary>The photograph is not a delivery note, or cannot be read from — the person is told what to send.</summary>
    Unreadable,

    /// <summary>Nothing was wrong with it; the model or the vision pipeline was unavailable. Try again later.</summary>
    Unavailable,
}

/// <summary>What a read delivery note says.</summary>
/// <param name="Outcome">How the reading ended.</param>
/// <param name="Header">Its number, date, supplier and total.</param>
/// <param name="Lines">Its lines, in the order of the document.</param>
/// <param name="Notes">What the model found unclear, when it said.</param>
public sealed record RecognizedDelivery(
    RecognitionOutcome Outcome,
    DeliveryHeader Header,
    IReadOnlyList<NewDeliveryLine> Lines,
    string? Notes)
{
    /// <summary>The platform's error code behind an <see cref="RecognitionOutcome.Unavailable"/> — what says whether a retry can help.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>
    /// The papers the photographs turned out to be (plan/16 §10); <see cref="Lines"/> say which is theirs. Empty means
    /// one paper — <see cref="Header"/>.
    /// </summary>
    public IReadOnlyList<DeliveryDocumentRead> Documents { get; init; } = [];

    public static RecognizedDelivery Failed(RecognitionOutcome outcome, string? notes = null, string? errorCode = null) =>
        new(outcome, new DeliveryHeader(null, null, null, null, null), [], notes) { ErrorCode = errorCode };
}

/// <summary>
/// Reading photographed delivery notes (plan/16 §4, §10). The pipeline itself is the platform's — the vision profile of
/// part 11 and the AI task <c>materials.extract_invoices</c> — so this is the seam that lets the module be tested
/// without either.
/// </summary>
public interface IInvoiceRecognition
{
    /// <summary>Reads the stored pages of a document.</summary>
    Task<RecognizedDelivery> ReadAsync(long deliveryId, IReadOnlyList<long> fileIds, CancellationToken cancellationToken = default);
}
