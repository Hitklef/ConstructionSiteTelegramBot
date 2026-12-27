using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Localization;

namespace IBK.Bots.Core.Reports;

/// <summary>
/// 📈 Звіти (plan/19 §4). One flow for every report there will ever be: it asks the questions the chosen report
/// declares, in the order it declares them, and each screen is written once for a <em>kind</em> of question rather
/// than for a question. Adding a report in part 22 adds no screen and no code.
/// <para>
/// It is Core's own flow, like the question "why?" of part 25, because the engine belongs to the platform and not to
/// any module. It is never in the main menu: a module's screen offers it (the office's 📥, the admin's ⚙️) and the
/// engine checks the person's roles again when they choose a report, because a list is never a permission.
/// </para>
/// </summary>
public sealed class ReportsFlow(ReportService service, ReportCards cards, IObjectDirectory objects, IUserDirectory users) : IFlow
{
    public const string FlowCode = "core.reports";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Core;

    public string MenuKey => "report.menu";

    public IReadOnlyList<IStep> Steps { get; } =
    [
        new PickReportStep(service, cards),
        new ReportDateStep(service, cards),
        new PeriodStartStep(service, cards),
        new PeriodEndStep(service, cards),
        new ObjectFilterStep(service, cards, objects),
        new ForemanFilterStep(service, cards, users),
        new ChoiceFilterStep(service, cards),
        new FlagFilterStep(service, cards),
        new NumberFilterStep(service, cards),
        new TextFilterStep(service, cards),
        new IncidentFilterStep(service, cards),
        new RunReportStep(service, cards),
    ];
}

/// <summary>
/// The shape every screen of the wizard shares: it knows which report it belongs to and which question it is
/// answering, and it never has to look either of them up twice. A screen whose report has gone — deactivated between
/// two taps — ends the flow with a sentence rather than an exception.
/// </summary>
internal abstract class ReportStep(ReportService service, ReportCards cards) : IStep
{
    public abstract string Code { get; }

    public virtual StepInput Accepts => StepInput.Buttons;

    protected ReportService Service => service;

    protected ReportCards Cards => cards;

    /// <summary>
    /// The wizard keeps its own place in the draft and the engine keeps the path on its stack; ◀️ Назад moves the
    /// second, and this is where the first follows — before the step decides whether it has anything to ask. Until
    /// part 21's third review only the stack moved, and the previous question's screen came up asking the question
    /// after it: a day typed there landed in the objects filter.
    /// </summary>
    public async Task<StepResult?> EnterAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Returning)
        {
            ReportWizard.Retreat(context.Draft, Code);
        }

        return await ArriveAsync(context, cancellationToken);
    }

    /// <summary>What <see cref="IStep.EnterAsync"/> decides once the wizard's place is right: nothing to ask, or a screen.</summary>
    protected virtual async Task<StepResult?> ArriveAsync(FlowContext context, CancellationToken cancellationToken) =>
        await service.FindAsync(context, cancellationToken) is null ? StepResult.Menu : null;

    public abstract Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken);

    public abstract Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken);

    /// <summary>The breadcrumb: 🤖 Звіти › the report's name.</summary>
    protected string Where(FlowContext context, ReportInfo? report) =>
        "📊 " + context.Text("report.title") + (report is null ? string.Empty : " › " + cards.Name(report, context.Language));

    /// <summary>The question's own hint, when the definition gave it one; otherwise the screen's own.</summary>
    protected static string What(FlowContext context, ReportParameter? parameter, string fallbackKey) =>
        parameter?.HintKey is { Length: > 0 } key && context.Texts.Has(key, context.Language)
            ? context.Text(key)
            : context.Text(fallbackKey);

    /// <summary>«Пропустити» — offered only where the report says the answer is optional.</summary>
    protected static IEnumerable<ScreenOption> Skip(FlowContext context, ReportParameter? parameter) =>
        parameter is { Required: false } ? [context.Option(SkipAction, "report.skip")] : [];

    protected const string SkipAction = "skip";
}

/// <summary>
/// Which report. The list is what this person's roles allow and an administrator has left switched on — asked of the
/// database rather than of the definitions in memory, because between deployments the database is where a report can
/// be switched off.
/// </summary>
internal sealed class PickReportStep(ReportService service, ReportCards cards) : ReportStep(service, cards)
{
    public override string Code => ReportSteps.Pick;

    /// <summary>Nothing to choose from is not an error; it is a person whose role has no reports.</summary>
    protected override Task<StepResult?> ArriveAsync(FlowContext context, CancellationToken cancellationToken) =>
        Task.FromResult<StepResult?>(null);

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        IReadOnlyList<ReportInfo> available = await Service.AvailableAsync(context.User, cancellationToken);
        context.Draft.SetList(ReportWizard.OfferedReportsKey, available.Select(static report => report.Code));

        if (available.Count == 0)
        {
            return new Screen(Where(context, null), context.Text("report.none")) { Keyboard = new ScreenKeyboard([]) };
        }

        return new Screen(Where(context, null), context.Text("report.pick.what"), context.Text("report.pick.next"))
        {
            Keyboard = ScreenKeyboard.Column(
                available.Select((report, index) => ScreenOption.Literal(
                    index.ToString(CultureInfo.InvariantCulture),
                    Cards.Name(report, context.Language)))),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        IReadOnlyList<string> offered = context.Draft.GetList<string>(ReportWizard.OfferedReportsKey);
        if (!ReportWizard.TryIndex(input.Button, offered.Count, out int index))
        {
            return StepResult.Stay(context.Text("report.pick.hint"));
        }

        // Authorised here, against the catalogue and this person's roles — never against what the button said.
        IReadOnlyList<ReportInfo> available = await Service.AvailableAsync(context.User, cancellationToken);
        if (available.FirstOrDefault(report => report.Code == offered[index]) is not { } chosen)
        {
            return StepResult.Stay(context.Text("report.pick.hint"));
        }

        ReportWizard.Begin(context.Draft, chosen);
        return StepResult.Next(ReportWizard.CurrentStep(context.Draft));
    }
}

/// <summary>A single day: today and yesterday as buttons, anything else typed — the date picker of UI_KIT §4.</summary>
internal sealed class ReportDateStep(ReportService service, ReportCards cards) : ReportStep(service, cards)
{
    public override string Code => ReportSteps.Date;

    public override StepInput Accepts => StepInput.Text;

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        ReportInfo? report = await Service.FindAsync(context, cancellationToken);
        ReportParameter? parameter = report is null ? null : ReportWizard.Current(context.Draft, report);
        DateOnly today = Formats.Today(context.Clock);

        return new Screen(Where(context, report), What(context, parameter, "report.date.what"), context.Text("report.date.next"))
        {
            Keyboard = ScreenKeyboard.Pairs(
            [
                context.Option("today", "date.today", Formats.Day(today)),
                context.Option("yesterday", "date.yesterday", Formats.Day(today.AddDays(-1))),
                .. Skip(context, parameter),
            ]),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (await Service.FindAsync(context, cancellationToken) is not { } report
            || ReportWizard.Current(context.Draft, report) is not { } parameter)
        {
            return StepResult.Menu;
        }

        if (input.IsButton(SkipAction) && !parameter.Required)
        {
            return ReportWizard.Advance(context.Draft);
        }

        DateOnly today = Formats.Today(context.Clock);
        DateOnly? chosen = input.Button switch
        {
            "today" => today,
            "yesterday" => today.AddDays(-1),
            _ => Formats.TryParseDay(input.Text, today, out DateOnly typed) ? typed : null,
        };

        if (chosen is not { } day)
        {
            return StepResult.Stay(context.Text("date.format_error"));
        }

        ReportAnswers answers = ReportWizard.Answers(context.Draft);
        answers.SetDay(parameter.Code, day);
        ReportWizard.Save(context.Draft, report, answers);
        return ReportWizard.Advance(context.Draft);
    }
}

/// <summary>
/// "З якої дати?" — and the three presets that answer both ends at once. A person asking for this month does not
/// want two questions, so «Цей місяць» fills the period and skips the second screen; «Від першого запису» answers
/// only the start, because its other end is still a choice.
/// </summary>
internal sealed class PeriodStartStep(ReportService service, ReportCards cards) : ReportStep(service, cards)
{
    public const string Today = "today";

    public const string Month = "month";

    public const string LastMonth = "last_month";

    public const string First = "first";

    public override string Code => ReportSteps.From;

    public override StepInput Accepts => StepInput.Text;

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        ReportInfo? report = await Service.FindAsync(context, cancellationToken);
        ReportParameter? parameter = report is null ? null : ReportWizard.Current(context.Draft, report);
        DateOnly today = Formats.Today(context.Clock);
        DateOnly first = parameter is null ? today : (await Service.BoundsAsync(parameter, cancellationToken)).First;

        return new Screen(Where(context, report), What(context, parameter, "report.from.what"), context.Text("report.from.next"))
        {
            Keyboard = ScreenKeyboard.Pairs(
            [
                context.Option(Today, "report.preset.today", Formats.Day(today)),
                context.Option(Month, "report.preset.month"),
                context.Option(LastMonth, "report.preset.last_month"),
                context.Option(First, "report.preset.first", Formats.FullDay(first)),
            ]),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (await Service.FindAsync(context, cancellationToken) is not { } report
            || ReportWizard.Current(context.Draft, report) is not { } parameter)
        {
            return StepResult.Menu;
        }

        DateOnly today = Formats.Today(context.Clock);
        ReportAnswers answers = ReportWizard.Answers(context.Draft);

        switch (input.Button)
        {
            case Today:
                answers.SetRange(parameter.Code, today, today);
                ReportWizard.Save(context.Draft, report, answers);
                return ReportWizard.AdvancePast(context.Draft, parameter.Code);
            case Month:
                answers.SetRange(parameter.Code, new DateOnly(today.Year, today.Month, 1), today);
                ReportWizard.Save(context.Draft, report, answers);
                return ReportWizard.AdvancePast(context.Draft, parameter.Code);
            case LastMonth:
                DateOnly start = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
                answers.SetRange(parameter.Code, start, start.AddMonths(1).AddDays(-1));
                ReportWizard.Save(context.Draft, report, answers);
                return ReportWizard.AdvancePast(context.Draft, parameter.Code);
            case First:
                answers.SetRange(parameter.Code, (await Service.BoundsAsync(parameter, cancellationToken)).First, null);
                ReportWizard.Save(context.Draft, report, answers);
                return ReportWizard.Advance(context.Draft);
            default:
                if (!Formats.TryParseDay(input.Text, today, out DateOnly typed))
                {
                    return StepResult.Stay(context.Text("date.format_error"));
                }

                answers.SetRange(parameter.Code, typed, null);
                ReportWizard.Save(context.Draft, report, answers);
                return ReportWizard.Advance(context.Draft);
        }
    }
}

/// <summary>"До якої дати?" — today, the last record, or a typed day. The start is already in the answers.</summary>
internal sealed class PeriodEndStep(ReportService service, ReportCards cards) : ReportStep(service, cards)
{
    public const string Today = "today";

    public const string Last = "last";

    public override string Code => ReportSteps.To;

    public override StepInput Accepts => StepInput.Text;

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        ReportInfo? report = await Service.FindAsync(context, cancellationToken);
        ReportParameter? parameter = report is null ? null : ReportWizard.Current(context.Draft, report);
        DateOnly today = Formats.Today(context.Clock);
        DateOnly last = parameter is null ? today : (await Service.BoundsAsync(parameter, cancellationToken)).Last;

        return new Screen(Where(context, report), What(context, parameter, "report.to.what"), context.Text("report.to.next"))
        {
            Keyboard = ScreenKeyboard.Pairs(
            [
                context.Option(Today, "report.preset.today", Formats.Day(today)),
                context.Option(Last, "report.preset.last", Formats.FullDay(last)),
            ]),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (await Service.FindAsync(context, cancellationToken) is not { } report
            || ReportWizard.Current(context.Draft, report) is not { } parameter)
        {
            return StepResult.Menu;
        }

        DateOnly today = Formats.Today(context.Clock);
        DateOnly? end = input.Button switch
        {
            Today => today,
            Last => (await Service.BoundsAsync(parameter, cancellationToken)).Last,
            _ => Formats.TryParseDay(input.Text, today, out DateOnly typed) ? typed : null,
        };

        if (end is not { } chosen)
        {
            return StepResult.Stay(context.Text("date.format_error"));
        }

        ReportAnswers answers = ReportWizard.Answers(context.Draft);
        (DateOnly? from, DateOnly? _) = answers.Range(parameter.Code);
        if (from is { } start && chosen < start)
        {
            return StepResult.Stay(context.Text("report.to.before"));
        }

        answers.SetRange(parameter.Code, from, chosen);
        ReportWizard.Save(context.Draft, report, answers);
        return ReportWizard.Advance(context.Draft);
    }
}

/// <summary>
/// A list somebody ticks: objects, or the foremen of those objects. One screen for both, because the only thing that
/// differs is where the names come from — and «Усі» is not a selection of everything but the absence of one, which
/// is exactly what every report function reads a <see langword="null"/> argument as.
/// </summary>
internal abstract class MultiSelectStep(ReportService service, ReportCards cards) : ReportStep(service, cards)
{
    /// <summary>How many names fit on a screen before it needs a second page (UI_KIT §4 is 10 for one column of one).</summary>
    public const int PageSize = 8;

    public const string AllAction = "all";

    public const string DoneAction = "done";

    public const string NextPageAction = "page_next";

    public const string PreviousPageAction = "page_back";

    /// <summary>The names to offer, in the order they are offered; empty means the step has nothing to ask.</summary>
    protected abstract Task<IReadOnlyList<(long Id, string Name)>> ChoicesAsync(
        FlowContext context,
        ReportInfo report,
        CancellationToken cancellationToken);

    protected abstract string WhatKey { get; }

    protected abstract string EmptyKey { get; }

    /// <summary>A filter with nothing to filter by is not a question; the wizard passes over it.</summary>
    protected override async Task<StepResult?> ArriveAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (await Service.FindAsync(context, cancellationToken) is not { } report)
        {
            return StepResult.Menu;
        }

        return (await ChoicesAsync(context, report, cancellationToken)).Count == 0
            ? ReportWizard.Advance(context.Draft)
            : null;
    }

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        ReportInfo? report = await Service.FindAsync(context, cancellationToken);
        ReportParameter? parameter = report is null ? null : ReportWizard.Current(context.Draft, report);
        IReadOnlyList<(long Id, string Name)> choices = report is null ? [] : await ChoicesAsync(context, report, cancellationToken);
        if (choices.Count == 0)
        {
            return new Screen(Where(context, report), context.Text(EmptyKey)) { Keyboard = new ScreenKeyboard([]) };
        }

        int pages = (choices.Count + PageSize - 1) / PageSize;
        int page = Math.Clamp(context.Draft.Get<int>(ReportWizard.PageKey), 0, pages - 1);
        IReadOnlyList<(long Id, string Name)> visible = [.. choices.Skip(page * PageSize).Take(PageSize)];
        IReadOnlyList<long> selected = context.Draft.GetList<long>(ReportWizard.SelectedKey);
        context.Draft.SetList(ReportWizard.OfferedKey, visible.Select(static choice => choice.Id));

        List<ScreenOption> options =
        [
            .. visible.Select((choice, index) => ScreenOption.Literal(
                index.ToString(CultureInfo.InvariantCulture),
                (selected.Contains(choice.Id) ? "✅ " : string.Empty) + choice.Name)),
        ];

        if (pages > 1)
        {
            options.Add(context.Option(PreviousPageAction, "report.page.back"));
            options.Add(context.Option(NextPageAction, "report.page.next"));
        }

        options.Add(context.Option(AllAction, "report.all"));
        if (selected.Count > 0)
        {
            options.Add(context.Option(DoneAction, "report.done", selected.Count));
        }

        return new Screen(
            Where(context, report),
            What(context, parameter, WhatKey),
            context.Text("report.multi.next"))
        {
            Keyboard = ScreenKeyboard.Pairs(options),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (await Service.FindAsync(context, cancellationToken) is not { } report
            || ReportWizard.Current(context.Draft, report) is not { } parameter)
        {
            return StepResult.Menu;
        }

        IReadOnlyList<(long Id, string Name)> choices = await ChoicesAsync(context, report, cancellationToken);
        int pages = Math.Max(1, (choices.Count + PageSize - 1) / PageSize);
        int page = Math.Clamp(context.Draft.Get<int>(ReportWizard.PageKey), 0, pages - 1);

        if (input.IsButton(AllAction))
        {
            return Answer(context, report, parameter, null);
        }

        if (input.IsButton(DoneAction))
        {
            IReadOnlyList<long> selected = context.Draft.GetList<long>(ReportWizard.SelectedKey);
            if (selected.Count == 0)
            {
                return StepResult.Stay(context.Text("report.multi.hint"));
            }

            // Checked against what this person may actually see, not against what the buttons carried.
            return Answer(context, report, parameter, [.. selected.Where(id => choices.Any(choice => choice.Id == id))]);
        }

        if (input.IsButton(NextPageAction) || input.IsButton(PreviousPageAction))
        {
            int step = input.IsButton(NextPageAction) ? 1 : -1;
            context.Draft.Set(ReportWizard.PageKey, (page + step + pages) % pages);
            return StepResult.Redraw();
        }

        IReadOnlyList<long> offered = context.Draft.GetList<long>(ReportWizard.OfferedKey);
        if (!ReportWizard.TryIndex(input.Button, offered.Count, out int index))
        {
            return StepResult.Stay(context.Text("report.multi.hint"));
        }

        // A second tap on a name unticks it: one button, both directions, no second screen.
        List<long> ticked = [.. context.Draft.GetList<long>(ReportWizard.SelectedKey)];
        long id = offered[index];
        if (!ticked.Remove(id))
        {
            ticked.Add(id);
        }

        context.Draft.SetList(ReportWizard.SelectedKey, ticked);
        return StepResult.Redraw();
    }

    /// <summary>Stores the answer — a list, or nothing at all for «усі» — and moves on.</summary>
    private static StepResult Answer(FlowContext context, ReportInfo report, ReportParameter parameter, IReadOnlyList<long>? ids)
    {
        ReportAnswers answers = ReportWizard.Answers(context.Draft);
        answers.SetIds(parameter.Code, ids);
        ReportWizard.Save(context.Draft, report, answers);
        return ReportWizard.Advance(context.Draft);
    }
}

/// <summary>Which objects. A foreman is offered his own; anybody who reports across sites is offered all of them.</summary>
internal sealed class ObjectFilterStep(ReportService service, ReportCards cards, IObjectDirectory objects) : MultiSelectStep(service, cards)
{
    public override string Code => ReportSteps.Objects;

    protected override string WhatKey => "report.objects.what";

    protected override string EmptyKey => "report.objects.none";

    protected override Task<IReadOnlyList<(long Id, string Name)>> ChoicesAsync(
        FlowContext context,
        ReportInfo report,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        IReadOnlyList<ObjectInfo> available = context.User.HasRole(RoleCodes.Foreman) && !context.User.HasRole(RoleCodes.Admin) && !context.User.HasRole(RoleCodes.Office)
            ? objects.ForUser(context.User.Id)
            : objects.Active();

        return Task.FromResult<IReadOnlyList<(long, string)>>(
            [.. available.OrderBy(static item => item.Name, StringComparer.CurrentCulture).Select(static item => (item.Id, item.Name))]);
    }
}

/// <summary>
/// Which foremen — narrowed by the objects answered before, when the definition says so (<c>depends_on</c>). That is
/// the whole point of the dependency: offering a foreman who has never worked on the chosen site is offering a filter
/// that returns nothing.
/// </summary>
internal sealed class ForemanFilterStep(ReportService service, ReportCards cards, IUserDirectory users)
    : MultiSelectStep(service, cards)
{
    public override string Code => ReportSteps.Foremen;

    protected override string WhatKey => "report.foremen.what";

    protected override string EmptyKey => "report.foremen.none";

    protected override Task<IReadOnlyList<(long Id, string Name)>> ChoicesAsync(
        FlowContext context,
        ReportInfo report,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(report);

        ReportParameter? parameter = ReportWizard.Current(context.Draft, report);
        IReadOnlyList<long>? chosen = parameter?.DependsOn is { } dependency
            ? ReportWizard.Answers(context.Draft).Ids(dependency)
            : null;

        IEnumerable<UserInfo> foremen = chosen is { Count: > 0 }
            ? chosen.SelectMany(users.AssignedTo).DistinctBy(static person => person.Id)
            : users.WithRole(RoleCodes.Foreman);

        return Task.FromResult<IReadOnlyList<(long, string)>>(
            [.. foremen
                .Where(static person => person.CanWork)
                .OrderBy(static person => person.FullName, StringComparer.CurrentCulture)
                .Select(static person => (person.Id, person.FullName))]);
    }
}

/// <summary>One of the choices the definition itself lists.</summary>
internal sealed class ChoiceFilterStep(ReportService service, ReportCards cards) : ReportStep(service, cards)
{
    public override string Code => ReportSteps.Choice;

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        ReportInfo? report = await Service.FindAsync(context, cancellationToken);
        ReportParameter? parameter = report is null ? null : ReportWizard.Current(context.Draft, report);
        IReadOnlyList<ReportOption> options = parameter?.Options ?? [];

        return new Screen(Where(context, report), What(context, parameter, "report.choice.what"), context.Text("report.choice.next"))
        {
            Keyboard = ScreenKeyboard.Pairs(
            [
                .. options.Select(option => context.Option(option.Value, option.LabelKey)),
                .. Skip(context, parameter),
            ]),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (await Service.FindAsync(context, cancellationToken) is not { } report
            || ReportWizard.Current(context.Draft, report) is not { } parameter)
        {
            return StepResult.Menu;
        }

        if (input.IsButton(SkipAction) && !parameter.Required)
        {
            return ReportWizard.Advance(context.Draft);
        }

        if (input.Button is not { } value || !parameter.Options.Any(option => option.Value == value))
        {
            return StepResult.Stay(context.Text("report.choice.hint"));
        }

        ReportAnswers answers = ReportWizard.Answers(context.Draft);
        answers.SetText(parameter.Code, value);
        ReportWizard.Save(context.Draft, report, answers);
        return ReportWizard.Advance(context.Draft);
    }
}

/// <summary>Так / Ні.</summary>
internal sealed class FlagFilterStep(ReportService service, ReportCards cards) : ReportStep(service, cards)
{
    public override string Code => ReportSteps.YesNo;

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        ReportInfo? report = await Service.FindAsync(context, cancellationToken);
        ReportParameter? parameter = report is null ? null : ReportWizard.Current(context.Draft, report);

        return new Screen(Where(context, report), What(context, parameter, "report.yesno.what"))
        {
            Keyboard = ScreenKeyboard.Pairs(
            [
                context.Option("yes", "report.yes"),
                context.Option("no", "report.no"),
                .. Skip(context, parameter),
            ]),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (await Service.FindAsync(context, cancellationToken) is not { } report
            || ReportWizard.Current(context.Draft, report) is not { } parameter)
        {
            return StepResult.Menu;
        }

        if (input.IsButton(SkipAction) && !parameter.Required)
        {
            return ReportWizard.Advance(context.Draft);
        }

        if (input.Button is not ("yes" or "no"))
        {
            return StepResult.Stay(context.Text("report.yesno.hint"));
        }

        ReportAnswers answers = ReportWizard.Answers(context.Draft);
        answers.SetFlag(parameter.Code, input.Button == "yes");
        ReportWizard.Save(context.Draft, report, answers);
        return ReportWizard.Advance(context.Draft);
    }
}

/// <summary>A number, typed.</summary>
internal sealed class NumberFilterStep(ReportService service, ReportCards cards) : ReportStep(service, cards)
{
    public override string Code => ReportSteps.Number;

    public override StepInput Accepts => StepInput.Text;

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        ReportInfo? report = await Service.FindAsync(context, cancellationToken);
        ReportParameter? parameter = report is null ? null : ReportWizard.Current(context.Draft, report);
        return new Screen(Where(context, report), What(context, parameter, "report.number.what"))
        {
            Keyboard = ScreenKeyboard.Pairs([.. Skip(context, parameter)]),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (await Service.FindAsync(context, cancellationToken) is not { } report
            || ReportWizard.Current(context.Draft, report) is not { } parameter)
        {
            return StepResult.Menu;
        }

        if (input.IsButton(SkipAction) && !parameter.Required)
        {
            return ReportWizard.Advance(context.Draft);
        }

        if (!decimal.TryParse(
                input.Text?.Replace(',', '.'),
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out decimal number))
        {
            return StepResult.Stay(context.Text("report.number.hint"));
        }

        ReportAnswers answers = ReportWizard.Answers(context.Draft);
        answers.SetNumber(parameter.Code, number);
        ReportWizard.Save(context.Draft, report, answers);
        return ReportWizard.Advance(context.Draft);
    }
}

/// <summary>Free text.</summary>
internal sealed class TextFilterStep(ReportService service, ReportCards cards) : ReportStep(service, cards)
{
    /// <summary>Long enough to be a search, short enough not to be a paste of a document.</summary>
    public const int MaximumLength = 200;

    public override string Code => ReportSteps.Text;

    public override StepInput Accepts => StepInput.Text;

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        ReportInfo? report = await Service.FindAsync(context, cancellationToken);
        ReportParameter? parameter = report is null ? null : ReportWizard.Current(context.Draft, report);
        return new Screen(Where(context, report), What(context, parameter, "report.text.what"))
        {
            Keyboard = ScreenKeyboard.Pairs([.. Skip(context, parameter)]),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (await Service.FindAsync(context, cancellationToken) is not { } report
            || ReportWizard.Current(context.Draft, report) is not { } parameter)
        {
            return StepResult.Menu;
        }

        if (input.IsButton(SkipAction) && !parameter.Required)
        {
            return ReportWizard.Advance(context.Draft);
        }

        if (input.Text is not { Length: > 0 } text || text.Length > MaximumLength)
        {
            return StepResult.Stay(context.Text("report.text.hint"));
        }

        ReportAnswers answers = ReportWizard.Answers(context.Draft);
        answers.SetText(parameter.Code, text);
        ReportWizard.Save(context.Draft, report, answers);
        return ReportWizard.Advance(context.Draft);
    }
}

/// <summary>An incident code — <c>EX-3F7K</c> — checked before it becomes an argument (plan/06 §4).</summary>
internal sealed class IncidentFilterStep(ReportService service, ReportCards cards) : ReportStep(service, cards)
{
    public override string Code => ReportSteps.Incident;

    public override StepInput Accepts => StepInput.Text;

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        ReportInfo? report = await Service.FindAsync(context, cancellationToken);
        ReportParameter? parameter = report is null ? null : ReportWizard.Current(context.Draft, report);
        return new Screen(Where(context, report), What(context, parameter, "report.incident.what"))
        {
            Keyboard = new ScreenKeyboard([]),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (await Service.FindAsync(context, cancellationToken) is not { } report
            || ReportWizard.Current(context.Draft, report) is not { } parameter)
        {
            return StepResult.Menu;
        }

        string code = input.Text?.Trim().ToUpperInvariant() ?? string.Empty;
        if (!IncidentCode.IsCode(code))
        {
            return StepResult.Stay(context.Text("report.incident.hint"));
        }

        ReportAnswers answers = ReportWizard.Answers(context.Draft);
        answers.SetText(parameter.Code, code);
        ReportWizard.Save(context.Draft, report, answers);
        return ReportWizard.Advance(context.Draft);
    }
}

/// <summary>
/// What is about to be asked, and ▶. The count check happens here, before anything is run: a combination of filters
/// that cannot return a row is answered with a sentence and a chance to change them, not with an empty file
/// (plan/19 §4).
/// </summary>
internal sealed class RunReportStep(ReportService service, ReportCards cards) : ReportStep(service, cards)
{
    public const string RunAction = "run";

    public const string EditAction = "edit";

    public const string CancelAction = "cancel";

    public override string Code => ReportSteps.Summary;

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        ReportInfo? report = await Service.FindAsync(context, cancellationToken);
        ReportAnswers answers = ReportWizard.Answers(context.Draft);
        string filters = report is null ? string.Empty : Cards.Filters(report, answers, context.Language);

        return new Screen(Where(context, report), context.Text("report.summary.what"), context.Text("report.summary.next"))
        {
            Details = filters.Length > 0 ? [filters] : [],
            Keyboard = ScreenKeyboard.Pairs(
            [
                context.Option(RunAction, "report.run"),
                context.Option(EditAction, "report.edit"),
                context.Option(CancelAction, "report.cancel"),
            ]),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (await Service.FindAsync(context, cancellationToken) is not { } report)
        {
            return StepResult.Menu;
        }

        return input.Button switch
        {
            EditAction => ReportWizard.Restart(context.Draft),
            CancelAction => StepResult.Finish(new FlowResult(ProcessingStates.Cancelled, context.Text("report.cancelled"))),
            RunAction => await Service.RunAsync(context, report, cancellationToken),
            _ => StepResult.Stay(context.Text("report.summary.hint")),
        };
    }
}
