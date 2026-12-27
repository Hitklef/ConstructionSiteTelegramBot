using System.Globalization;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Office.Application.Abstractions;

namespace IBK.Bots.Office.Infrastructure;

/// <summary>
/// How the queue reads. One line per waiting decision, and the line has to say enough for somebody to choose which
/// to open first without opening any: what kind of decision it is, which site it is about, who is waiting, and how
/// long. The card itself belongs to the module that asked for the decision — this is the index, not the content.
/// </summary>
public sealed class OfficeCards(IUserDirectory users, IObjectDirectory objects, ITexts texts)
{
    /// <summary>More than this on one screen is a list nobody reads; the rest are behind «▾ Ще».</summary>
    public const int PageSize = 8;

    /// <summary>One entry: «🧾 Накладна · Соняшник · Петро Прораб · 2 год».</summary>
    public string Line(QueueEntry entry, DateTimeOffset now, string language)
    {
        ArgumentNullException.ThrowIfNull(entry);

        Approval approval = entry.Approval;
        string what = texts.Resolve(KindKey(approval.Kind), language);
        string where = approval.ObjectId is { } id ? objects.FindById(id)?.Name ?? string.Empty : string.Empty;
        string who = users.FindById(approval.RequestedBy)?.FullName ?? string.Empty;
        string waited = Waited(now - approval.CreatedAt, language);

        return entry.IsRenderable
            ? texts.Resolve("office.queue.line", language, what, where, who, waited)
            : texts.Resolve("office.queue.line.unknown", language, approval.Kind, where, who, waited);
    }

    /// <summary>The caption of the button that opens it — short, because it sits under the line it belongs to.</summary>
    public string Button(QueueEntry entry, string language)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return texts.Resolve(
            "office.queue.open",
            language,
            texts.Resolve(KindKey(entry.Approval.Kind), language),
            entry.Approval.ObjectId is { } id ? objects.FindById(id)?.Name ?? string.Empty : string.Empty);
    }

    /// <summary>«Чекають: 3 · Автопроведення чистих накладних: вимкнено» — the two facts the queue opens with.</summary>
    public IReadOnlyList<string> Header(int waiting, bool autoPost, string language) =>
    [
        texts.Resolve("office.queue.waiting", language, waiting.ToString(CultureInfo.InvariantCulture)),
        texts.Resolve(autoPost ? "office.queue.autopost.on" : "office.queue.autopost.off", language),
    ];

    /// <summary>«Сьогодні: проведено 4, відхилено 1, чекають 2» — the digest, and the end of the queue screen.</summary>
    public string Tally(QueueTally tally, string language)
    {
        ArgumentNullException.ThrowIfNull(tally);

        return texts.Resolve(
            "office.tally",
            language,
            tally.Approved.ToString(CultureInfo.InvariantCulture),
            tally.Rejected.ToString(CultureInfo.InvariantCulture),
            tally.Open.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// What a kind is called in the office's words. An unknown kind is not an error here — a module can be switched
    /// off and its rows stay — so the caller falls back to <c>office.queue.line.unknown</c>, which names the code.
    /// </summary>
    private static string KindKey(string kind) => "office.kind." + kind;

    /// <summary>«щойно», «2 год», «3 дн» — how long somebody has been waiting, at the precision that matters.</summary>
    private string Waited(TimeSpan waited, string language) => waited switch
    {
        { TotalMinutes: < 60 } => texts.Resolve("office.waited.now", language),
        { TotalHours: < 24 } => texts.Resolve("office.waited.hours", language, ((int)waited.TotalHours).ToString(CultureInfo.InvariantCulture)),
        _ => texts.Resolve("office.waited.days", language, ((int)waited.TotalDays).ToString(CultureInfo.InvariantCulture)),
    };
}
