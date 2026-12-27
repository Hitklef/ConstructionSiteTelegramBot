namespace IBK.Bots.Core.Abstractions.Reports;

/// <summary>
/// One question the engine asks before it runs a report (plan/19 §4, DB_SCHEMA §1.8 <c>core.report_parameters</c>).
/// A parameter is a description, not a screen: the type says what kind of answer it is, and the wizard of part 19
/// decides what that looks like in Telegram. The order of the questions is <see cref="SortOrder"/>, and the order of
/// the SQL function's arguments is the same order — a report's parameters and its function signature are one list
/// read twice, which is why the seeder refuses a definition whose codes repeat.
/// </summary>
public sealed class ReportParameter
{
    /// <summary>
    /// The name the answer is stored and passed under. It is also the SQL argument's name without the <c>p_</c>
    /// prefix, so <c>from</c> fills <c>p_from</c>; a <see cref="ReportParameterTypes.DateRange"/> fills two.
    /// </summary>
    public required string Code { get; init; }

    /// <summary>One of <see cref="ReportParameterTypes"/>.</summary>
    public required string Type { get; init; }

    /// <summary>
    /// Whether the wizard insists on an answer. An optional parameter may be skipped, and a skipped one is passed as
    /// <see langword="null"/> — which every report function in this solution reads as "all of them".
    /// </summary>
    public bool Required { get; init; } = true;

    /// <summary>
    /// What the wizard offers before the person types anything: one of <see cref="ReportDefaultRules"/>, or
    /// <see langword="null"/> for a parameter with no sensible default. <c>first_record</c> and <c>last_record</c>
    /// are resolved against the data by the two helper functions the migration of this part ships.
    /// </summary>
    public string? DefaultRule { get; init; }

    /// <summary>Resource key of the line under the question; <see langword="null"/> for a question that needs none.</summary>
    public string? HintKey { get; init; }

    public int SortOrder { get; init; }

    /// <summary>
    /// The code of an earlier parameter this one narrows: <c>foremen</c> depends on <c>objects</c>, so only the
    /// foremen of the chosen objects are offered. <see langword="null"/> for a parameter that stands alone.
    /// </summary>
    public string? DependsOn { get; init; }

    /// <summary>The choices of an <see cref="ReportParameterTypes.Enum"/>; empty for every other type.</summary>
    public IReadOnlyList<ReportOption> Options { get; init; } = [];

    /// <summary>
    /// Where "від першого запису" is measured, for a date parameter whose <see cref="DefaultRule"/> is
    /// <see cref="ReportDefaultRules.FirstRecord"/> or <see cref="ReportDefaultRules.LastRecord"/>. The module names
    /// its own table, because Core cannot know where a module keeps its days and must not learn. Left
    /// <see langword="null"/>, the helper answers with the day this installation began, which is a correct bound and
    /// a duller one.
    /// </summary>
    public ReportDateSource? Source { get; init; }
}

/// <summary>
/// The column a date default is measured from (plan/19 §4). All three parts are identifiers and are quoted as such
/// by the helper function — there is no condition and no expression, on purpose: a bound wide enough to include a
/// cancelled row is still a correct bound, and admitting free SQL here would put a string from a definition into a
/// dynamic statement for no gain.
/// </summary>
/// <param name="Schema">The module's schema: <c>staffing</c>.</param>
/// <param name="Table">The table in it: <c>reports</c>.</param>
/// <param name="Column">The business date column: <c>work_date</c>.</param>
public sealed record ReportDateSource(string Schema, string Table, string Column);

/// <summary>
/// The shape of <c>core.report_parameters.options</c>: the buttons of an <c>enum</c>, or where a date default is
/// measured. Both halves are optional and no parameter has both — they share one column because both are the same
/// thing, what this <em>kind</em> of question needs and no other does, and a column per kind would be a table that
/// grows with the wizard.
/// </summary>
/// <param name="Choices">The buttons of an <see cref="ReportParameterTypes.Enum"/> parameter.</param>
/// <param name="Source">Where a <c>first_record</c>/<c>last_record</c> default is measured.</param>
public sealed record ReportParameterOptions(IReadOnlyList<ReportOption> Choices, ReportDateSource? Source)
{
    public static ReportParameterOptions None { get; } = new([], null);

    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    /// <summary>What goes into the column, or <see langword="null"/> when the question needs neither half.</summary>
    public static string? Write(ReportParameter parameter)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        return parameter.Options.Count == 0 && parameter.Source is null
            ? null
            : System.Text.Json.JsonSerializer.Serialize(new ReportParameterOptions([.. parameter.Options], parameter.Source), Json);
    }

    /// <summary>What comes back out; unreadable JSON is read as "neither", never as a failure to open a report.</summary>
    public static ReportParameterOptions Read(string? options)
    {
        if (string.IsNullOrWhiteSpace(options))
        {
            return None;
        }

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<ReportParameterOptions>(options, Json) ?? None;
        }
        catch (System.Text.Json.JsonException)
        {
            return None;
        }
    }
}

/// <summary>One choice of an <see cref="ReportParameterTypes.Enum"/> parameter: what is passed, and what is read.</summary>
/// <param name="Value">The value handed to the SQL function.</param>
/// <param name="LabelKey">Resource key of the button's caption.</param>
public sealed record ReportOption(string Value, string LabelKey);

/// <summary>
/// The kinds of answer a report can ask for (DB_SCHEMA §1.8). The list is closed on purpose: every type here has a
/// screen, a validator and a way of becoming an Npgsql parameter, and a report that needed a tenth kind of answer
/// would be asking for a form, not a filter.
/// </summary>
public static class ReportParameterTypes
{
    /// <summary>A single day.</summary>
    public const string Date = "date";

    /// <summary>A period. It fills two SQL arguments — <c>p_from</c> and <c>p_to</c> — and is asked as two questions.</summary>
    public const string DateRange = "date_range";

    /// <summary>Objects, several at a time; "усі" is the empty choice and is passed as <see langword="null"/>.</summary>
    public const string ObjectMulti = "object_multi";

    /// <summary>Foremen, several at a time; normally narrowed by the objects chosen before it.</summary>
    public const string ForemanMulti = "foreman_multi";

    /// <summary>One of the definition's own <see cref="ReportParameter.Options"/>.</summary>
    public const string Enum = "enum";

    /// <summary>Так / Ні.</summary>
    public const string Bool = "bool";

    /// <summary>A number, typed.</summary>
    public const string Number = "number";

    /// <summary>Free text, typed.</summary>
    public const string Text = "text";

    /// <summary>An incident code, validated before the question is accepted (plan/06 §4).</summary>
    public const string IncidentCode = "incident_code";

    public static IReadOnlyList<string> All { get; } =
        [Date, DateRange, ObjectMulti, ForemanMulti, Enum, Bool, Number, Text, IncidentCode];

    public static bool IsKnown(string? type) => type is not null && All.Contains(type, StringComparer.Ordinal);
}

/// <summary>
/// What a parameter is preset to before the person answers (DB_SCHEMA §1.8). Two of them — <see cref="FirstRecord"/>
/// and <see cref="LastRecord"/> — are questions to the database rather than to the calendar, which is what the two
/// helper functions of this part are for: "від першого запису" has to mean the first record of <em>this</em> report.
/// </summary>
public static class ReportDefaultRules
{
    /// <summary>The day of the earliest record the report's function can see.</summary>
    public const string FirstRecord = "first_record";

    /// <summary>The day of the latest.</summary>
    public const string LastRecord = "last_record";

    /// <summary>Everything: the parameter is left <see langword="null"/>.</summary>
    public const string All = "all";

    public const string Today = "today";

    /// <summary>From the first of this month to today.</summary>
    public const string CurrentMonth = "current_month";

    public static IReadOnlyList<string> Known { get; } = [FirstRecord, LastRecord, All, Today, CurrentMonth];

    public static bool IsKnown(string? rule) => rule is not null && Known.Contains(rule, StringComparer.Ordinal);
}

/// <summary>
/// How a run ended (DB_SCHEMA §1.8 <c>core.report_runs.status</c>). <see cref="Empty"/> is not a failure and not a
/// success: it is the answer "за цими фільтрами записів нема", and it exists as a status of its own so that the
/// history can tell a report nobody could use from a report that broke.
/// </summary>
public static class ReportRunStatuses
{
    public const string Running = "running";

    public const string Done = "done";

    public const string Empty = "empty";

    public const string Failed = "failed";

    /// <summary>The database cancelled it at <c>statement_timeout</c>.</summary>
    public const string Timeout = "timeout";

    public static IReadOnlyList<string> All { get; } = [Running, Done, Empty, Failed, Timeout];

    public static bool IsKnown(string? status) => status is not null && All.Contains(status, StringComparer.Ordinal);
}
