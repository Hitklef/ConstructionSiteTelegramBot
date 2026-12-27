using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Ui;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;

namespace IBK.Bots.Materials.Infrastructure.Flows;

/// <summary>
/// «📅 Дата доставки» on a request's card (plan/15 §10, plan/25 §10, 2026-10-07): the estimator approves a request
/// by saying when it will come — one date for the whole request, or one per line with «❌ Не замовляти» for a line
/// that will not be ordered — and that one decision makes every approved line «ordered» with its date. It is the
/// approval's own flow: Core opens it from ✅ with the approval's id and nothing is written until it ends.
/// </summary>
public sealed class RequestDecisionFlow(RequestService requests) : IFlow
{
    public const string FlowCode = "materials.request_decision";

    public const string WhenStepCode = "when";

    public const string LinesStepCode = "lines";

    /// <summary>The item-verdict change that says «ordered too» (plan/25 §10: a module's data travels in <c>Changes</c>).</summary>
    public const string OrderedChange = "ordered";

    /// <summary>The item-verdict change that carries the expected day, <c>yyyy-MM-dd</c>; absent for «без дати».</summary>
    public const string ExpectedChange = "expected_date";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Materials;

    /// <summary>Never on a menu: Core starts it from a card.</summary>
    public string MenuKey => "materials.decision.title";

    /// <summary>The estimator's and the administrator's: a foreman never dates his own request.</summary>
    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Office, RoleCodes.Admin];

    public IReadOnlyList<IStep> Steps { get; } =
    [
        new DecisionWhenStep(requests),
        new DecisionLinesStep(requests),
    ];

    /// <summary>The approval this conversation is about, as Core put it in the draft.</summary>
    internal static long ApprovalId(FlowContext context) =>
        long.TryParse(context.Draft.Get<string>(ApprovalFlowValues.ApprovalId), NumberStyles.None, CultureInfo.InvariantCulture, out long id) ? id : 0;

    /// <summary>The lines still waiting for this decision — the ones a date can be given to.</summary>
    internal static IReadOnlyList<RequestItem> Waiting(Request request) =>
        [.. request.Items.Where(static item => item.Status == RequestStatuses.New).OrderBy(static item => item.LineNo)];

    /// <summary>
    /// The day a button or a typed «дд.мм» means: the nearest such day ahead, a passed day refused. <c>skip</c> is «без
    /// дати». Returns false with the hint to show when the input is no day at all.
    /// </summary>
    internal static bool TryDay(FlowContext context, Input input, out DateOnly? day, out string? hint)
    {
        DateOnly today = Formats.Today(context.Clock);
        hint = null;
        day = input.Button switch
        {
            DecisionActions.Skip => null,
            DecisionActions.InThreeDays => today.AddDays(3),
            DecisionActions.InAWeek => today.AddDays(7),
            _ => Formats.TryParseDay(input.Text, today, out DateOnly typed, ahead: true) ? typed : null,
        };

        if (day is null && input.Button != DecisionActions.Skip)
        {
            hint = context.Text("materials.ordered.date.error", Formats.Day(today.AddDays(3)));
            return false;
        }

        if (day < today)
        {
            hint = context.Text("materials.ordered.date.past", Formats.Day(today.AddDays(3)));
            day = null;
            return false;
        }

        return true;
    }

    /// <summary>The three date choices every screen of this flow offers.</summary>
    internal static IEnumerable<ScreenOption> DateOptions(FlowContext context)
    {
        DateOnly today = Formats.Today(context.Clock);
        yield return context.Option(DecisionActions.InThreeDays, "materials.ordered.date.in3", Formats.Day(today.AddDays(3)));
        yield return context.Option(DecisionActions.InAWeek, "materials.ordered.date.in7", Formats.Day(today.AddDays(7)));
        yield return context.Option(DecisionActions.Skip, "materials.ordered.date.skip");
    }

    /// <summary>
    /// The decision itself, and what the estimator reads afterwards. Somebody quicker, or a role lost while choosing,
    /// is an answer rather than a failure; nothing was written either way.
    /// </summary>
    internal static async Task<StepResult> DecideAsync(
        FlowContext context,
        RequestService requests,
        Request request,
        IReadOnlyList<LineChoice> choices,
        CancellationToken cancellationToken)
    {
        List<ItemVerdict> items = [];
        foreach (LineChoice choice in choices)
        {
            if (choice.Reason is { } reason)
            {
                items.Add(new ItemVerdict(choice.ItemId, ItemVerdicts.Reject, reason));
                continue;
            }

            Dictionary<string, string> changes = new(StringComparer.Ordinal) { [OrderedChange] = "1" };
            if (choice.Expected is { } expected)
            {
                changes[ExpectedChange] = expected.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }

            items.Add(new ItemVerdict(choice.ItemId, ItemVerdicts.Approve, null, changes));
        }

        Result<Approval> decided = await requests.DecideAsync(
            ApprovalId(context),
            new ApprovalDecision(ItemVerdicts.Approve, null, items),
            context.User.Id,
            cancellationToken);

        if (!decided.TryGet(out Approval? approval))
        {
            string detail = decided.Error!.Code switch
            {
                ApprovalErrors.AlreadyDecided => context.Text("approval.already_decided", decided.Error.Detail),
                ApprovalErrors.Refused => decided.Error.Detail,
                _ => context.Text("approval.refused"),
            };
            return StepResult.Finish(new FlowResult(ProcessingStates.Failed, detail));
        }

        Request now = await requests.FindAsync(request.Id, cancellationToken) ?? request;
        return StepResult.Finish(new FlowResult(
            ProcessingStates.Done,
            context.Text(approval.Status == ApprovalStatuses.Rejected ? "materials.decision.done.rejected" : "materials.decision.done", now.PublicId),
            context.Text("materials.decision.done.next"))
        {
            Details = requests.Cards.Decided(now, context.Language),
            SubjectType = MaterialsSubjects.Request,
            SubjectId = now.Id,
        });
    }

    /// <summary>
    /// The approval is no longer this conversation's to decide: another estimator was first — then say who, as a press
    /// on a decided card does — or the foreman took the request back.
    /// </summary>
    internal static async Task<StepResult> GoneAsync(FlowContext context, RequestService requests, CancellationToken cancellationToken)
    {
        Approval? approval = await requests.ApprovalAsync(ApprovalId(context), cancellationToken);
        string text = approval is { IsOpen: false, DecidedBy: { } decider } && approval.Status != ApprovalStatuses.Cancelled
            ? context.Text("approval.already_decided", requests.AuthorName(decider))
            : context.Text("materials.decision.gone");
        return StepResult.Finish(new FlowResult(ProcessingStates.Failed, text));
    }

    /// <summary>What was chosen for one line: a day, «без дати», or a reason not to order it.</summary>
    internal sealed record LineChoice(long ItemId, DateOnly? Expected, string? Reason);
}

/// <summary>The actions of the decision flow's buttons.</summary>
internal static class DecisionActions
{
    public const string InThreeDays = "in3";

    public const string InAWeek = "in7";

    public const string Skip = "skip";

    public const string PerLine = "lines";

    public const string NotOrdered = "no";

    public const string Confirm = "ok";

    public const string Restart = "again";
}

/// <summary>
/// The first screen: the request, and when to expect it — one tap gives every waiting line that day; `📋 По позиціях`
/// goes line by line.
/// </summary>
internal sealed record DecisionWhenStep(RequestService Requests)
    : UiStep(RequestDecisionFlow.WhenStepCode, "materials.decision.title", RequestDecisionFlow.LinesStepCode)
{
    public override StepInput Accepts => StepInput.Text;

    /// <summary>Opened on a card somebody else has already answered, or a request taken back meanwhile: say so and go.</summary>
    public override async Task<StepResult?> EnterAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return await Requests.DecisionSubjectAsync(RequestDecisionFlow.ApprovalId(context), cancellationToken) is { } request
            && RequestDecisionFlow.Waiting(request).Count > 0
            ? null
            : await RequestDecisionFlow.GoneAsync(context, Requests, cancellationToken);
    }

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        Request? request = await Requests.DecisionSubjectAsync(RequestDecisionFlow.ApprovalId(context), cancellationToken);
        IReadOnlyList<RequestItem> waiting = request is null ? [] : RequestDecisionFlow.Waiting(request);
        return new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text("materials.decision.what", request?.PublicId ?? string.Empty),
            context.Text("materials.decision.next"))
        {
            Details = [.. waiting.Select(item => Requests.Cards.Waiting(item, context.Language))],
            Keyboard = ScreenKeyboard.Pairs(
            [
                .. RequestDecisionFlow.DateOptions(context),
                context.Option(DecisionActions.PerLine, "materials.decision.per_line"),
            ]),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (await Requests.DecisionSubjectAsync(RequestDecisionFlow.ApprovalId(context), cancellationToken) is not { } request
            || RequestDecisionFlow.Waiting(request) is not { Count: > 0 } waiting)
        {
            return await RequestDecisionFlow.GoneAsync(context, Requests, cancellationToken);
        }

        if (input.IsButton(DecisionActions.PerLine))
        {
            DecisionLinesStep.Begin(context, waiting);
            return Advance();
        }

        if (!RequestDecisionFlow.TryDay(context, input, out DateOnly? day, out string? hint))
        {
            return StepResult.Stay(hint);
        }

        return await RequestDecisionFlow.DecideAsync(
            context,
            Requests,
            request,
            [.. waiting.Select(item => new RequestDecisionFlow.LineChoice(item.Id, day, null))],
            cancellationToken);
    }
}

/// <summary>
/// Line by line: a day, «без дати» or «❌ Не замовляти» with a reason, one line per screen; after the last one the
/// whole of it once more and «✅ Підтвердити». One step rather than one per line, so ◀️ always means "back to one date
/// for everything" rather than walking a stack of half-made choices.
/// </summary>
internal sealed record DecisionLinesStep(RequestService Requests)
    : UiStep(RequestDecisionFlow.LinesStepCode, "materials.decision.title", null)
{
    private const string ItemsKey = "decision_items";

    private const string ChoicesKey = "decision_choices";

    private const string ReasonKey = "decision_reason";

    public override StepInput Accepts => StepInput.Text;

    /// <summary>Starts the walk over <paramref name="waiting"/> from the first line.</summary>
    public static void Begin(FlowContext context, IReadOnlyList<RequestItem> waiting)
    {
        context.Draft.SetList(ItemsKey, waiting.Select(static item => item.Id));
        context.Draft.SetList(ChoicesKey, Array.Empty<string>());
        context.Draft.Set(ReasonKey, string.Empty);
    }

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        Request? request = await Requests.DecisionSubjectAsync(RequestDecisionFlow.ApprovalId(context), cancellationToken);
        List<RequestItem> lines = Lines(context, request);
        List<RequestDecisionFlow.LineChoice> chosen = Choices(context);
        string where = Where(context, ModuleCodes.Materials, TitleKey);

        if (chosen.Count >= lines.Count)
        {
            return new Screen(
                where,
                context.Text("materials.decision.summary", request?.PublicId ?? string.Empty),
                context.Text("materials.decision.summary.next"))
            {
                Details = [.. Summary(context, lines, chosen)],
                Keyboard = ScreenKeyboard.Pairs(
                [
                    context.Option(DecisionActions.Confirm, "materials.decision.confirm"),
                    context.Option(DecisionActions.Restart, "materials.decision.restart"),
                ]),
            };
        }

        RequestItem line = lines[chosen.Count];
        string position = (chosen.Count + 1).ToString(CultureInfo.InvariantCulture);
        string count = lines.Count.ToString(CultureInfo.InvariantCulture);
        if (context.Draft.Get<string>(ReasonKey) == "1")
        {
            return new Screen(
                where,
                context.Text("materials.decision.reason", line.Name),
                context.Text("materials.decision.reason.next"))
            {
                Keyboard = new ScreenKeyboard([]),
            };
        }

        return new Screen(
            where,
            context.Text("materials.decision.line", Requests.Cards.Waiting(line, context.Language)),
            context.Text("materials.decision.line.next", position, count))
        {
            Details = [.. Summary(context, lines, chosen)],
            Keyboard = ScreenKeyboard.Pairs(
            [
                .. RequestDecisionFlow.DateOptions(context),
                context.Option(DecisionActions.NotOrdered, "materials.decision.not_ordered"),
            ]),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (await Requests.DecisionSubjectAsync(RequestDecisionFlow.ApprovalId(context), cancellationToken) is not { } request)
        {
            return await RequestDecisionFlow.GoneAsync(context, Requests, cancellationToken);
        }

        List<RequestItem> lines = Lines(context, request);
        List<RequestDecisionFlow.LineChoice> chosen = [.. Choices(context)];

        if (chosen.Count >= lines.Count)
        {
            if (input.IsButton(DecisionActions.Restart))
            {
                Begin(context, RequestDecisionFlow.Waiting(request));
                return StepResult.Redraw();
            }

            if (!input.IsButton(DecisionActions.Confirm))
            {
                return StepResult.Stay(context.Text("materials.decision.summary.hint"));
            }

            // A line somebody took back while the estimator was choosing is no longer the estimator's to decide.
            HashSet<long> still = [.. RequestDecisionFlow.Waiting(request).Select(static item => item.Id)];
            List<RequestDecisionFlow.LineChoice> live = [.. chosen.Where(choice => still.Contains(choice.ItemId))];
            if (live.Count == 0)
            {
                return await RequestDecisionFlow.GoneAsync(context, Requests, cancellationToken);
            }

            return await RequestDecisionFlow.DecideAsync(context, Requests, request, live, cancellationToken);
        }

        RequestItem line = lines[chosen.Count];
        if (context.Draft.Get<string>(ReasonKey) == "1")
        {
            string reason = input.Text?.Trim() ?? string.Empty;
            if (reason.Length < MinimumReason)
            {
                return StepResult.Stay(context.Text("materials.decision.reason.hint"));
            }

            if (reason.Length > MaximumReason)
            {
                return StepResult.Stay(context.Text("approval.reason.long", MaximumReason.ToString(CultureInfo.InvariantCulture)));
            }

            chosen.Add(new RequestDecisionFlow.LineChoice(line.Id, null, reason));
            context.Draft.Set(ReasonKey, string.Empty);
            Save(context, chosen);
            return StepResult.Redraw();
        }

        if (input.IsButton(DecisionActions.NotOrdered))
        {
            context.Draft.Set(ReasonKey, "1");
            return StepResult.Redraw();
        }

        if (!RequestDecisionFlow.TryDay(context, input, out DateOnly? day, out string? hint))
        {
            return StepResult.Stay(hint);
        }

        chosen.Add(new RequestDecisionFlow.LineChoice(line.Id, day, null));
        Save(context, chosen);
        return StepResult.Redraw();
    }

    /// <summary>A reason is a few words at least, and no longer than the column that keeps it.</summary>
    private const int MinimumReason = 3;

    private const int MaximumReason = 500;

    /// <summary>The lines this walk is over, in the order it began with; a line gone from the request is skipped.</summary>
    private static List<RequestItem> Lines(FlowContext context, Request? request)
    {
        if (request is null)
        {
            return [];
        }

        Dictionary<long, RequestItem> byId = request.Items.ToDictionary(static item => item.Id);
        return [.. context.Draft.GetList<long>(ItemsKey).Where(byId.ContainsKey).Select(id => byId[id])];
    }

    /// <summary>The choices so far, one per line from the first: <c>id \t day|- \t reason</c>.</summary>
    private static List<RequestDecisionFlow.LineChoice> Choices(FlowContext context)
    {
        List<RequestDecisionFlow.LineChoice> choices = [];
        foreach (string packed in context.Draft.GetList<string>(ChoicesKey))
        {
            string[] fields = packed.Split('\t');
            if (fields.Length != 3 || !long.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out long id))
            {
                continue;
            }

            DateOnly? day = DateOnly.TryParseExact(fields[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsed) ? parsed : null;
            choices.Add(new RequestDecisionFlow.LineChoice(id, day, fields[2].Length > 0 ? fields[2] : null));
        }

        return choices;
    }

    private static void Save(FlowContext context, IEnumerable<RequestDecisionFlow.LineChoice> choices) =>
        context.Draft.SetList(
            ChoicesKey,
            choices.Select(static choice => string.Join(
                '\t',
                choice.ItemId.ToString(CultureInfo.InvariantCulture),
                choice.Expected?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-",
                (choice.Reason ?? string.Empty).Replace('\t', ' '))));

    /// <summary>What has been chosen so far, one line each, in the request's words.</summary>
    private static IEnumerable<string> Summary(FlowContext context, IReadOnlyList<RequestItem> lines, IReadOnlyList<RequestDecisionFlow.LineChoice> chosen)
    {
        Dictionary<long, RequestItem> byId = lines.ToDictionary(static item => item.Id);
        foreach (RequestDecisionFlow.LineChoice choice in chosen)
        {
            if (!byId.TryGetValue(choice.ItemId, out RequestItem? item))
            {
                continue;
            }

            yield return choice.Reason is { } reason
                ? context.Text("materials.decision.choice.no", item.Name, reason)
                : choice.Expected is { } day
                    ? context.Text("materials.decision.choice.day", item.Name, Formats.Day(day))
                    : context.Text("materials.decision.choice.skip", item.Name);
        }
    }
}
