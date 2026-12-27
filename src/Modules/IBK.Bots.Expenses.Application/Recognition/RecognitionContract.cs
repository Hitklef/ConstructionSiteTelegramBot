using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using IBK.Bots.Core.Abstractions;

namespace IBK.Bots.Expenses.Application.Recognition;

/// <summary>
/// The JSON the model returns for both tasks (<c>expenses.parse_text</c>, <c>expenses.extract_receipt</c>) and how
/// it is read. It is a receipt contract without the parts that would belong to a spreadsheet: no
/// <c>project</c> (the object is chosen by button and never guessed), no <c>foreman</c> (the sender is known), no
/// <c>sheet_fields</c> (there is no sheet). What stayed is what a person has to confirm: items with prices, the
/// vendor and the date when a receipt shows them, the printed total, and the question when something is missing.
/// </summary>
public static class RecognitionContract
{
    /// <summary>The schema both tasks declare; the runtime validates the answer against it before the module sees it.</summary>
    public const string Schema = """
        {
          "type": "object",
          "additionalProperties": false,
          "properties": {
            "items": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "properties": {
                  "name": { "type": ["string", "null"] },
                  "price": { "type": ["number", "null"] },
                  "currency": { "type": ["string", "null"] }
                },
                "required": ["name", "price", "currency"]
              }
            },
            "vendor": { "type": ["string", "null"] },
            "expense_date": { "type": ["string", "null"] },
            "receipt_total": { "type": ["number", "null"] },
            "confidence": { "type": ["number", "null"] },
            "missing_fields": { "type": "array", "items": { "type": "string" } },
            "clarification_message": { "type": ["string", "null"] },
            "clarification_example": { "type": ["string", "null"] }
          },
          "required": ["items", "vendor", "expense_date", "receipt_total", "confidence", "missing_fields", "clarification_message", "clarification_example"]
        }
        """;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    /// <summary>Reads the model's answer; anything that is not the shape above is a parse failure, never an exception.</summary>
    public static Result<RecognizedExpense> Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new AppError("expenses.recognition.empty", ErrorLevel.Error, "The model returned nothing.");
        }

        Payload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<Payload>(Unfence(json), Json);
        }
        catch (JsonException exception)
        {
            return new AppError("expenses.recognition.invalid", ErrorLevel.Error, "The answer is not the JSON the schema describes: " + exception.Message) { Cause = exception };
        }

        if (payload is null)
        {
            return new AppError("expenses.recognition.empty", ErrorLevel.Error, "The model returned an empty object.");
        }

        List<RecognizedItem> items = [];
        foreach (PayloadItem item in payload.Items ?? [])
        {
            string? name = Normalize(item.Name);
            if (name is null || item.Price is not { } price || price <= 0)
            {
                continue;
            }

            items.Add(new RecognizedItem(name, decimal.Round(price, 2, MidpointRounding.AwayFromZero), NormalizeCurrency(item.Currency)));
        }

        List<string> missing = [.. (payload.MissingFields ?? []).Select(Normalize).Where(static field => field is not null).Select(static field => field!.ToLowerInvariant()).Distinct(StringComparer.Ordinal)];
        if (items.Count == 0 && !missing.Contains("items", StringComparer.Ordinal))
        {
            missing.Add("items");
        }

        return new RecognizedExpense(
            items,
            Normalize(payload.Vendor),
            ParseDate(payload.ExpenseDate),
            payload.ReceiptTotal is { } total && total > 0 ? decimal.Round(total, 2, MidpointRounding.AwayFromZero) : null,
            Math.Clamp(payload.Confidence ?? 0, 0, 1),
            missing,
            Normalize(payload.ClarificationMessage),
            Normalize(payload.ClarificationExample));
    }

    /// <summary>ISO codes as they are; the aliases a receipt or a person uses become codes; anything else is left to the default.</summary>
    public static string? NormalizeCurrency(string? currency)
    {
        string? value = Normalize(currency)?.ToUpperInvariant().TrimEnd('.');
        return value switch
        {
            null => null,
            "ГРН" or "UAH" or "₴" or "ГРН." or "ГРИВЕНЬ" or "ГРИВНЯ" or "ГРИВЕН" => "UAH",
            "USD" or "$" or "ДОЛ" or "ДОЛ." => "USD",
            "EUR" or "€" or "ЄВРО" or "ЕВРО" => "EUR",
            "PLN" or "ZŁ" or "ZL" or "ЗЛ" => "PLN",
            _ when value.Length == 3 && value.All(char.IsAsciiLetterUpper) => value,
            _ => null,
        };
    }

    private static DateOnly? ParseDate(string? text)
    {
        string? value = Normalize(text);
        if (value is null)
        {
            return null;
        }

        // DateOnly accepts no time-zone styles; the shapes with a time go through DateTimeOffset below.
        if (DateOnly.TryParseExact(value, ["yyyy-MM-dd", "dd.MM.yyyy", "dd/MM/yyyy", "d.M.yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day))
        {
            return day;
        }

        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset moment)
            ? DateOnly.FromDateTime(moment.UtcDateTime)
            : null;
    }

    /// <summary>The runtime asks for bare JSON; a model that fences it anyway is forgiven.</summary>
    private static string Unfence(string content)
    {
        string trimmed = content.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            int first = trimmed.IndexOf('{', StringComparison.Ordinal);
            int last = trimmed.LastIndexOf('}');
            if (first >= 0 && last > first)
            {
                return trimmed[first..(last + 1)];
            }
        }

        return trimmed;
    }

    private static string? Normalize(string? value)
    {
        string? trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private sealed record Payload(
        [property: JsonPropertyName("items")] IReadOnlyList<PayloadItem>? Items,
        [property: JsonPropertyName("vendor")] string? Vendor,
        [property: JsonPropertyName("expense_date")] string? ExpenseDate,
        [property: JsonPropertyName("receipt_total")] decimal? ReceiptTotal,
        [property: JsonPropertyName("confidence")] double? Confidence,
        [property: JsonPropertyName("missing_fields")] IReadOnlyList<string>? MissingFields,
        [property: JsonPropertyName("clarification_message")] string? ClarificationMessage,
        [property: JsonPropertyName("clarification_example")] string? ClarificationExample);

    private sealed record PayloadItem(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("price")] decimal? Price,
        [property: JsonPropertyName("currency")] string? Currency);
}
