using System.Globalization;
using System.Text;
using System.Text.Json;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Materials.Domain;

namespace IBK.Bots.Materials.Infrastructure.Deliveries;

/// <summary>One unclear line of a document, with the few things it might be.</summary>
/// <param name="Index">Its place in the request, so the answer can be matched back to it.</param>
/// <param name="NameInDoc">What the document calls it.</param>
/// <param name="Unit">In what.</param>
/// <param name="Qty">How much.</param>
/// <param name="Candidates">What it might be.</param>
public sealed record MatchQuestion(int Index, string NameInDoc, string? Unit, decimal Qty, IReadOnlyList<MatchCandidate> Candidates);

/// <summary>What the model said about one line.</summary>
/// <param name="Index">Which line.</param>
/// <param name="CandidateKey">The candidate it chose, or null for none of them.</param>
/// <param name="Confidence">How sure it is, 0…1.</param>
/// <param name="Reason">Why, in one short line.</param>
public sealed record MatchVerdict(int Index, string? CandidateKey, double Confidence, string? Reason);

/// <summary>What the matcher hands the model: the supplier and every unclear line of one document.</summary>
public sealed record MatchShortlist(string? Supplier, IReadOnlyList<MatchQuestion> Questions);

/// <summary>
/// <c>materials.match_shortlist</c> (plan/16 §4): one call per document,
/// never one per line, with the candidates already chosen by name similarity. The model picks among them or says
/// none — it never invents a position, never sees the database, and never decides anything that is written: a
/// verdict below the threshold becomes a question for the office exactly as if the model had not been asked.
/// </summary>
public sealed class MatchShortlistTask : IAiTask<MatchShortlist, IReadOnlyList<MatchVerdict>>
{
    public const string TaskCode = "materials.match_shortlist";

    public string Code => TaskCode;

    public string ModuleCode => ModuleCodes.Materials;

    public int PromptVersion => 1;

    public string Schema => """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["verdicts"],
          "properties": {
            "verdicts": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["index", "candidate_key", "confidence"],
                "properties": {
                  "index": { "type": "integer" },
                  "candidate_key": { "type": ["string", "null"] },
                  "confidence": { "type": "number" },
                  "reason": { "type": ["string", "null"] }
                }
              }
            }
          }
        }
        """;

    public string BuildPrompt(string promptTemplate, MatchShortlist input)
    {
        ArgumentNullException.ThrowIfNull(input);

        StringBuilder prompt = new(promptTemplate);
        prompt.AppendLine().AppendLine();
        if (input.Supplier is { Length: > 0 } supplier)
        {
            prompt.Append(CultureInfo.InvariantCulture, $"Постачальник: {supplier}").AppendLine().AppendLine();
        }

        foreach (MatchQuestion question in input.Questions)
        {
            prompt.Append(CultureInfo.InvariantCulture, $"#{question.Index} у накладній: «{question.NameInDoc}»");
            if (question.Unit is { Length: > 0 } unit)
            {
                prompt.Append(CultureInfo.InvariantCulture, $", одиниця «{unit}»");
            }

            prompt.Append(CultureInfo.InvariantCulture, $", кількість {question.Qty.ToString("0.###", CultureInfo.InvariantCulture)}").AppendLine();
            foreach (MatchCandidate candidate in question.Candidates)
            {
                prompt.Append(CultureInfo.InvariantCulture, $"  - {candidate.Key}: «{candidate.Name}» ({candidate.Unit})").AppendLine();
            }

            if (question.Candidates.Count == 0)
            {
                prompt.AppendLine("  - (кандидатів немає)");
            }

            prompt.AppendLine();
        }

        return prompt.ToString();
    }

    public Result<IReadOnlyList<MatchVerdict>> Parse(string json, MatchShortlist input)
    {
        ArgumentNullException.ThrowIfNull(input);

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("verdicts", out JsonElement verdicts) || verdicts.ValueKind != JsonValueKind.Array)
            {
                return new AppError(AiErrors.InvalidOutput, ErrorLevel.Error, "the answer has no verdicts");
            }

            HashSet<string> keys = new(
                input.Questions.SelectMany(static question => question.Candidates).Select(static candidate => candidate.Key),
                StringComparer.Ordinal);
            List<MatchVerdict> parsed = [];
            foreach (JsonElement verdict in verdicts.EnumerateArray())
            {
                int index = verdict.TryGetProperty("index", out JsonElement number) && number.TryGetInt32(out int value) ? value : -1;
                string? key = verdict.TryGetProperty("candidate_key", out JsonElement chosen) && chosen.ValueKind == JsonValueKind.String
                    ? chosen.GetString()
                    : null;

                // A key the model invented is no key at all: the line becomes a question, which is the safe answer.
                if (key is not null && !keys.Contains(key))
                {
                    key = null;
                }

                double confidence = verdict.TryGetProperty("confidence", out JsonElement sure) && sure.TryGetDouble(out double score)
                    ? Math.Clamp(score, 0, 1)
                    : 0;
                string? reason = verdict.TryGetProperty("reason", out JsonElement why) && why.ValueKind == JsonValueKind.String
                    ? why.GetString()
                    : null;
                if (index >= 0)
                {
                    parsed.Add(new MatchVerdict(index, key, confidence, reason));
                }
            }

            return Result.Ok<IReadOnlyList<MatchVerdict>>(parsed);
        }
        catch (JsonException exception)
        {
            return new AppError(AiErrors.InvalidOutput, ErrorLevel.Error, "the matching payload is not the JSON the schema describes: " + exception.Message) { Cause = exception };
        }
    }
}
