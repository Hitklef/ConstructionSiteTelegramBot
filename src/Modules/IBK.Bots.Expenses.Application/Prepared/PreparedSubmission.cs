using System.Text.Json;
using System.Text.Json.Serialization;
using IBK.Bots.Expenses.Application.Recognition;

namespace IBK.Bots.Expenses.Application.Prepared;

/// <summary>One record as it will be written when the person presses ✅ — money in kopecks, nothing left to interpret.</summary>
/// <param name="Name">The description.</param>
/// <param name="AmountKop">The line price in kopecks.</param>
/// <param name="Currency">ISO code; the module's default when the text named none.</param>
public sealed record PreparedItem(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("amount_kop")] long AmountKop,
    [property: JsonPropertyName("currency")] string Currency);

/// <summary>The reasons a card is shown regardless of the confirmation policy (plan/13 §4); each has a warning line on the card.</summary>
public static class PreparedWarnings
{
    /// <summary>Confidence below <c>expenses.auto_write_confidence</c> or inside <c>expenses.confirmation_margin</c> above it.</summary>
    public const string LowConfidence = "low_confidence";

    /// <summary>The items do not add up to the printed total (beyond <c>expenses.total_mismatch_percent</c>).</summary>
    public const string TotalMismatch = "total_mismatch";

    /// <summary>The total is above <c>expenses.confirm_above_amount_kop</c>.</summary>
    public const string LargeAmount = "large_amount";

    /// <summary>The same amount from the same vendor on the same day was written before.</summary>
    public const string PossibleDuplicate = "possible_duplicate";
}

/// <summary>
/// The document in <c>expenses.submissions.prepared</c> (DB_SCHEMA §2): the records awaiting ✅, what the card
/// warns about, and the question the person still owes an answer to. It is a row and not
/// session state, which is why a restart does not lose a preview: ✅ reads this row, not a memory.
/// </summary>
/// <param name="Items">The records to write, in the order shown.</param>
/// <param name="Vendor">Who was paid, when known.</param>
/// <param name="ExpenseDate">The business date of every record.</param>
/// <param name="ReceiptTotalKop">The printed total in kopecks, for the mismatch line; <see langword="null"/> for text.</param>
/// <param name="Confidence">The model's confidence at the last recognition.</param>
/// <param name="Warnings">The <see cref="PreparedWarnings"/> that apply.</param>
/// <param name="Question">The clarification the person has to answer, in their language; <see langword="null"/> when none.</param>
/// <param name="Example">An example answer, for the person to edit.</param>
/// <param name="Answers">What the person answered so far, oldest first — the model gets them with the next run.</param>
/// <param name="Asked">The questions those answers were to, in the same order, so the model reads a dialogue and not a list of words.</param>
public sealed record PreparedSubmission(
    [property: JsonPropertyName("items")] IReadOnlyList<PreparedItem> Items,
    [property: JsonPropertyName("vendor")] string? Vendor,
    [property: JsonPropertyName("expense_date")] DateOnly ExpenseDate,
    [property: JsonPropertyName("receipt_total_kop")] long? ReceiptTotalKop,
    [property: JsonPropertyName("confidence")] double Confidence,
    [property: JsonPropertyName("warnings")] IReadOnlyList<string> Warnings,
    [property: JsonPropertyName("question")] string? Question = null,
    [property: JsonPropertyName("example")] string? Example = null,
    [property: JsonPropertyName("answers")] IReadOnlyList<string>? Answers = null,
    [property: JsonPropertyName("asked")] IReadOnlyList<string>? Asked = null)
{
    public const string DefaultCurrency = "UAH";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>What the person will be shown as "разом" and what is compared with the printed total.</summary>
    [JsonIgnore]
    public long TotalKop => Items.Sum(static item => item.AmountKop);

    /// <summary>Whether there is something to write.</summary>
    [JsonIgnore]
    public bool HasItems => Items.Count > 0;

    /// <summary>The currency of the records; the first item's, since a receipt has one.</summary>
    [JsonIgnore]
    public string Currency => Items.Count > 0 ? Items[0].Currency : DefaultCurrency;

    /// <summary>Whether the person is being asked something rather than shown records to confirm.</summary>
    [JsonIgnore]
    public bool IsQuestion => Question is not null;

    public static long ToKopecks(decimal amount) => (long)decimal.Round(amount * 100, 0, MidpointRounding.AwayFromZero);

    /// <summary>
    /// What the model read, made ready to write: prices in kopecks, a currency on every item (the receipt's when one
    /// item names it, the default otherwise), a date (the receipt's, or the day it was received). Warnings and the
    /// question are added by whoever knows the settings — see <see cref="SubmissionDoubts"/>.
    /// </summary>
    public static PreparedSubmission From(RecognizedExpense recognized, DateOnly receivedOn, IReadOnlyList<string>? answers = null, IReadOnlyList<string>? asked = null)
    {
        ArgumentNullException.ThrowIfNull(recognized);

        string currency = recognized.Items.Select(static item => item.Currency).FirstOrDefault(static code => code is not null) ?? DefaultCurrency;
        List<PreparedItem> items = [.. recognized.Items.Select(item => new PreparedItem(item.Name, ToKopecks(item.Price), item.Currency ?? currency))];

        return new PreparedSubmission(
            items,
            recognized.Vendor,
            recognized.ExpenseDate ?? receivedOn,
            recognized.ReceiptTotal is { } total ? ToKopecks(total) : null,
            recognized.Confidence,
            [],
            recognized.NeedsClarification ? recognized.ClarificationMessage ?? string.Empty : null,
            recognized.NeedsClarification ? recognized.ClarificationExample : null,
            answers,
            asked);
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Reads a stored document; an unreadable one is <see langword="null"/>, and the caller treats the card as gone.</summary>
    public static PreparedSubmission? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<PreparedSubmission>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The same document with one item's amount replaced.</summary>
    public PreparedSubmission WithAmount(int index, long amountKop) =>
        this with { Items = [.. Items.Select((item, position) => position == index ? item with { AmountKop = amountKop } : item)] };

    /// <summary>The same document with one item's name replaced.</summary>
    public PreparedSubmission WithName(int index, string name) =>
        this with { Items = [.. Items.Select((item, position) => position == index ? item with { Name = name } : item)] };

    /// <summary>The same document with every item in another currency — a receipt has one currency, so it is changed for all.</summary>
    public PreparedSubmission WithCurrency(string currency) =>
        this with { Items = [.. Items.Select(item => item with { Currency = currency })] };

    public PreparedSubmission WithDate(DateOnly day) => this with { ExpenseDate = day };

    /// <summary>The same document with the warnings recomputed and the question kept.</summary>
    public PreparedSubmission WithWarnings(IReadOnlyList<string> warnings) => this with { Warnings = warnings };

    /// <summary>The person answered: the question moves to <see cref="Asked"/>, the answer to <see cref="Answers"/>, and the card is a card again.</summary>
    public PreparedSubmission WithAnswer(string answer) =>
        this with { Question = null, Example = null, Answers = [.. Answers ?? [], answer], Asked = [.. Asked ?? [], Question ?? string.Empty] };
}
