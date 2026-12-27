using System.Text.Json;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;

namespace IBK.Bots.Ai.Invoices;

/// <summary>
/// <c>materials.extract_invoices</c> (plan/16 §10, 2026-10-07): every delivery note on a set of photographs, each with
/// its header, lines, totals and the pages it is on. A foreman photographs what arrived — one paper over several pages,
/// or several papers at once — and sends it as one submission; the model says which page belongs to which paper, and
/// the code does the arithmetic per paper (kopecks, dates, VAT) in <see cref="RecognizedInvoice"/>.
/// </summary>
public sealed class ExtractInvoicesTask : IAiTask<InvoiceTaskInput, RecognizedInvoiceSet>
{
    public const string TaskCode = "materials.extract_invoices";

    public string Code => TaskCode;

    public string ModuleCode => ModuleCodes.Materials;

    public int PromptVersion => 1;

    public string Schema => """
        {
          "type": "object",
          "additionalProperties": false,
          "properties": {
            "readable": { "type": "boolean", "description": "false — на фото немає жодної читабельної видаткової накладної" },
            "documents": {
              "type": "array",
              "description": "кожна окрема накладна — окремий елемент; кілька сторінок однієї накладної — один елемент",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "properties": {
                  "pages": { "type": "array", "items": { "type": "integer" }, "description": "номери фото (з 1), на яких ця накладна" },
                  "doc_no": { "type": ["string", "null"], "description": "номер накладної як у документі, без слова №" },
                  "doc_date": { "type": ["string", "null"], "description": "дата документа у форматі YYYY-MM-DD" },
                  "supplier": { "type": ["string", "null"], "description": "постачальник (продавець), коротко: форма власності і назва" },
                  "prices_include_vat": { "type": ["boolean", "null"], "description": "true — ціни і суми рядків уже з ПДВ; false — без ПДВ, ПДВ окремим рядком" },
                  "total": { "type": ["number", "null"], "description": "підсумок документа у тих самих одиницях, що й рядки" },
                  "total_with_vat": { "type": ["number", "null"], "description": "«Всього з ПДВ», якщо в документі є; інакше null" },
                  "items": {
                    "type": "array",
                    "items": {
                      "type": "object",
                      "additionalProperties": false,
                      "properties": {
                        "name": { "type": "string", "description": "найменування дослівно" },
                        "unit": { "type": ["string", "null"], "description": "одиниця виміру як у документі" },
                        "qty": { "type": "number" },
                        "price": { "type": ["number", "null"], "description": "ціна за одиницю" },
                        "sum": { "type": ["number", "null"], "description": "сума рядка як у документі" }
                      },
                      "required": ["name", "unit", "qty", "price", "sum"]
                    }
                  }
                },
                "required": ["pages", "doc_no", "doc_date", "supplier", "prices_include_vat", "total", "total_with_vat", "items"]
              }
            },
            "notes": { "type": ["string", "null"], "description": "що було нечітко або незвично; яке фото — не накладна; коротко" }
          },
          "required": ["readable", "documents", "notes"]
        }
        """;

    public string BuildPrompt(string promptTemplate, InvoiceTaskInput input) => InvoicePrompt.Build(promptTemplate, input);

    public IReadOnlyList<string> Attachments(InvoiceTaskInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.Images;
    }

    public Result<RecognizedInvoiceSet> Parse(string json, InvoiceTaskInput input)
    {
        try
        {
            return InvoicePayload.ParseSet(json);
        }
        catch (JsonException exception)
        {
            return new AppError(AiErrors.InvalidOutput, ErrorLevel.Error, "the invoices payload is not the JSON the schema describes: " + exception.Message) { Cause = exception };
        }
    }
}
