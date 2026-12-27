using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace IBK.Bots.Core.Abstractions.Reports;

/// <summary>
/// What a person answered, by parameter code (plan/19 §4). It is JSON rather than a typed record for the same reason
/// a draft is: the wizard, the run history, the file cache and 🔁 all hold the same thing, and the only shape all
/// four can share is one a table column can store.
/// <para>
/// A missing answer and an explicit "усі" are the same value — absent — because that is what every report function
/// in this solution means by a <see langword="null"/> argument. The wizard therefore never writes an empty list.
/// </para>
/// </summary>
public sealed class ReportAnswers
{
    private readonly JsonObject _values;

    public ReportAnswers()
        : this(new JsonObject())
    {
    }

    private ReportAnswers(JsonObject values) => _values = values;

    /// <summary>Reads stored answers back; anything unreadable is read as "nothing was answered".</summary>
    public static ReportAnswers Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new ReportAnswers();
        }

        try
        {
            return JsonNode.Parse(json) is JsonObject values ? new ReportAnswers(values) : new ReportAnswers();
        }
        catch (JsonException)
        {
            return new ReportAnswers();
        }
    }

    /// <summary>
    /// The answers as they are stored and compared. Two runs of one report with the same filters must produce the
    /// same string, because that string is the file cache's key — so the properties are written out in the order the
    /// report asks its questions, not in the order they happened to be answered.
    /// </summary>
    public string ToJson(ReportInfo report)
    {
        ArgumentNullException.ThrowIfNull(report);

        JsonObject ordered = new();
        foreach (ReportParameter parameter in report.Parameters.OrderBy(static parameter => parameter.SortOrder))
        {
            ordered[parameter.Code] = _values.TryGetPropertyValue(parameter.Code, out JsonNode? value) && value is not null
                ? value.DeepClone()
                : null;
        }

        return ordered.ToJsonString();
    }

    public bool Has(string code) => _values.TryGetPropertyValue(code, out JsonNode? value) && value is not null;

    public DateOnly? Day(string code) => ParseDay(Text(code));

    public (DateOnly? From, DateOnly? To) Range(string code)
    {
        if (!_values.TryGetPropertyValue(code, out JsonNode? node) || node is not JsonObject range)
        {
            return (null, null);
        }

        return (ParseDay(Read(range, "from")), ParseDay(Read(range, "to")));
    }

    /// <summary>The chosen ids, or <see langword="null"/> for "усі".</summary>
    public IReadOnlyList<long>? Ids(string code)
    {
        if (!_values.TryGetPropertyValue(code, out JsonNode? node) || node is not JsonArray array || array.Count == 0)
        {
            return null;
        }

        List<long> ids = [];
        foreach (JsonNode? item in array)
        {
            if (item is not null && long.TryParse(item.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out long id))
            {
                ids.Add(id);
            }
        }

        return ids.Count == 0 ? null : ids;
    }

    public string? Text(string code) =>
        _values.TryGetPropertyValue(code, out JsonNode? node) && node is JsonValue value ? value.ToString() : null;

    public decimal? Number(string code) =>
        decimal.TryParse(Text(code), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal number) ? number : null;

    public bool? Flag(string code) => Text(code) switch
    {
        "true" => true,
        "false" => false,
        _ => null,
    };

    public void SetDay(string code, DateOnly? day) => Set(code, day is { } value ? JsonValue.Create(Format(value)) : null);

    public void SetRange(string code, DateOnly? from, DateOnly? to)
    {
        if (from is null && to is null)
        {
            Set(code, null);
            return;
        }

        Set(code, new JsonObject
        {
            ["from"] = from is { } start ? JsonValue.Create(Format(start)) : null,
            ["to"] = to is { } end ? JsonValue.Create(Format(end)) : null,
        });
    }

    /// <summary>An empty or missing list is "усі" and is stored as nothing at all.</summary>
    public void SetIds(string code, IReadOnlyList<long>? ids) =>
        Set(code, ids is { Count: > 0 } ? new JsonArray([.. ids.Select(static id => (JsonNode?)JsonValue.Create(id))]) : null);

    public void SetText(string code, string? text) => Set(code, string.IsNullOrWhiteSpace(text) ? null : JsonValue.Create(text));

    public void SetNumber(string code, decimal? number) =>
        Set(code, number is { } value ? JsonValue.Create(value.ToString(CultureInfo.InvariantCulture)) : null);

    public void SetFlag(string code, bool? flag) => Set(code, flag is { } value ? JsonValue.Create(value ? "true" : "false") : null);

    public void Remove(string code) => _values.Remove(code);

    /// <summary>The one date format answers are stored in — ISO, so that sorting them is comparing them.</summary>
    public static string Format(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateOnly? ParseDay(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day) ? day : null;

    private static string? Read(JsonObject range, string name) =>
        range.TryGetPropertyValue(name, out JsonNode? node) && node is JsonValue value ? value.ToString() : null;

    private void Set(string code, JsonNode? value)
    {
        if (value is null)
        {
            _values.Remove(code);
            return;
        }

        _values[code] = value;
    }
}
