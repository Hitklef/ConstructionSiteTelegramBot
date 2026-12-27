using System.Text.Json;
using IBK.Bots.Core.Abstractions.Ai;

namespace IBK.Bots.Ai.Runtime;

/// <summary>
/// Reads what <c>claude -p … --output-format json</c> prints: one JSON object with <c>structured_output</c> (or the
/// answer as text in <c>result</c>), <c>is_error</c>, <c>total_cost_usd</c>, <c>usage</c> and <c>modelUsage</c>.
/// There is a fallback for an answer the
/// model wrapped in prose or a code fence. Everything that is not the envelope is a failure with a code — the CLI
/// writes the reason of a failure to stdout inside the envelope, which is why stdout is read before stderr.
/// </summary>
internal static class ClaudeEnvelope
{
    private const int DetailLimit = 1500;

    /// <summary>What the CLI counts as input: the prompt, plus what it wrote to and read from the prompt cache.</summary>
    private static readonly string[] InputTokenFields = ["input_tokens", "cache_creation_input_tokens", "cache_read_input_tokens"];

    public static AiRunResult Parse(string stdout, string stderr, int exitCode, string requestedModel, long durationMs)
    {
        string trimmed = stdout.Trim();
        if (trimmed.Length == 0 || trimmed[0] != '{')
        {
            return AiRunResult.Failed(
                AiErrors.NoJson,
                Truncate(stderr.Length > 0 ? stderr : trimmed.Length > 0 ? trimmed : $"exit code {exitCode}, no output"),
                requestedModel,
                durationMs);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(trimmed);
            JsonElement root = document.RootElement;
            string model = ModelOf(root) ?? requestedModel;
            (long input, long output) = TokensOf(root);
            decimal cost = root.TryGetProperty("total_cost_usd", out JsonElement costElement) && costElement.ValueKind == JsonValueKind.Number
                ? costElement.GetDecimal()
                : 0;

            bool isError = root.TryGetProperty("is_error", out JsonElement errorFlag) && errorFlag.ValueKind == JsonValueKind.True;
            if (isError || exitCode != 0)
            {
                string detail = root.TryGetProperty("result", out JsonElement resultText) && resultText.ValueKind == JsonValueKind.String
                    ? resultText.GetString() ?? string.Empty
                    : stderr;
                return new AiRunResult(null, AiErrors.CliError, Truncate(detail), model, input, output, cost, durationMs);
            }

            if (root.TryGetProperty("structured_output", out JsonElement structured) && structured.ValueKind == JsonValueKind.Object)
            {
                return new AiRunResult(structured.GetRawText(), null, null, model, input, output, cost, durationMs);
            }

            if (root.TryGetProperty("result", out JsonElement result) && result.ValueKind == JsonValueKind.String
                && ExtractJsonObject(result.GetString() ?? string.Empty) is { } fromText)
            {
                return new AiRunResult(fromText, null, null, model, input, output, cost, durationMs);
            }

            return new AiRunResult(null, AiErrors.NoJson, "the envelope has no structured_output", model, input, output, cost, durationMs);
        }
        catch (JsonException exception)
        {
            return AiRunResult.Failed(AiErrors.NoJson, Truncate(exception.Message), requestedModel, durationMs);
        }
    }

    /// <summary>The model may have wrapped its JSON in prose or a ```-fence: the first balanced object is what counts.</summary>
    public static string? ExtractJsonObject(string text)
    {
        int start = text.IndexOf('{', StringComparison.Ordinal);
        int end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        string candidate = text[start..(end + 1)];
        try
        {
            using JsonDocument document = JsonDocument.Parse(candidate);
            return document.RootElement.ValueKind == JsonValueKind.Object ? candidate : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ModelOf(JsonElement root)
    {
        if (root.TryGetProperty("modelUsage", out JsonElement usage) && usage.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in usage.EnumerateObject())
            {
                return property.Name;
            }
        }

        return null;
    }

    private static (long Input, long Output) TokensOf(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out JsonElement usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return (0, 0);
        }

        long input = 0;
        foreach (string name in InputTokenFields)
        {
            if (usage.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number)
            {
                input += value.GetInt64();
            }
        }

        long output = usage.TryGetProperty("output_tokens", out JsonElement outputElement) && outputElement.ValueKind == JsonValueKind.Number
            ? outputElement.GetInt64()
            : 0;
        return (input, output);
    }

    public static string Truncate(string value) => value.Length <= DetailLimit ? value : value[..DetailLimit];
}
