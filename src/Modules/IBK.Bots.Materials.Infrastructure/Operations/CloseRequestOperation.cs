using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Ui;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Infrastructure.Flows;

namespace IBK.Bots.Materials.Infrastructure.Operations;

/// <summary>
/// «🔒 Закрити заявку» (plan/15 §10, plan/17 §10, 2026-10-07): a request that will never be delivered in full is
/// closed by hand — by the estimator or an administrator, usually because the foreman asked — with a reason. What
/// arrived stays arrived, the rest is no longer expected, and the request is done. The office's menu and the
/// administrator's both find it through the operations registry.
/// </summary>
internal sealed class CloseRequestOperation(RequestService requests, IUserModuleState state) : IModuleOperation
{
    public const string OperationCode = "materials.close_request";

    public string Code => OperationCode;

    public string ModuleCode => ModuleCodes.Materials;

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Admin];

    public string CaptionKey => "materials.op.close_request";

    public IFlow Flow { get; } = new CloseRequestFlow(requests, state);
}

/// <summary>Object → the request → why → 🔒 Закрити.</summary>
internal sealed class CloseRequestFlow(RequestService requests, IUserModuleState state) : IFlow
{
    public const string FlowCode = "materials.close_request";

    public const string ObjectStepCode = "object";

    public const string RequestStepCode = "request";

    public const string ReasonStepCode = "reason";

    public const string ConfirmStepCode = "confirm";

    /// <summary>The request being closed.</summary>
    public const string RequestKey = "close_request";

    /// <summary>Why.</summary>
    public const string ReasonKey = "close_reason";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Materials;

    public string MenuKey => "materials.op.close_request";

    public IReadOnlyList<IStep> Steps { get; } =
    [
        new ObjectStep(ObjectStepCode, ModuleCodes.Materials, RequestStepCode, state),
        new CloseRequestStep(requests),
        new CloseReasonStep(requests),
        new CloseConfirmStep(requests),
    ];

    /// <summary>The request the draft names, read again — between two taps somebody may have closed or delivered it.</summary>
    internal static async Task<Request?> ChosenAsync(FlowContext context, RequestService requests, CancellationToken cancellationToken) =>
        long.TryParse(context.Draft.Get<string>(RequestKey), NumberStyles.None, CultureInfo.InvariantCulture, out long id)
            ? await requests.FindAsync(id, cancellationToken)
            : null;

    /// <summary>The lines «🔒 Закрити» would close, with what arrived of each: «Цемент М500 — поставлено 15 із 20 мішок».</summary>
    internal static IReadOnlyList<string> Lines(FlowContext context, Request request) =>
    [
        .. RequestService.Closable(request).Select(item => context.Text(
            "materials.close.line",
            item.Name,
            RequestCards.Amount(item.QtyDelivered, context.Language),
            RequestCards.Amount(item.QtyOrdered, context.Language),
            item.Unit)),
    ];
}

/// <summary>Which request: everything on this object with a line approved, ordered or partly delivered, oldest first.</summary>
internal sealed record CloseRequestStep(RequestService Requests)
    : UiStep(CloseRequestFlow.RequestStepCode, "materials.close.title", CloseRequestFlow.ReasonStepCode)
{
    /// <summary>Long enough to recognise the request, short enough for one button.</summary>
    private const int MaximumItems = 40;

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        IReadOnlyList<Request> closable = await Requests.ClosableAsync(context.Draft.ObjectId ?? 0, cancellationToken);
        return new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text(closable.Count == 0 ? "materials.close.empty" : "materials.close.what"),
            context.Text("materials.close.next"))
        {
            Keyboard = ScreenKeyboard.Column(
            [
                .. closable.Select(request => ScreenOption.Literal(
                    request.Id.ToString(CultureInfo.InvariantCulture),
                    context.Text("materials.close.one", request.PublicId, Items(request)))),
            ]),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Button is not { Length: > 0 } action
            || !long.TryParse(action, NumberStyles.None, CultureInfo.InvariantCulture, out long requestId)
            || (await Requests.ClosableAsync(context.Draft.ObjectId ?? 0, cancellationToken)).FirstOrDefault(request => request.Id == requestId) is null)
        {
            return StepResult.Stay(context.Text("materials.close.hint"));
        }

        context.Draft.Set(CloseRequestFlow.RequestKey, action);
        return Advance();
    }

    private static string Items(Request request)
    {
        string names = string.Join(", ", RequestService.Closable(request).Select(static item => item.Name));
        return names.Length <= MaximumItems ? names : names[..MaximumItems].TrimEnd() + "…";
    }
}

/// <summary>What arrived of each line, and why the rest will not.</summary>
internal sealed record CloseReasonStep(RequestService Requests)
    : UiStep(CloseRequestFlow.ReasonStepCode, "materials.close.title", CloseRequestFlow.ConfirmStepCode)
{
    private const int MinimumReason = 3;

    private const int MaximumReason = 500;

    public override StepInput Accepts => StepInput.Text;

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        Request? request = await CloseRequestFlow.ChosenAsync(context, Requests, cancellationToken);
        return new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text("materials.close.reason", request?.PublicId ?? string.Empty),
            context.Text("materials.close.reason.next"))
        {
            Details = request is null ? [] : CloseRequestFlow.Lines(context, request),
            Keyboard = new ScreenKeyboard([]),
        };
    }

    public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        string reason = input.Text?.Trim() ?? string.Empty;
        if (reason.Length < MinimumReason)
        {
            return Task.FromResult(StepResult.Stay(context.Text("materials.close.reason.hint")));
        }

        if (reason.Length > MaximumReason)
        {
            return Task.FromResult(StepResult.Stay(context.Text("approval.reason.long", MaximumReason.ToString(CultureInfo.InvariantCulture))));
        }

        context.Draft.Set(CloseRequestFlow.ReasonKey, reason);
        return Task.FromResult(Advance());
    }
}

/// <summary>The last look: what will be closed and why, and «🔒 Закрити».</summary>
internal sealed record CloseConfirmStep(RequestService Requests)
    : UiStep(CloseRequestFlow.ConfirmStepCode, "materials.close.title", null)
{
    private const string CloseAction = "close";

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        Request? request = await CloseRequestFlow.ChosenAsync(context, Requests, cancellationToken);
        return new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text("materials.close.confirm", request?.PublicId ?? string.Empty),
            context.Text("materials.close.confirm.next"))
        {
            Details =
            [
                .. request is null ? [] : CloseRequestFlow.Lines(context, request),
                context.Text("materials.close.reason_line", context.Draft.Get<string>(CloseRequestFlow.ReasonKey) ?? string.Empty),
            ],
            Keyboard = ScreenKeyboard.Pairs([context.Option(CloseAction, "materials.close.btn")]),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (!input.IsButton(CloseAction))
        {
            return StepResult.Stay(context.Text("materials.close.confirm.hint"));
        }

        if (await CloseRequestFlow.ChosenAsync(context, Requests, cancellationToken) is not { } request)
        {
            return StepResult.Finish(new FlowResult(ProcessingStates.Failed, context.Text("materials.close.nothing")));
        }

        int closed = await Requests.CloseAsync(request.Id, context.Draft.Get<string>(CloseRequestFlow.ReasonKey) ?? string.Empty, context.User, cancellationToken);
        if (closed == 0)
        {
            return StepResult.Finish(new FlowResult(ProcessingStates.Failed, context.Text("materials.close.nothing")));
        }

        Request after = await Requests.FindAsync(request.Id, cancellationToken) ?? request;
        return StepResult.Finish(new FlowResult(
            ProcessingStates.Done,
            context.Text("materials.close.done", after.PublicId),
            context.Text("materials.close.done.next"))
        {
            Details = [.. after.Items.Select(item => Requests.Cards.Item(item, context.Language))],
            SubjectType = MaterialsSubjects.Request,
            SubjectId = after.Id,
        });
    }
}
