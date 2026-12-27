using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Ui;
using IBK.Bots.Staffing.Application.Abstractions;
using IBK.Bots.Staffing.Domain;

namespace IBK.Bots.Staffing.Infrastructure.Flows;

/// <summary>
/// The one conversation of this module (plan/14 §4): object → day → who worked → the card. A foreman with several
/// objects needs three taps and one message; with one object the picker skips itself and he needs two. Nothing here
/// is asked twice and nothing is asked that the platform already knows.
/// <para>
/// «📋 Мої записи» hangs off the day screen — the first screen a foreman with one object sees — because checking
/// what is already submitted is the other reason to open this module, and it must not cost a step on the way in.
/// </para>
/// </summary>
public sealed class ReportFlow(IUserModuleState state, ReportService reports, PolicyGate policy) : IFlow
{
    public const string FlowCode = "staffing.report";

    /// <summary>What <c>confirm.staffing</c> is about (plan/05 §4): the setting is named after the module, not the flow.</summary>
    public const string PolicyFlow = "staffing";

    public const string ObjectStepCode = "object";

    public const string DayStepCode = "day";

    public const string NamesStepCode = "names";

    public const string ConfirmStepCode = "confirm";

    public const string RecordsStepCode = "records";

    /// <summary>The draft key of the work day, as <c>yyyy-MM-dd</c>.</summary>
    public const string DayKey = "day";

    /// <summary>The draft key of the names as they were written.</summary>
    public const string NamesKey = "names";

    /// <summary>The draft key of the replace warning, computed once the day and the names are known.</summary>
    public const string ReplacesKey = "replaces";

    /// <summary>The draft key of the message the names arrived in, for the trail.</summary>
    public const string MessageKey = "message";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Staffing;

    public string MenuKey => StaffingTexts.Menu;

    public IReadOnlyList<IStep> Steps { get; } =
    [
        new ObjectStep(ObjectStepCode, ModuleCodes.Staffing, DayStepCode, state),
        new WorkDayStep(DayStepCode, NamesStepCode, RecordsStepCode),
        new NamesStep(NamesStepCode, ConfirmStepCode, reports),
        new ConfirmStep(
            ConfirmStepCode,
            ModuleCodes.Staffing,
            context => Summary(context, reports),
            (context, cancellationToken) => Complete(context, reports, cancellationToken),
            NamesStepCode,
            policy,
            PolicyFlow),
        new RecordsStep(RecordsStepCode, reports),
    ];

    /// <summary>The card's lines, from what the draft already holds — the card itself asks the database nothing.</summary>
    private static IReadOnlyList<string> Summary(FlowContext context, ReportService reports) =>
        reports.Cards.Summary(
            context.Site?.Name ?? string.Empty,
            ReportService.Day(context),
            [.. NameList.Parse(context.Draft.Get<string>(NamesKey), out _).Select(static person => person.Display)],
            context.Draft.Get<string>(ReplacesKey),
            context.Language);

    /// <summary>✅, or the card skipped by the policy: the report is written here and nowhere else.</summary>
    private static Task<FlowResult> Complete(FlowContext context, ReportService reports, CancellationToken cancellationToken)
    {
        IReadOnlyList<PersonName> people = NameList.Parse(context.Draft.Get<string>(NamesKey), out _);
        int messageId = int.TryParse(context.Draft.Get<string>(MessageKey), NumberStyles.None, CultureInfo.InvariantCulture, out int id) ? id : 0;
        return reports.SubmitAsync(context, people, messageId, cancellationToken);
    }
}

/// <summary>
/// Which day the people worked (UI_KIT §4 <c>DatePicker</c>). The validation — format, calendar, not the future, not
/// older than <c>staffing.max_backdate_days</c> — is the platform's <see cref="DateStep"/>, instantiated and asked;
/// this step only draws one more button on the same screen, so that «📋 Мої записи» costs nobody a step.
/// </summary>
internal sealed record WorkDayStep(string Code, string NamesStep, string RecordsStep)
    : UiStep(Code, "date.title", NamesStep)
{
    private const string RecordsAction = "records";

    private DateStep Dates => new(Code, ModuleCodes.Staffing, NamesStep, ReportFlow.DayKey, ReportService.BackdateSetting);

    public override StepInput Accepts => StepInput.Text;

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        DateOnly today = Formats.Today(context.Clock);
        return Task.FromResult(new Screen(
            Where(context, ModuleCodes.Staffing, TitleKey),
            context.Text("date.what"),
            context.Text("date.next"))
        {
            Keyboard = ScreenKeyboard.Pairs(
            [
                context.Option("today", "date.today", Formats.Day(today)),
                context.Option("yesterday", "date.yesterday", Formats.Day(today.AddDays(-1))),
                context.Option(RecordsAction, "staffing.day.records"),
            ]),
        });
    }

    public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);

        return input.Button == RecordsAction
            ? Task.FromResult(StepResult.Next(RecordsStep))
            : Dates.HandleAsync(context, input, cancellationToken);
    }
}

/// <summary>
/// Who worked (UI_KIT §4 <c>TextPrompt</c>): one message, names separated by commas or new lines. When this person
/// reported for this object before, the previous list is offered as a button and shown in a copy block — «як учора»
/// is the difference between typing eight names every morning and pressing one button (plan/14 §4).
/// </summary>
internal sealed record NamesStep(string Code, string ConfirmStep, ReportService Reports)
    : UiStep(Code, "staffing.names.title", ConfirmStep)
{
    private const string YesterdayAction = "yesterday";

    public override StepInput Accepts => StepInput.Text;

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        StaffingReport? previous = await PreviousAsync(context, cancellationToken);
        List<ScreenOption> options = [];
        List<string> details = [];

        // Back from the card with ✏️: the list just typed is what the person wants to copy and correct, not last
        // time's (plan/14 §4 "names text step with CopyBlock"; until 2026-10-02 a typo meant retyping twelve names).
        if (context.Draft.Get<string>(ReportFlow.NamesKey) is { Length: > 0 } typed)
        {
            details.Add(context.Text("staffing.names.typed"));
            details.Add(typed);
        }

        if (previous is not null)
        {
            options.Add(context.Option(YesterdayAction, "staffing.names.yesterday", previous.PeopleCount.ToString(CultureInfo.InvariantCulture)));
            details.Add(context.Text("staffing.names.previous", Formats.Day(previous.WorkDate)));
            details.Add(previous.Line);
        }

        return new Screen(
            Where(context, ModuleCodes.Staffing, TitleKey),
            context.Text("staffing.names"),
            context.Text("staffing.names.next"))
        {
            Details = details,
            Monospace = details.Count > 0,
            Keyboard = ScreenKeyboard.Column(options),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        string? written = input.Button == YesterdayAction
            ? (await PreviousAsync(context, cancellationToken))?.Line
            : input.Text;

        IReadOnlyList<PersonName> people = NameList.Parse(written, out NameListProblem? problem);
        if (problem is { } refusal)
        {
            return StepResult.Stay(context.Text(refusal switch
            {
                NameListProblem.TooMany => "staffing.names.too_many",
                NameListProblem.TooLong => "staffing.names.too_long",
                _ => "staffing.names.hint",
            }, refusal == NameListProblem.TooMany ? NameList.MaximumPeople : PersonName.MaximumLength));
        }

        context.Draft.Set(ReportFlow.NamesKey, NameList.Write(people));
        context.Draft.Set(ReportFlow.MessageKey, input.MessageId.ToString(CultureInfo.InvariantCulture));

        // The card has to know whether this replaces somebody's report, and the card itself cannot ask the database.
        long objectId = context.Draft.ObjectId ?? 0;
        StaffingReport? existing = await Reports.CurrentAsync(objectId, ReportService.Day(context), cancellationToken);
        context.Draft.Set(
            ReportFlow.ReplacesKey,
            existing is null ? string.Empty : Reports.Cards.Replaces(Reports.AuthorName(existing.UserId), existing.SubmittedAt, context.Language));

        return Advance();
    }

    private Task<StaffingReport?> PreviousAsync(FlowContext context, CancellationToken cancellationToken) =>
        Reports.PreviousAsync(context.Draft.ObjectId ?? 0, context.User.Id, ReportService.Day(context), cancellationToken);
}

/// <summary>
/// 📋 Мої записи (plan/00 §5.1, plan/14 §4): every object of this foreman with what he sent today beside it, and
/// ↩️ for the ones still inside the cancel window. The objects with nothing yet are the point of the screen —
/// a list of what is done says nothing about what is not.
/// </summary>
internal sealed record RecordsStep(string Code, ReportService Reports) : UiStep(Code, "staffing.records.title", null)
{
    private const string UndoAction = "undo";

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        DateOnly day = Formats.Today(context.Clock);
        IReadOnlyList<StaffingReport> reports = await Reports.OfDayAsync(context.User.Id, day, cancellationToken);
        List<string> lines = [];
        List<ScreenOption> options = [];

        // «Усі об'єкти» may report on every site and is waiting on none of them: the list is the assigned ones and
        // whatever this person reported on today, not every object of the company marked «ще нема».
        IEnumerable<long> sites = context.User.AllObjects
            ? context.User.ObjectIds.Union(reports.Where(static report => report.IsCurrent).Select(static report => report.ObjectId))
            : context.User.ObjectIds;

        foreach (long objectId in sites)
        {
            // Only what stands counts. A report that was taken back leaves the object exactly as it was before it —
            // waiting — and saying «скасовано» there would read as "done, in a way" on the one screen that exists to
            // show what is still missing.
            string name = Reports.ObjectName(objectId);
            StaffingReport? report = reports.FirstOrDefault(candidate => candidate.ObjectId == objectId && candidate.IsCurrent);

            lines.Add(report is null ? Reports.Cards.Missing(name, context.Language) : Reports.Cards.Line(report, name, context.Language));
            if (report is not null && Reports.CanUndo(report, context.User))
            {
                options.Add(ScreenOption.Literal(
                    UndoAction + ":" + report.Id.ToString(CultureInfo.InvariantCulture),
                    context.Text("staffing.records.undo", name)));
            }
        }

        return new Screen(
            Where(context, ModuleCodes.Staffing, TitleKey),
            context.Text("staffing.records.what", Formats.Day(day)),
            context.Text("staffing.records.next", Reports.CancelWindow(context.User.Id, context.Draft.ObjectId)))
        {
            Details = lines,
            Keyboard = ScreenKeyboard.Column(options),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Button is not { } action || !action.StartsWith(UndoAction + ":", StringComparison.Ordinal)
            || !long.TryParse(action[(UndoAction.Length + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out long reportId))
        {
            return StepResult.Stay(context.Text("staffing.records.hint"));
        }

        // Redrawn, not repeated: the object whose report was just taken back is waiting again, and this screen is
        // the one place a foreman looks to see that.
        (string toast, _) = await Reports.CancelAsync(reportId, context.User, cancellationToken);
        return StepResult.Redraw(toast);
    }
}
