using IBK.Bots.Materials.Application.Abstractions;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// What the model would read from a photographed delivery note, arranged by the test — the materials suite's own
/// fake, enough of it for the whole-system walks: the vision pipeline and the Claude CLI are not in this process.
/// </summary>
internal sealed class FakeInvoiceRecognition : IInvoiceRecognition
{
    private readonly Queue<RecognizedDelivery> _answers = new();

    /// <summary>The answer to the next document: a header and its lines.</summary>
    public FakeInvoiceRecognition Reads(
        string? docNo,
        DateOnly? docDate,
        string? supplier,
        long? totalDocKop,
        params (string Name, string? Unit, decimal Qty, long? PriceKop, long? SumKop)[] lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        _answers.Enqueue(new RecognizedDelivery(
            RecognitionOutcome.Read,
            new DeliveryHeader(docNo, docDate, supplier, totalDocKop, null),
            [.. lines.Select(static line => new NewDeliveryLine(line.Name, line.Unit, line.Qty, line.PriceKop, line.SumKop))],
            null));

        return this;
    }

    public Task<RecognizedDelivery> ReadAsync(long deliveryId, IReadOnlyList<long> fileIds, CancellationToken cancellationToken = default) =>
        Task.FromResult(_answers.Count > 0
            ? _answers.Dequeue()
            : RecognizedDelivery.Failed(RecognitionOutcome.Unreadable, "the test arranged no answer"));
}
