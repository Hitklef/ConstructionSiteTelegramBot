using System.Globalization;
using System.Text;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Localization;

namespace IBK.Bots.Core.Reports;

/// <summary>
/// Everything a report says in words (plan/19 §4, UI_KIT §2). Two lines carry the whole idea: the filter line, which
/// is what a person checks before pressing ▶ and what they read at the top of the answer; and the first few rows,
/// which are there so that most questions are answered without opening a file at all.
/// </summary>
public sealed class ReportCards(ITexts texts, IObjectDirectory objects, IUserDirectory users)
{
    /// <summary>How many rows of the table go into the message; beyond this a person wants the file (plan/19 §4).</summary>
    public const int Preview = 5;

    /// <summary>The report's name, as this person reads it.</summary>
    public string Name(ReportInfo report, string language)
    {
        ArgumentNullException.ThrowIfNull(report);
        return texts.Has(report.NameKey, language) ? texts.Resolve(report.NameKey, language) : report.Code;
    }

    /// <summary>
    /// What was asked for, in one line: «01.08.2026–11.09.2026 · 2 об'єкти · всі прораби». Empty when the report
    /// asks nothing, which is the honest rendering of a report that takes no filters.
    /// </summary>
    public string Filters(ReportInfo report, ReportAnswers answers, string language)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(answers);

        List<string> parts = [];
        foreach (ReportParameter parameter in report.Parameters.OrderBy(static parameter => parameter.SortOrder))
        {
            if (Describe(parameter, answers, language) is { Length: > 0 } part)
            {
                parts.Add(part);
            }
        }

        return string.Join(" · ", parts);
    }

    /// <summary>One answer, as it reads on the filter line.</summary>
    public string Describe(ReportParameter parameter, ReportAnswers answers, string language)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        ArgumentNullException.ThrowIfNull(answers);

        switch (parameter.Type)
        {
            case ReportParameterTypes.Date:
                return answers.Day(parameter.Code) is { } day ? Formats.FullDay(day) : Text("report.filter.any_day", language);
            case ReportParameterTypes.DateRange:
                (DateOnly? from, DateOnly? to) = answers.Range(parameter.Code);
                return Period(from, to, language);
            case ReportParameterTypes.ObjectMulti:
                return Names(
                    answers.Ids(parameter.Code),
                    id => objects.FindById(id)?.Name,
                    "report.filter.all_objects",
                    "report.filter.objects",
                    language);
            case ReportParameterTypes.ForemanMulti:
                return Names(
                    answers.Ids(parameter.Code),
                    id => users.FindById(id)?.FullName,
                    "report.filter.all_foremen",
                    "report.filter.foremen",
                    language);
            case ReportParameterTypes.Bool:
                return answers.Flag(parameter.Code) is { } flag ? Text(flag ? "report.yes" : "report.no", language) : string.Empty;
            case ReportParameterTypes.Enum:
                string? chosen = answers.Text(parameter.Code);
                ReportOption? option = parameter.Options.FirstOrDefault(candidate => candidate.Value == chosen);
                return option is null ? chosen ?? string.Empty : Text(option.LabelKey, language);
            default:
                return answers.Text(parameter.Code) ?? string.Empty;
        }
    }

    /// <summary>«01.08.2026–11.09.2026», «з 01.08.2026», «до 11.09.2026», or "за весь час".</summary>
    public string Period(DateOnly? from, DateOnly? to, string language) => (from, to) switch
    {
        ({ } start, { } end) => Formats.FullDay(start) + "–" + Formats.FullDay(end),
        ({ } start, null) => Text("report.filter.from", language, Formats.FullDay(start)),
        (null, { } end) => Text("report.filter.to", language, Formats.FullDay(end)),
        _ => Text("report.filter.all_time", language),
    };

    /// <summary>
    /// The answer: how many rows, what they add up to, and the first few of them. It is written as details rather
    /// than one paragraph because a person on a phone reads the number first and the rows only if it surprises them.
    /// </summary>
    public IReadOnlyList<string> Summary(ReportTable table, string language)
    {
        ArgumentNullException.ThrowIfNull(table);

        List<string> lines = [];
        lines.Add(table.Truncated
            ? Text("report.rows.truncated", language, table.Rows.Count)
            : Text("report.rows", language, table.Rows.Count));

        foreach (ReportTotal total in table.Totals)
        {
            lines.Add(total.Column.Label + ": " + total.Total);
        }

        if (table.Rows.Count > 0)
        {
            lines.Add(string.Empty);
            foreach (IReadOnlyList<ReportCell> row in table.Rows.Take(Preview))
            {
                lines.Add(Line(table.Columns, row));
            }

            if (table.Rows.Count > Preview)
            {
                lines.Add(Text("report.more", language, table.Rows.Count - Preview));
            }
        }

        return lines;
    }

    /// <summary>One row of the preview: the values that have something in them, separated by · .</summary>
    public static string Line(IReadOnlyList<ReportColumn> columns, IReadOnlyList<ReportCell> row)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(row);

        StringBuilder line = new();
        for (int index = 0; index < row.Count && index < columns.Count; index++)
        {
            if (row[index].Text is not { Length: > 0 } value)
            {
                continue;
            }

            if (line.Length > 0)
            {
                line.Append(" · ");
            }

            line.Append(value);
        }

        return line.ToString();
    }

    /// <summary>
    /// What the file is called when it lands on a phone: the report and its period, with everything a file system
    /// dislikes taken out. A person who forwards three of these to an accountant must be able to tell them apart.
    /// </summary>
    public string FileName(ReportInfo report, ReportAnswers answers, string kind, string language)
    {
        ArgumentNullException.ThrowIfNull(report);

        string name = Sanitise(Name(report, language));
        string period = Sanitise(Filters(report, answers, language));
        string stem = period.Length == 0 ? name : name + "_" + period;
        if (stem.Length > 80)
        {
            stem = stem[..80];
        }

        return stem + "." + ReportFileKinds.Extension(kind);
    }

    /// <summary>Only what a file name may carry; everything else becomes an underscore, and runs of them collapse.</summary>
    public static string Sanitise(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        StringBuilder name = new(value.Length);
        foreach (char character in value)
        {
            if (char.IsLetterOrDigit(character) || character is '.' or '-' or '–')
            {
                name.Append(character == '–' ? '-' : character);
            }
            else if (name.Length > 0 && name[^1] != '_')
            {
                name.Append('_');
            }
        }

        return name.ToString().Trim('_');
    }

    private string Names(
        IReadOnlyList<long>? ids,
        Func<long, string?> nameOf,
        string allKey,
        string manyKey,
        string language)
    {
        if (ids is not { Count: > 0 })
        {
            return Text(allKey, language);
        }

        if (ids.Count <= 2)
        {
            IEnumerable<string> names = ids.Select(id => nameOf(id) ?? id.ToString(CultureInfo.InvariantCulture));
            return string.Join(", ", names);
        }

        return Text(manyKey, language, ids.Count);
    }

    private string Text(string key, string language, params object?[] arguments) => texts.Resolve(key, language, arguments);
}
