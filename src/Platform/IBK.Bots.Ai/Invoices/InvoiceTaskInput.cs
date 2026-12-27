using System.Globalization;
using System.Text;
using IBK.Bots.Core.Abstractions.Ai;

namespace IBK.Bots.Ai.Invoices;

/// <summary>What the invoice task is given: the pages the pipeline read, and the images it decided the model should see.</summary>
/// <param name="Pages">OCR pages in page order (<see cref="VisionResult.Pages"/>).</param>
/// <param name="Images">The files the model is to read (<see cref="VisionResult.ImagesForModel"/>).</param>
public sealed record InvoiceTaskInput(IReadOnlyList<VisionPage> Pages, IReadOnlyList<string> Images)
{
    /// <summary>The input for a vision result, as the materials module will build it.</summary>
    public static InvoiceTaskInput From(VisionResult vision)
    {
        ArgumentNullException.ThrowIfNull(vision);
        return new(vision.Pages, vision.ImagesForModel);
    }
}

/// <summary>
/// The pages of a submission as the model is shown them — the OCR text of each, and the photographs to read.
/// </summary>
internal static class InvoicePrompt
{
    public static string Build(string promptTemplate, InvoiceTaskInput input)
    {
        ArgumentNullException.ThrowIfNull(promptTemplate);
        ArgumentNullException.ThrowIfNull(input);

        StringBuilder prompt = new(promptTemplate);
        prompt.AppendLine().AppendLine();

        for (int index = 0; index < input.Pages.Count; index++)
        {
            VisionPage page = input.Pages[index];
            prompt.Append("Сторінка ").Append((index + 1).ToString(CultureInfo.InvariantCulture)).Append(" — OCR: ");
            if (page.HasText)
            {
                prompt.Append(page.IsUsable ? "придатний" : "слабкий")
                    .Append(" (").Append(page.TextLength.ToString(CultureInfo.InvariantCulture)).Append(" символів, ")
                    .Append(page.DigitCount.ToString(CultureInfo.InvariantCulture)).AppendLine(" цифр)");
                prompt.AppendLine("```");
                prompt.AppendLine(page.Text);
                prompt.AppendLine("```");
            }
            else
            {
                prompt.Append("немає (").Append(page.FailureCode ?? "порожньо").AppendLine(")");
            }
        }

        if (input.Images.Count > 0)
        {
            prompt.AppendLine("Фото сторінок (прочитай кожне інструментом Read перед відповіддю):");
            foreach (string path in input.Images)
            {
                prompt.Append("- ").AppendLine(path);
            }
        }
        else
        {
            prompt.AppendLine("Фото недоступні — працюй лише з текстом OCR.");
        }

        prompt.AppendLine();
        prompt.Append("Поверни лише JSON-об'єкт за схемою, без пояснень і без ```-огорожі. Не змінюй файли і не виконуй команд.");
        return prompt.ToString();
    }
}
