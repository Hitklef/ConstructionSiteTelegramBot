using System.Globalization;
using IBK.Bots.Ai.Invoices;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Flows;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Materials.Infrastructure.Deliveries;

/// <summary>
/// Reading photographed delivery notes (plan/16 §4, §10). Everything of substance already exists: the vision pipeline
/// with its <c>invoice</c> profile shipped with part 11, and <c>materials.extract_invoices</c> (2026-10-07) reads every
/// page of a submission in one call and says which paper each page is. So this is a seam and nothing more — it fetches
/// the pages, runs them, and turns the answer into the module's own words, which is exactly what makes the whole flow
/// testable without a model.
/// </summary>
internal sealed partial class InvoiceRecognition(
    IVision vision,
    IAi ai,
    IFiles files,
    ILogger<InvoiceRecognition> logger) : IInvoiceRecognition
{
    public async Task<RecognizedDelivery> ReadAsync(
        long deliveryId,
        IReadOnlyList<long> fileIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fileIds);

        List<string> pages = [];
        foreach (long fileId in fileIds)
        {
            if (await files.GetAsync(fileId, cancellationToken) is { LocalPath: { Length: > 0 } path } && File.Exists(path))
            {
                pages.Add(path);
            }
        }

        if (pages.Count == 0)
        {
            LogNoPages(logger, deliveryId);
            return RecognizedDelivery.Failed(RecognitionOutcome.Unreadable, "the document has no readable pages");
        }

        using VisionResult seen = await vision.AnalyseAsync(
            new VisionRequest(DocumentProfiles.Invoice, pages, ModuleCodes.Materials),
            cancellationToken);
        if (seen.IsRejected)
        {
            LogRejected(logger, deliveryId, seen.Summary);
            return RecognizedDelivery.Failed(RecognitionOutcome.Unreadable, seen.Summary);
        }

        // Every photograph of the submission in one call; the model says which paper is on which page (plan/16 §10).
        AiResult<RecognizedInvoiceSet> answer = await ai.ExecuteAsync(
            new ExtractInvoicesTask(),
            InvoiceTaskInput.From(seen),
            new AiCall(MaterialsSubjects.Delivery, deliveryId),
            cancellationToken);

        if (!answer.IsSuccess || answer.Output is not { } read)
        {
            AppError error = answer.Error ?? new AppError(AiErrors.CliError, ErrorLevel.Error, "the model returned nothing");
            LogFailed(logger, deliveryId, error.Code, error.Detail);
            return RecognizedDelivery.Failed(
                answer.IsUnavailable ? RecognitionOutcome.Unavailable : RecognitionOutcome.Unreadable,
                error.Detail,
                error.Code);
        }

        if (!read.Readable || read.Documents.Count == 0)
        {
            LogUnreadable(logger, deliveryId);
            return RecognizedDelivery.Failed(RecognitionOutcome.Unreadable, read.Notes);
        }

        List<DeliveryDocumentRead> papers = [];
        List<NewDeliveryLine> lines = [];
        foreach (RecognizedInvoice paper in read.Documents)
        {
            int index = papers.Count;
            DeliveryHeader header = Header(paper, answer.RunId);

            // A paper the model named no pages for is, when it is the only one, every page sent — not page 1 with the
            // rest «не накладна» on the card; one of several is taken to be its own place in the set.
            (int first, int last) = paper.Pages.Count > 0
                ? (paper.Pages.Min(), paper.Pages.Max())
                : read.Documents.Count == 1 ? (1, Math.Max(1, fileIds.Count)) : (index + 1, index + 1);
            papers.Add(new DeliveryDocumentRead(header, first, last));
            lines.AddRange(paper.Items
                .Where(static item => item.Name is { Length: > 0 } && item.Qty > 0)
                .Select(item => new NewDeliveryLine(item.Name, item.Unit, (decimal)item.Qty, item.PriceKop, item.SumKop, index, item.PriceKop is null ? null : PriceSources.Document)));
        }

        // One paper: the submission's header is that paper's, as it always was. Several: each is its own row, and the
        // submission's header says only which run read them.
        DeliveryHeader submission = papers.Count == 1
            ? papers[0].Header
            : new DeliveryHeader(null, null, null, null, answer.RunId);
        return new RecognizedDelivery(RecognitionOutcome.Read, submission, lines, read.Notes) { Documents = papers };
    }

    private static DeliveryHeader Header(RecognizedInvoice paper, long? runId) =>
        new(
            paper.DocNo,
            DateOnly.TryParseExact(paper.DocDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date) ? date : null,
            paper.Supplier,
            paper.TotalDocKop,
            runId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Delivery {DeliveryId}: no page of it is on disk to read")]
    private static partial void LogNoPages(ILogger logger, long deliveryId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Delivery {DeliveryId}: the photo was refused before recognition — {Summary}")]
    private static partial void LogRejected(ILogger logger, long deliveryId, string summary);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Delivery {DeliveryId}: reading failed with {Code} — {Detail}")]
    private static partial void LogFailed(ILogger logger, long deliveryId, string code, string? detail);

    [LoggerMessage(Level = LogLevel.Information, Message = "Delivery {DeliveryId}: the model says this is not a readable delivery note")]
    private static partial void LogUnreadable(ILogger logger, long deliveryId);
}
