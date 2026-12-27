using System.Globalization;
using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Expenses.Infrastructure.Callbacks;

/// <summary>
/// The payloads under this module's inline buttons (UI_KIT §3: prefix <c>ex</c>, an action, the submission's id, an
/// argument of at most 24 characters). Every one of them names a row; the handler re-reads the row and checks the
/// person before it does anything, so a payload typed by hand can at most produce a toast (SECURITY §3).
/// </summary>
public static class ExpensesCallbacks
{
    public const string Prefix = CallbackPrefixes.Expenses;

    /// <summary>✅ Записати як є.</summary>
    public const string WriteAction = "ok";

    /// <summary>❌ on a card: the submission is cancelled.</summary>
    public const string CancelAction = "no";

    /// <summary>✏️: the card shows the correction menu.</summary>
    public const string FixAction = "fix";

    /// <summary>◀️ in the correction menu: the card shows ✅ / ✏️ / ❌ again.</summary>
    public const string CardAction = "card";

    /// <summary>✏️ Сума — pick the item (or straight to the keypad when there is one).</summary>
    public const string AmountAction = "amt";

    /// <summary>One press on the keypad: the argument is <c>&lt;item&gt;_&lt;digits&gt;</c> with <c>p</c> for the comma.</summary>
    public const string KeyAction = "key";

    /// <summary>✅ on the keypad: the argument is the final <c>&lt;item&gt;_&lt;digits&gt;</c>.</summary>
    public const string SetAmountAction = "setamt";

    /// <summary>✏️ Назва — pick the item, then the name flow.</summary>
    public const string NameAction = "name";

    /// <summary>📅 Дата — the date flow.</summary>
    public const string DateAction = "date";

    /// <summary>🏷 Валюта — the currency choice.</summary>
    public const string CurrencyAction = "cur";

    /// <summary>A currency chosen: the argument is its lower-case code.</summary>
    public const string SetCurrencyAction = "setcur";

    /// <summary>📷 Інше фото — the photo flow.</summary>
    public const string PhotoAction = "photo";

    /// <summary>✍️ Відповісти — the answer flow for a clarification.</summary>
    public const string AnswerAction = "answer";

    /// <summary>↩️ Скасувати on a written result: every record of the submission, inside the window.</summary>
    public const string UndoAction = "undo";

    public static string Write(long submissionId) => CallbackData.Render(Prefix, WriteAction, submissionId);

    public static string Cancel(long submissionId) => CallbackData.Render(Prefix, CancelAction, submissionId);

    public static string Fix(long submissionId) => CallbackData.Render(Prefix, FixAction, submissionId);

    public static string Card(long submissionId) => CallbackData.Render(Prefix, CardAction, submissionId);

    public static string Amount(long submissionId, int? item = null) =>
        CallbackData.Render(Prefix, AmountAction, submissionId, item is { } index ? Item(index) : null);

    public static string Key(long submissionId, int item, string digits) => CallbackData.Render(Prefix, KeyAction, submissionId, Item(item) + "_" + digits);

    public static string SetAmount(long submissionId, int item, string digits) => CallbackData.Render(Prefix, SetAmountAction, submissionId, Item(item) + "_" + digits);

    public static string Name(long submissionId, int? item = null) =>
        CallbackData.Render(Prefix, NameAction, submissionId, item is { } index ? Item(index) : null);

    public static string Date(long submissionId) => CallbackData.Render(Prefix, DateAction, submissionId);

    public static string Currency(long submissionId) => CallbackData.Render(Prefix, CurrencyAction, submissionId);

    public static string SetCurrency(long submissionId, string currency) =>
        CallbackData.Render(Prefix, SetCurrencyAction, submissionId, currency.ToLowerInvariant());

    public static string Photo(long submissionId) => CallbackData.Render(Prefix, PhotoAction, submissionId);

    public static string Answer(long submissionId) => CallbackData.Render(Prefix, AnswerAction, submissionId);

    public static string Undo(long submissionId) => CallbackData.Render(Prefix, UndoAction, submissionId);

    /// <summary>The item part of an argument: <c>i0</c>, <c>i1</c>…</summary>
    public static string Item(int index) => "i" + index.ToString(CultureInfo.InvariantCulture);

    /// <summary>Reads <c>i&lt;n&gt;</c> or <c>i&lt;n&gt;_&lt;digits&gt;</c>; <see langword="false"/> for anything else.</summary>
    public static bool TryParseItem(string? argument, out int item, out string digits)
    {
        item = 0;
        digits = string.Empty;
        if (argument is null || argument.Length < 2 || argument[0] != 'i')
        {
            return false;
        }

        int separator = argument.IndexOf('_', StringComparison.Ordinal);
        string index = separator < 0 ? argument[1..] : argument[1..separator];
        if (!int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out item) || item < 0 || item > 99)
        {
            return false;
        }

        // The keypad never builds more than twelve characters; a longer payload is forged, and refusing it here keeps
        // the display's long.Parse from overflowing on one's own card (2026-10-02).
        digits = separator < 0 ? string.Empty : argument[(separator + 1)..];
        return digits.Length <= MaximumKeypadLength
            && digits.All(static character => char.IsAsciiDigit(character) || character == 'p')
            && digits.Count(static character => character == 'p') <= 1;
    }

    /// <summary>What the keypad holds at most: twelve characters, a comma included.</summary>
    public const int MaximumKeypadLength = 12;

    /// <summary>What the keypad has so far, as kopecks; <see langword="null"/> when nothing or too much was typed.</summary>
    public static long? Kopecks(string digits)
    {
        if (digits.Length == 0 || digits.Length > MaximumKeypadLength)
        {
            return null;
        }

        string[] parts = digits.Split('p');
        string whole = parts[0].Length == 0 ? "0" : parts[0];
        string fraction = parts.Length > 1 ? parts[1] : string.Empty;
        if (fraction.Length > 2 || !long.TryParse(whole, NumberStyles.None, CultureInfo.InvariantCulture, out long hryvnias))
        {
            return null;
        }

        long kopecks = fraction.Length switch
        {
            0 => 0,
            1 => (fraction[0] - '0') * 10L,
            _ => (fraction[0] - '0') * 10L + (fraction[1] - '0'),
        };
        return hryvnias * 100 + kopecks;
    }

    /// <summary>The keypad's display of what was typed: <c>1 250,5</c>.</summary>
    public static string Display(string digits)
    {
        if (digits.Length == 0)
        {
            return "0";
        }

        string[] parts = digits.Split('p');
        string whole = parts[0].Length == 0 ? "0" : long.Parse(parts[0], CultureInfo.InvariantCulture).ToString("#,0", CultureInfo.InvariantCulture).Replace(',', ' ');
        return parts.Length > 1 ? whole + "," + parts[1] : whole;
    }
}
