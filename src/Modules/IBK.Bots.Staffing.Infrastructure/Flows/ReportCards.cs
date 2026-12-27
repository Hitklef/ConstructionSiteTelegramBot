using System.Globalization;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Localization;
using IBK.Bots.Staffing.Application.Abstractions;
using IBK.Bots.Staffing.Infrastructure.Callbacks;

namespace IBK.Bots.Staffing.Infrastructure.Flows;

/// <summary>
/// Every line this module puts in front of a person: the confirmation card's summary, the result of a submission,
/// and the way one report reads in a list. Kept in one class so that the wording of a report is decided once and the
/// flow, the callback handler and the status provider cannot drift apart.
/// </summary>
public sealed class ReportCards(ITexts texts)
{
    /// <summary>How many people, in words that agree with the number.</summary>
    public string People(int count, string language) =>
        count.ToString(CultureInfo.InvariantCulture)
        + " "
        + Formats.Plural(
            count,
            texts.Resolve("staffing.people.one", language),
            texts.Resolve("staffing.people.few", language),
            texts.Resolve("staffing.people.many", language),
            language);

    /// <summary>The confirmation card's lines: where it goes, how many, who, and the warning when it replaces one.</summary>
    public IReadOnlyList<string> Summary(string objectName, DateOnly workDate, IReadOnlyList<string> names, string? replaces, string language)
    {
        ArgumentNullException.ThrowIfNull(names);

        List<string> lines =
        [
            texts.Resolve("staffing.card.where", language, objectName, Formats.Day(workDate)),
            texts.Resolve("staffing.card.people", language, names.Count.ToString(CultureInfo.InvariantCulture), Word(names.Count, language)),
            .. names.Select((name, index) => $"{(index + 1).ToString(CultureInfo.InvariantCulture)}) {name}"),
        ];

        if (replaces is { Length: > 0 })
        {
            lines.Add(replaces);
        }

        return lines;
    }

    /// <summary>«⚠️ Замінить звіт від Петра, 08:40» — the one line that stops a foreman overwriting somebody by accident.</summary>
    public string Replaces(string byWhom, DateTimeOffset submittedAt, string language) =>
        texts.Resolve("staffing.card.replaces", language, byWhom, Formats.Time(submittedAt));

    /// <summary>✅: what the person is told, with ↩️ under it while the window is open.</summary>
    public FlowResult Written(StaffingReport report, StaffingReport? replaced, string replacedBy, int cancelWindowMinutes, string language)
    {
        ArgumentNullException.ThrowIfNull(report);

        List<string> details = [People(report.PeopleCount, language), report.Line];
        if (replaced is not null)
        {
            details.Add(texts.Resolve("staffing.result.replaced.note", language, replacedBy, Formats.Time(replaced.SubmittedAt)));
        }

        return new FlowResult(
            ProcessingStates.Done,
            texts.Resolve(replaced is null ? "staffing.result.submitted" : "staffing.result.replaced", language)
                + " · " + Formats.Day(report.WorkDate),
            texts.Resolve("staffing.result.next", language, cancelWindowMinutes),
            details,
            [new ScreenButton(texts.Resolve("staffing.btn.undo", language), StaffingCallbacks.Undo(report.Id))],
            "report",
            report.Id);
    }

    /// <summary>↩️: the card becomes the record of the cancellation, with no buttons left on it.</summary>
    public FlowResult Cancelled(StaffingReport report, string language)
    {
        ArgumentNullException.ThrowIfNull(report);

        return new FlowResult(
            ProcessingStates.Cancelled,
            texts.Resolve("staffing.result.cancelled", language),
            null,
            [Formats.Day(report.WorkDate) + " · " + People(report.PeopleCount, language)],
            null,
            "report",
            report.Id);
    }

    /// <summary>One report as a line of «📋 Мої записи» and of the daily summary.</summary>
    public string Line(StaffingReport report, string objectName, string language)
    {
        ArgumentNullException.ThrowIfNull(report);

        return report.Status switch
        {
            ReportStatuses.Current => texts.Resolve(
                "staffing.records.submitted",
                language,
                objectName,
                Formats.Time(report.SubmittedAt),
                report.PeopleCount.ToString(CultureInfo.InvariantCulture),
                Word(report.PeopleCount, language)),
            ReportStatuses.Cancelled => texts.Resolve("staffing.records.cancelled", language, objectName, Formats.Time(report.SubmittedAt)),
            _ => texts.Resolve("staffing.status.line", language, objectName, Formats.Time(report.SubmittedAt), texts.Resolve("staffing.status.superseded", language)),
        };
    }

    /// <summary>An object of this person's with nothing submitted for the day.</summary>
    public string Missing(string objectName, string language) => texts.Resolve("staffing.records.missing", language, objectName);

    private string Word(int count, string language) =>
        Formats.Plural(
            count,
            texts.Resolve("staffing.people.one", language),
            texts.Resolve("staffing.people.few", language),
            texts.Resolve("staffing.people.many", language),
            language);
}
