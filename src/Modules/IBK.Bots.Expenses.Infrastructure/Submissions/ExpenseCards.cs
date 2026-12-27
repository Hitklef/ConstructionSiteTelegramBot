using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Localization;
using IBK.Bots.Expenses.Application.Abstractions;
using IBK.Bots.Expenses.Application.Prepared;
using IBK.Bots.Expenses.Infrastructure.Callbacks;

namespace IBK.Bots.Expenses.Infrastructure.Submissions;

/// <summary>
/// Everything a foreman reads from this module, in one place (UI_KIT §4 <c>ConfirmationCard</c>, <c>ResultMessage</c>;
/// NOTIFICATIONS §4). A card is a <see cref="FlowResult"/> the platform renders: the state icon, the module emoji,
/// the object and the reference come from the notifier; these methods supply the lines and the buttons. Amounts are
/// formatted by <see cref="Formats.Money"/>, so they read the same as everywhere else in the bot.
/// </summary>
public sealed class ExpenseCards(ITexts texts)
{
    /// <summary>How many item lines a card shows one per line before it starts pairing them (NOTIFICATIONS §4: six lines).</summary>
    public const int ItemsPerLine = 5;

    /// <summary>The subject every message about a submission is filed under.</summary>
    public static NotifySubject Subject(Submission submission, ITexts texts, string language)
    {
        ArgumentNullException.ThrowIfNull(submission);
        ArgumentNullException.ThrowIfNull(texts);
        return new NotifySubject(ModuleCodes.Expenses, "submission", submission.Id, submission.UserId, submission.ObjectId, Reference(submission, texts, language));
    }

    /// <summary>What the person calls it: <c>чек 14:32</c> for a photo, <c>текст 14:32</c> for words.</summary>
    public static string Reference(Submission submission, ITexts texts, string language)
    {
        ArgumentNullException.ThrowIfNull(submission);
        ArgumentNullException.ThrowIfNull(texts);
        return texts.Resolve(submission.IsPhoto ? "expenses.ref.photo" : "expenses.ref.text", language, Formats.Time(submission.ReceivedAt));
    }

    /// <summary>The confirmation card: the items, the total, the warnings, and ✅ / ✏️ / ❌.</summary>
    public FlowResult Confirmation(Submission submission, PreparedSubmission prepared, string language)
    {
        ArgumentNullException.ThrowIfNull(submission);
        ArgumentNullException.ThrowIfNull(prepared);

        return new FlowResult(
            ProcessingStates.NeedsYou,
            texts.Resolve("expenses.card.check", language),
            texts.Resolve("expenses.card.next", language),
            Lines(prepared, language),
            [
                new ScreenButton(texts.Resolve("expenses.btn.write", language), ExpensesCallbacks.Write(submission.Id)),
                new ScreenButton(texts.Resolve("expenses.btn.fix", language), ExpensesCallbacks.Fix(submission.Id)),
                new ScreenButton(texts.Resolve("expenses.btn.cancel", language), ExpensesCallbacks.Cancel(submission.Id)),
            ],
            "submission",
            submission.Id);
    }

    /// <summary>The model needs an answer before anything can be prepared: its question, an example, ✍️ / ❌.</summary>
    public FlowResult Question(Submission submission, PreparedSubmission prepared, string language)
    {
        ArgumentNullException.ThrowIfNull(submission);
        ArgumentNullException.ThrowIfNull(prepared);

        List<string> lines = [];
        if (prepared.Question is { Length: > 0 } question)
        {
            lines.Add(question);
        }
        else
        {
            lines.Add(texts.Resolve("expenses.card.question.default", language));
        }

        if (prepared.Example is { Length: > 0 } example)
        {
            lines.Add(texts.Resolve("expenses.card.question.example", language, example));
        }

        return new FlowResult(
            ProcessingStates.NeedsYou,
            texts.Resolve("expenses.card.question", language),
            texts.Resolve("expenses.card.question.next", language),
            lines,
            [
                new ScreenButton(texts.Resolve("expenses.btn.answer", language), ExpensesCallbacks.Answer(submission.Id)),
                new ScreenButton(texts.Resolve("expenses.btn.cancel", language), ExpensesCallbacks.Cancel(submission.Id)),
            ],
            "submission",
            submission.Id);
    }

    /// <summary>✅ Записано → the items, the total, and ↩️ while the window is open.</summary>
    public FlowResult Written(Submission submission, PreparedSubmission prepared, int cancelWindowMinutes, bool confirmationSkipped, string language)
    {
        ArgumentNullException.ThrowIfNull(submission);
        ArgumentNullException.ThrowIfNull(prepared);

        string next = texts.Resolve("expenses.result.next", language, cancelWindowMinutes);
        if (confirmationSkipped)
        {
            next = texts.Resolve("confirm.skipped", language) + " " + next;
        }

        return new FlowResult(
            ProcessingStates.Done,
            texts.Resolve("expenses.result.written", language),
            next,
            Lines(prepared with { Warnings = [] }, language),
            [new ScreenButton(texts.Resolve("expenses.btn.undo", language), ExpensesCallbacks.Undo(submission.Id))],
            "submission",
            submission.Id);
    }

    /// <summary>↩️ — the whole submission was cancelled; nothing was written.</summary>
    public FlowResult Cancelled(Submission submission, string language)
    {
        ArgumentNullException.ThrowIfNull(submission);
        return new FlowResult(ProcessingStates.Cancelled, texts.Resolve("expenses.result.cancelled", language), null, null, null, "submission", submission.Id);
    }

    /// <summary>↩️ — the written records were cancelled inside the window.</summary>
    public FlowResult RecordsCancelled(Submission submission, IReadOnlyList<ExpenseRecord> records, string language)
    {
        ArgumentNullException.ThrowIfNull(submission);
        ArgumentNullException.ThrowIfNull(records);

        return new FlowResult(
            ProcessingStates.Cancelled,
            texts.Resolve("expenses.result.record_cancelled", language),
            null,
            [.. records.Select(record => $"{record.Description} — {Formats.Money(record.AmountKop, language)}")],
            null,
            "submission",
            submission.Id);
    }

    /// <summary>⚠️ — the photo could not be read; what to send instead. No incident code: the fix is a better photo.</summary>
    public FlowResult Unrecognized(Submission submission, string? visionCode, string language)
    {
        ArgumentNullException.ThrowIfNull(submission);

        string what = visionCode switch
        {
            "vision.photo_too_dark" => texts.Resolve("expenses.result.too_dark", language),
            "vision.photo_blurry" => texts.Resolve("expenses.result.blurry", language),
            "vision.photo_too_large" => texts.Resolve("expenses.result.too_large", language),
            _ => texts.Resolve("expenses.result.unrecognized", language),
        };
        string next = visionCode is null
            ? texts.Resolve("expenses.result.unrecognized.next", language)
            : texts.Resolve("expenses.result.retake.next", language);

        return new FlowResult(ProcessingStates.Failed, what, next, null, null, "submission", submission.Id);
    }

    /// <summary>⚠️ — a technical failure after every attempt: what the person is told, with the incident's code and the admin to ask.</summary>
    public FlowResult Failed(Submission submission, string userMessage, string language)
    {
        ArgumentNullException.ThrowIfNull(submission);
        return new FlowResult(ProcessingStates.Failed, texts.Resolve("expenses.result.failed", language), userMessage, null, null, "submission", submission.Id);
    }

    /// <summary>The lines of a card: items, the total with vendor and date, and every warning.</summary>
    public IReadOnlyList<string> Lines(PreparedSubmission prepared, string language)
    {
        ArgumentNullException.ThrowIfNull(prepared);

        List<string> lines = [];
        IReadOnlyList<string> items = [.. prepared.Items.Select((item, index) => $"{(index + 1).ToString(CultureInfo.InvariantCulture)}) {item.Name} — {Money(item.AmountKop, item.Currency, language)}")];

        // NOTIFICATIONS §4 gives a card six lines; a receipt with many items pairs them so that every item is still read.
        if (items.Count <= ItemsPerLine)
        {
            lines.AddRange(items);
        }
        else
        {
            for (int index = 0; index < items.Count; index += 2)
            {
                lines.Add(index + 1 < items.Count ? $"{items[index]} · {items[index + 1]}" : items[index]);
            }
        }

        string total = texts.Resolve("expenses.card.total", language, Money(prepared.TotalKop, prepared.Currency, language));
        if (prepared.Vendor is { Length: > 0 } vendor)
        {
            total += " · " + vendor;
        }

        total += " · " + Formats.Day(prepared.ExpenseDate);
        lines.Add(total);

        foreach (string warning in prepared.Warnings)
        {
            lines.Add(warning switch
            {
                PreparedWarnings.LowConfidence => texts.Resolve("expenses.warn.low_confidence", language),
                PreparedWarnings.TotalMismatch => texts.Resolve("expenses.warn.total_mismatch", language, Money(prepared.ReceiptTotalKop ?? 0, prepared.Currency, language), Money(prepared.TotalKop, prepared.Currency, language)),
                PreparedWarnings.LargeAmount => texts.Resolve("expenses.warn.large_amount", language),
                PreparedWarnings.PossibleDuplicate => texts.Resolve("expenses.warn.possible_duplicate", language),
                _ => warning,
            });
        }

        return lines;
    }

    /// <summary><c>1 850,00 грн</c> for hryvnias; other currencies keep their code, since a receipt from abroad is rare and should look it.</summary>
    public static string Money(long kopecks, string currency, string language) =>
        currency == PreparedSubmission.DefaultCurrency
            ? Formats.Money(kopecks, language)
            : string.Create(CultureInfo.InvariantCulture, $"{kopecks / 100m:N2} {currency}");

    /// <summary>One line of "my records" and the daily summary for a submission: the items' count and the total.</summary>
    public string Summary(Submission submission, IReadOnlyList<ExpenseRecord> records, string objectName, string language)
    {
        ArgumentNullException.ThrowIfNull(submission);
        ArgumentNullException.ThrowIfNull(records);

        string reference = Reference(submission, texts, language);
        if (records.Count == 0)
        {
            string what = submission.Status switch
            {
                "needs_confirmation" => texts.Resolve("expenses.status.needs_you", language),
                "processing" or "received" => texts.Resolve("expenses.status.processing", language),
                "cancelled" => texts.Resolve("expenses.status.cancelled", language),
                "failed" or "unrecognized" => texts.Resolve("expenses.status.failed", language),
                _ => submission.Status,
            };
            return texts.Resolve("expenses.status.line", language, reference, objectName, what);
        }

        long total = records.Sum(static record => record.AmountKop);
        string amount = Money(total, records[0].Currency, language);
        string word = Formats.Plural(records.Count, texts.Resolve("expenses.items.one", language), texts.Resolve("expenses.items.few", language), texts.Resolve("expenses.items.many", language), language);
        string count = records.Count.ToString(CultureInfo.InvariantCulture) + " " + word;
        return texts.Resolve("expenses.status.line", language, reference, objectName, $"{amount} ({count})");
    }
}
