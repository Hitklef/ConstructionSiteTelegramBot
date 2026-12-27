using System.Globalization;
using System.Text;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Expenses.Application.Abstractions;
using IBK.Bots.Expenses.Application.Recognition;

namespace IBK.Bots.Expenses.Infrastructure.Recognition;

/// <summary>What either task is given: the request, and — for a photo — what the vision pipeline read and may show the model.</summary>
/// <param name="Request">The submission as the job built it.</param>
/// <param name="Ocr">The pages the vision pipeline read; empty for text.</param>
/// <param name="Images">The files the model is to read; empty when OCR was good enough or there was no photo.</param>
internal sealed record RecognitionInput(RecognitionRequest Request, IReadOnlyList<VisionPage> Ocr, IReadOnlyList<string> Images);

/// <summary>
/// The two tasks of plan/11 §4 as one class with two codes: the same schema, the same parsing, the same request part
/// of the prompt — only the template differs (<c>parse_text.v1.md</c>, <c>extract_receipt.v2.md</c>) and the receipt
/// one gets the OCR text and the images. Version 2 of the receipt task is the contract without a spreadsheet
/// (<see cref="RecognitionContract"/>).
/// </summary>
internal sealed class RecognitionTask(string code, int promptVersion) : IAiTask<RecognitionInput, RecognizedExpense>
{
    public const string ParseTextCode = "expenses.parse_text";

    public const string ExtractReceiptCode = "expenses.extract_receipt";

    public static RecognitionTask ParseText { get; } = new(ParseTextCode, 1);

    public static RecognitionTask ExtractReceipt { get; } = new(ExtractReceiptCode, 2);

    public string Code => code;

    public string ModuleCode => ModuleCodes.Expenses;

    public int PromptVersion => promptVersion;

    public string Schema => RecognitionContract.Schema;

    public string BuildPrompt(string promptTemplate, RecognitionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        StringBuilder prompt = new(promptTemplate);
        prompt.Append("\n\n");
        RecognitionRequest request = input.Request;
        prompt.Append("User language: ").Append(request.Language).Append(" (uk = Ukrainian, en = English, ru = Russian). Write clarification_message and clarification_example in this language.\n");
        prompt.Append("Received on: ").Append(request.ReceivedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(" (do not use it as expense_date).\n");
        prompt.Append(code == ParseTextCode ? "Message text: " : "Caption: ").Append(request.Text ?? "(empty)").Append('\n');

        if (request.Prior is { } prior)
        {
            prompt.Append("\nPreviously recognised data (JSON): ").Append(prior.ToJson()).Append('\n');
            IReadOnlyList<string> answers = prior.Answers ?? [];
            IReadOnlyList<string> asked = prior.Asked ?? [];
            for (int index = 0; index < answers.Count; index++)
            {
                if (index < asked.Count && asked[index].Length > 0)
                {
                    prompt.Append("The bot asked: ").Append(asked[index]).Append('\n');
                }

                prompt.Append("The user answered or corrected: ").Append(answers[index]).Append('\n');
            }

            if (prior.Question is { Length: > 0 } question)
            {
                prompt.Append("The bot asked: ").Append(question).Append(" (not answered yet)\n");
            }

            prompt.Append("Return the final data after applying the answers (rule about previously recognised data).\n");
        }

        if (input.Ocr.Count > 0)
        {
            prompt.Append("\nReceipt OCR preprocessing results:\n");
            for (int index = 0; index < input.Ocr.Count; index++)
            {
                VisionPage page = input.Ocr[index];
                prompt.Append(CultureInfo.InvariantCulture, $"OCR page {index + 1}: quality={(page.IsUsable ? "usable" : "weak")}; mean_word_confidence={(page.MeanConfidence is { } mean ? mean.ToString("0", CultureInfo.InvariantCulture) : "n/a")}; price_lines={page.PriceLikeLines}; receipt_total_from_ocr={(page.Total is { } total ? total.ToString("0.##", CultureInfo.InvariantCulture) : "not found")}; failure={page.FailureCode ?? "(none)"}.\n");
                if (page.HasText)
                {
                    prompt.Append("OCR text:\n```\n").Append(page.Text).Append("\n```\n");
                }
            }
        }

        if (input.Images.Count > 0)
        {
            prompt.Append("\nReadable receipt image paths. Inspect these files with the Read tool before returning JSON; the image is authoritative:\n");
            foreach (string image in input.Images)
            {
                prompt.Append("- ").Append(image).Append('\n');
            }
        }
        else if (code == ExtractReceiptCode)
        {
            prompt.Append("\nReadable receipt image paths: none — work from the OCR text.\n");
        }

        prompt.Append("\nReturn only the final JSON object. Do not edit files. Do not run shell commands. Do not include Markdown fences.");
        return prompt.ToString();
    }

    public IReadOnlyList<string> Attachments(RecognitionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.Images;
    }

    public Result<RecognizedExpense> Parse(string json, RecognitionInput input)
    {
        Result<RecognizedExpense> parsed = RecognitionContract.Parse(json);
        return parsed.IsSuccess
            ? parsed
            : new AppError(AiErrors.InvalidOutput, ErrorLevel.Error, parsed.Error!.Detail) { Cause = parsed.Error.Cause };
    }
}
