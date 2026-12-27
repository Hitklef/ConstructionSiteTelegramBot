using IBK.Bots.Ai.Invoices;
using IBK.Bots.Ai.Tasks;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;

namespace IBK.Bots.Ai.Tests.Tasks;

/// <summary>
/// Several papers on one set of photographs (plan/16 §10, 2026-10-07): the model says which pages are which paper,
/// and the code does each paper's arithmetic exactly as for one.
/// </summary>
public sealed class ExtractInvoicesTaskTests
{
    private static readonly ExtractInvoicesTask Task = new();

    [Fact]
    public void ThePromptIsItsOwnVersionedTemplateAndCarriesThePages()
    {
        PromptRegistry registry = new();

        string template = registry.Template(Task);

        Assert.Equal(".Prompts.materials.extract_invoices.v1.md", PromptRegistry.ResourceSuffix(Task));
        Assert.Contains("кілька різних накладних", template, StringComparison.Ordinal);

        string prompt = Task.BuildPrompt(template, new InvoiceTaskInput([VisionPage.Failed("/data/inbox/b.png", VisionCodes.OcrTimeout)], ["/tmp/ibk-vision/x/p0.model.png"]));
        Assert.Contains("Сторінка 1 — OCR: немає (vision.ocr_timeout)", prompt, StringComparison.Ordinal);
        Assert.Contains("- /tmp/ibk-vision/x/p0.model.png", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoPapersAreTwoDocumentsEachWithItsPagesAndItsOwnArithmetic()
    {
        Result<RecognizedInvoiceSet> parsed = Task.Parse(
            """
            {"readable":true,
             "documents":[
               {"pages":[1,2],"doc_no":"РН-4512","doc_date":"05.10.2026","supplier":"ТОВ Будпостач","prices_include_vat":true,
                "total":1250,"total_with_vat":null,
                "items":[{"name":"Цемент М500","unit":"мішок","qty":20,"price":50,"sum":1000},
                         {"name":"Разом","unit":null,"qty":0,"price":null,"sum":1000}]},
               {"pages":[3],"doc_no":"77","doc_date":"2026-10-05","supplier":"ФОП Коваль","prices_include_vat":false,
                "total":100,"total_with_vat":120,
                "items":[{"name":"Цвяхи","unit":"кг","qty":2,"price":50,"sum":100}]}],
             "notes":"фото 4 — не накладна"}
            """,
            new InvoiceTaskInput([], []));

        Assert.True(parsed.IsSuccess);
        RecognizedInvoiceSet set = parsed.Value;
        Assert.True(set.Readable);
        Assert.Equal("фото 4 — не накладна", set.Notes);
        Assert.Equal(2, set.Documents.Count);

        RecognizedInvoice first = set.Documents[0];
        Assert.Equal(("РН-4512", "2026-10-05", "ТОВ Будпостач"), (first.DocNo, first.DocDate, first.Supplier));
        Assert.Equal([1, 2], first.Pages);
        Assert.Single(first.Items); // the «Разом» footer is not a line
        Assert.Equal((100_000L, 125_000L), (first.RowsTotalKop, first.TotalDocKop)); // 1 000 against 1 250 — the card says so

        RecognizedInvoice second = set.Documents[1];
        Assert.Equal([3], second.Pages);
        Assert.True(second.VatRecalculated);
        Assert.Equal(12000L, second.Items[0].SumKop);
        Assert.Equal(second.TotalDocKop, second.RowsTotalKop);
    }

    [Fact]
    public void NoReadablePaperIsAnAnswerNotAFailure()
    {
        Result<RecognizedInvoiceSet> parsed = Task.Parse("""{"readable":false,"documents":[],"notes":"розмите фото"}""", new InvoiceTaskInput([], []));

        Assert.True(parsed.IsSuccess);
        Assert.False(parsed.Value.Readable);
        Assert.Empty(parsed.Value.Documents);
    }

    /// <summary>A model that answered in the one-paper shape anyway is still read: one document, no pages named.</summary>
    [Fact]
    public void TheOnePaperShapeIsReadAsOneDocument()
    {
        Result<RecognizedInvoiceSet> parsed = Task.Parse(
            """{"readable":true,"doc_no":"1","doc_date":"2026-10-05","supplier":"ТОВ Х","prices_include_vat":true,"total":10,"total_with_vat":null,"items":[{"name":"A","unit":"шт","qty":1,"price":10,"sum":10}],"notes":null}""",
            new InvoiceTaskInput([], []));

        RecognizedInvoice only = Assert.Single(parsed.Value.Documents);
        Assert.Equal("1", only.DocNo);
        Assert.Empty(only.Pages);
    }

    [Fact]
    public void NotJsonIsInvalidOutput()
    {
        Result<RecognizedInvoiceSet> parsed = Task.Parse("<html>", new InvoiceTaskInput([], []));

        Assert.False(parsed.IsSuccess);
        Assert.Equal(AiErrors.InvalidOutput, parsed.Error.Code);
    }
}
