using System.Globalization;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Reports;

namespace IBK.Bots.Core.Reports;

/// <summary>The steps the reports flow is made of; one per <em>kind</em> of question, not one per question.</summary>
public static class ReportSteps
{
    /// <summary>Which report.</summary>
    public const string Pick = "pick";

    public const string Date = "date";

    /// <summary>The two halves of a period; one question, two screens, two SQL arguments.</summary>
    public const string From = "from";

    public const string To = "to";

    public const string Objects = "objects";

    public const string Foremen = "foremen";

    public const string Choice = "choice";

    public const string YesNo = "yesno";

    public const string Number = "number";

    public const string Text = "text";

    public const string Incident = "incident";

    /// <summary>What was asked for, and ▶.</summary>
    public const string Summary = "summary";

    /// <summary>Which screen answers a question of this type.</summary>
    public static IReadOnlyList<string> For(string type) => type switch
    {
        ReportParameterTypes.Date => [Date],
        ReportParameterTypes.DateRange => [From, To],
        ReportParameterTypes.ObjectMulti => [Objects],
        ReportParameterTypes.ForemanMulti => [Foremen],
        ReportParameterTypes.Enum => [Choice],
        ReportParameterTypes.Bool => [YesNo],
        ReportParameterTypes.Number => [Number],
        ReportParameterTypes.IncidentCode => [Incident],
        _ => [Text],
    };
}

/// <summary>
/// The wizard's state, which lives entirely in the draft (plan/08 §4). A report's questions differ from report to
/// report, so the flow cannot have one step per question; instead it has one step per <em>kind</em> of question and
/// walks a list built when the report was chosen. This class is that list and the place in it.
/// <para>
/// Everything here is read and written by name: a draft outlives a deployment, and a wizard that could not read
/// yesterday's draft would strand somebody halfway through a report.
/// </para>
/// </summary>
public static class ReportWizard
{
    /// <summary>The chosen report's code.</summary>
    public const string ReportKey = "report";

    /// <summary>Where in the list of questions we are.</summary>
    public const string IndexKey = "question";

    /// <summary>The screens, in order — one entry per screen, so a period contributes two.</summary>
    public const string StepsKey = "question_steps";

    /// <summary>The parameter each screen answers, parallel to <see cref="StepsKey"/>.</summary>
    public const string ParametersKey = "question_params";

    /// <summary>The answers so far, as the JSON that will be stored with the run.</summary>
    public const string AnswersKey = "answers";

    /// <summary>The report codes the first screen offered, so a tap is matched without asking the database again.</summary>
    public const string OfferedReportsKey = "offered_reports";

    /// <summary>The ids the current multi-select offered, and the ones ticked so far.</summary>
    public const string OfferedKey = "offered";

    public const string SelectedKey = "selected";

    /// <summary>Which page of a long list is on screen.</summary>
    public const string PageKey = "page";

    /// <summary>The run a finished wizard produced, for 🔁 and for the two file buttons.</summary>
    public const string RunKey = "run";

    /// <summary>Lays out the questions of this report as screens, and puts the flow at the first of them.</summary>
    public static void Begin(FlowDraft draft, ReportInfo report)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(report);

        List<string> steps = [];
        List<string> parameters = [];
        foreach (ReportParameter parameter in report.Parameters.OrderBy(static parameter => parameter.SortOrder))
        {
            foreach (string step in ReportSteps.For(parameter.Type))
            {
                steps.Add(step);
                parameters.Add(parameter.Code);
            }
        }

        draft.Set(ReportKey, report.Code);
        draft.SetList(StepsKey, steps);
        draft.SetList(ParametersKey, parameters);
        draft.Set(IndexKey, 0);
        draft.Set(AnswersKey, "{}");
        Clear(draft);
    }

    public static string? Report(FlowDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.Get<string>(ReportKey);
    }

    public static int Index(FlowDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft.Get<int>(IndexKey);
    }

    /// <summary>The parameter the screen on display is answering; <see langword="null"/> on the summary.</summary>
    public static ReportParameter? Current(FlowDraft draft, ReportInfo report)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(report);

        IReadOnlyList<string> parameters = draft.GetList<string>(ParametersKey);
        int index = Index(draft);
        return index >= 0 && index < parameters.Count
            ? report.Parameters.FirstOrDefault(parameter => parameter.Code == parameters[index])
            : null;
    }

    /// <summary>Which screen is on display; <see cref="ReportSteps.Summary"/> once the questions are done.</summary>
    public static string CurrentStep(FlowDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        IReadOnlyList<string> steps = draft.GetList<string>(StepsKey);
        int index = Index(draft);
        return index >= 0 && index < steps.Count ? steps[index] : ReportSteps.Summary;
    }

    /// <summary>Moves to the screen after this one and says which it is.</summary>
    public static StepResult Advance(FlowDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        Clear(draft);
        int next = Index(draft) + 1;
        draft.Set(IndexKey, next);

        IReadOnlyList<string> steps = draft.GetList<string>(StepsKey);
        return StepResult.Next(next < steps.Count ? steps[next] : ReportSteps.Summary);
    }

    /// <summary>
    /// Skips the rest of this question's screens — what «Сьогодні» on the "з" screen does: a preset fills both ends
    /// of a period at once, and asking "до?" afterwards would be asking something already answered.
    /// </summary>
    public static StepResult AdvancePast(FlowDraft draft, string parameterCode)
    {
        ArgumentNullException.ThrowIfNull(draft);

        Clear(draft);
        IReadOnlyList<string> parameters = draft.GetList<string>(ParametersKey);
        IReadOnlyList<string> steps = draft.GetList<string>(StepsKey);

        int next = Index(draft) + 1;
        while (next < parameters.Count && parameters[next] == parameterCode)
        {
            next++;
        }

        draft.Set(IndexKey, next);
        return StepResult.Next(next < steps.Count ? steps[next] : ReportSteps.Summary);
    }

    /// <summary>
    /// ◀️ Назад brought the person to the screen with this code: the place moves back to the nearest earlier
    /// question that screen asks, and what was ticked for it comes back from the answers, so the list is seen as it
    /// was left. Nowhere to move — the screen is not a question, or the place is already at its first — leaves it.
    /// </summary>
    public static void Retreat(FlowDraft draft, string stepCode)
    {
        ArgumentNullException.ThrowIfNull(draft);

        IReadOnlyList<string> steps = draft.GetList<string>(StepsKey);
        for (int earlier = Math.Min(Index(draft), steps.Count) - 1; earlier >= 0; earlier--)
        {
            if (steps[earlier] != stepCode)
            {
                continue;
            }

            Clear(draft);
            draft.Set(IndexKey, earlier);
            IReadOnlyList<string> parameters = draft.GetList<string>(ParametersKey);
            if (earlier < parameters.Count && Answers(draft).Ids(parameters[earlier]) is { Count: > 0 } ticked)
            {
                draft.SetList(SelectedKey, ticked);
            }

            return;
        }
    }

    /// <summary>Back to the first question, which is what ✏️ on the summary means.</summary>
    public static StepResult Restart(FlowDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        Clear(draft);
        draft.Set(IndexKey, 0);
        IReadOnlyList<string> steps = draft.GetList<string>(StepsKey);
        return StepResult.Next(steps.Count > 0 ? steps[0] : ReportSteps.Summary);
    }

    public static ReportAnswers Answers(FlowDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return ReportAnswers.Parse(draft.Get<string>(AnswersKey));
    }

    public static void Save(FlowDraft draft, ReportInfo report, ReportAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(answers);
        draft.Set(AnswersKey, answers.ToJson(report));
    }

    /// <summary>The scratch of one multi-select screen, forgotten the moment the flow moves on.</summary>
    public static void Clear(FlowDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        draft.Remove(OfferedKey);
        draft.Remove(SelectedKey);
        draft.Remove(PageKey);
    }

    /// <summary>The action a numbered button carries, and the number behind it.</summary>
    public static bool TryIndex(string? action, int count, out int index)
    {
        index = -1;
        return action is not null
            && int.TryParse(action, NumberStyles.None, CultureInfo.InvariantCulture, out index)
            && index >= 0
            && index < count;
    }
}
