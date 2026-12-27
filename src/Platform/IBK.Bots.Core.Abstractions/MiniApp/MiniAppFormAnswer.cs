using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace IBK.Bots.Core.Abstractions.MiniApp;

/// <summary>
/// What a <see cref="MiniAppForm"/> sent back, read as values (plan/20 revision 2026-10-06). It is the counterpart of
/// <see cref="MiniAppQuery"/> for the other direction: every accessor returns nothing rather than throwing, a value
/// of the wrong shape is a missing value, and the step that reads it checks every field as if it had been typed —
/// the page is Telegram's webview on somebody's phone, and nothing from there is trusted (SECURITY §5).
/// </summary>
public sealed class MiniAppFormAnswer
{
    private readonly JsonObject _values;

    private MiniAppFormAnswer(string form, JsonObject values)
    {
        Form = form;
        _values = values;
    }

    /// <summary>Which form answered — <see cref="MiniAppForm.Id"/> as the page had it.</summary>
    public string Form { get; }

    /// <summary>
    /// Reads what the page sent: <c>{"form": id, "values": {…}}</c>, within Telegram's size limit. Anything else —
    /// not JSON, no form name, no values object, too long — is no answer at all.
    /// </summary>
    public static MiniAppFormAnswer? Parse(string? data)
    {
        if (string.IsNullOrWhiteSpace(data) || Encoding.UTF8.GetByteCount(data) > MiniAppForm.MaxBytes)
        {
            return null;
        }

        try
        {
            if (JsonNode.Parse(data) is not JsonObject root
                || root["form"] is not JsonValue formNode
                || !formNode.TryGetValue(out string? form)
                || string.IsNullOrEmpty(form)
                || root["values"] is not JsonObject values)
            {
                return null;
            }

            return new MiniAppFormAnswer(form, values);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The text under a key, trimmed; null when it is missing, not a string, or blank.</summary>
    public string? Text(string key)
    {
        if (_values[key] is JsonValue node && node.TryGetValue(out string? value))
        {
            string trimmed = value.Trim();
            return trimmed.Length == 0 ? null : trimmed;
        }

        return null;
    }

    /// <summary>The strings under a key (a ticks field); empty when it is missing or not an array of strings.</summary>
    public IReadOnlyList<string> List(string key)
    {
        if (_values[key] is not JsonArray array)
        {
            return [];
        }

        List<string> items = [];
        foreach (JsonNode? item in array)
        {
            if (item is JsonValue node && node.TryGetValue(out string? value) && value.Trim() is { Length: > 0 } trimmed)
            {
                items.Add(trimmed);
            }
        }

        return items;
    }

    /// <summary>Whether the page sent anything under this key at all — a field the form had, whatever its value.</summary>
    public bool Has(string key) => _values.ContainsKey(key);

    /// <summary>Whether a switch is on; off when it is missing or not a boolean.</summary>
    public bool Flag(string key) =>
        _values[key] is JsonValue node && node.TryGetValue(out bool value) && value;
}
