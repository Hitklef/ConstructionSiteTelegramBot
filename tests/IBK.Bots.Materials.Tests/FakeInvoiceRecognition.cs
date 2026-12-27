using IBK.Bots.Materials.Application.Abstractions;

namespace IBK.Bots.Materials.Tests;

/// <summary>
/// What a photographed delivery note "says". <see cref="IInvoiceRecognition"/> exists exactly so that this can be
/// substituted: the pipeline behind it — the quality gate, Tesseract, the model — is part 11's and is tested there,
/// and repeating it here would make every test of the matching, the cards and the office's decision depend on a
/// JPEG. So the tests of this module say what the paper says and then ask what the bot does about it.
/// </summary>
internal sealed class FakeInvoiceRecognition : IInvoiceRecognition
{
    private readonly Queue<RecognizedDelivery> _answers = new();

    /// <summary>What the last call was asked to read, so a test can check the pages reached it.</summary>
    public List<(long DeliveryId, IReadOnlyList<long> Files)> Calls { get; } = [];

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

    /// <summary>
    /// The answer to a submission of several papers (plan/16 §10): each with its own header and pages, and its lines.
    /// The submission's header is the one paper's when there is one, and carries nothing otherwise — as the real
    /// recognition does.
    /// </summary>
    public FakeInvoiceRecognition ReadsPapers(params Paper[] papers)
    {
        ArgumentNullException.ThrowIfNull(papers);

        List<NewDeliveryLine> lines = [];
        List<DeliveryDocumentRead> documents = [];
        for (int index = 0; index < papers.Length; index++)
        {
            Paper paper = papers[index];
            DeliveryHeader header = new(paper.DocNo, paper.DocDate, paper.Supplier, paper.TotalDocKop, null);
            documents.Add(new DeliveryDocumentRead(header, paper.FirstPage, paper.LastPage));
            lines.AddRange(paper.Lines.Select(line => new NewDeliveryLine(line.Name, line.Unit, line.Qty, line.PriceKop, line.SumKop, index)));
        }

        _answers.Enqueue(new RecognizedDelivery(
            RecognitionOutcome.Read,
            papers.Length == 1 ? documents[0].Header : new DeliveryHeader(null, null, null, null, null),
            lines,
            null)
        {
            Documents = documents,
        });

        return this;
    }

    /// <summary>The photograph is a thumb: nothing more will come of it however often it is tried.</summary>
    public FakeInvoiceRecognition Unreadable(string why = "a photograph of a thumb")
    {
        _answers.Enqueue(RecognizedDelivery.Failed(RecognitionOutcome.Unreadable, why));
        return this;
    }

    /// <summary>The model is down or out of budget; the document is fine and the job should be tried again.</summary>
    public FakeInvoiceRecognition Unavailable(string why = "the model is unavailable", string? errorCode = null)
    {
        _answers.Enqueue(RecognizedDelivery.Failed(RecognitionOutcome.Unavailable, why, errorCode));
        return this;
    }

    /// <summary>One paper of a submission, as <see cref="ReadsPapers"/> takes it.</summary>
    public sealed record Paper(
        string? DocNo,
        DateOnly? DocDate,
        string? Supplier,
        long? TotalDocKop,
        int FirstPage,
        int LastPage,
        IReadOnlyList<(string Name, string? Unit, decimal Qty, long? PriceKop, long? SumKop)> Lines);

    public Task<RecognizedDelivery> ReadAsync(long deliveryId, IReadOnlyList<long> fileIds, CancellationToken cancellationToken = default)
    {
        Calls.Add((deliveryId, fileIds));
        return Task.FromResult(_answers.Count > 0
            ? _answers.Dequeue()
            : RecognizedDelivery.Failed(RecognitionOutcome.Unreadable, "the test arranged no answer"));
    }
}
