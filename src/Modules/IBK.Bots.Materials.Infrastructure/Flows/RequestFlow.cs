using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Ui;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Deliveries;

namespace IBK.Bots.Materials.Infrastructure.Flows;

/// <summary>
/// The foreman's conversation with this module (plan/15 §4, plan/16 §4): the object, then what he wants to do with
/// it — ask for materials, hand in a delivery note, or look at what he already asked for. A foreman with one object
/// and one message needs three taps to make a request, which is the whole target of §7; a delivery note is two taps
/// and a photograph. Both conversations are one flow because a step can only move inside its own flow and a module
/// has one menu button; <see cref="InvoiceSteps"/> holds the second one's steps.
/// </summary>
public sealed class RequestFlow(IUserModuleState state, RequestService requests, DeliveryService deliveries, PolicyGate policy, IMiniAppLinks links) : IFlow
{
    public const string FlowCode = "materials.request";

    /// <summary>What <c>confirm.request</c> is about (plan/05 §4): the setting is named after the thing, not the flow.</summary>
    public const string PolicyFlow = "request";

    public const string ObjectStepCode = "object";

    public const string ActionStepCode = "action";

    public const string ItemsStepCode = "items";

    public const string ConfirmStepCode = "confirm";

    public const string StatusesStepCode = "statuses";

    /// <summary>The draft key of what the foreman typed, kept as typed.</summary>
    public const string TextKey = "items";

    /// <summary>What the action step wrote; the flow branches on it.</summary>
    public const string ActionKey = "action";

    public const string NewAction = "new";

    public const string StatusesAction = "statuses";

    /// <summary>📄 Накладна — the other half of the module (plan/16 §4).</summary>
    public const string InvoiceAction = "invoice";

    /// <summary>🔁 Повторити останню (plan/15 §11 item 8): the card filled with the last request's lines.</summary>
    public const string RepeatAction = "repeat";

    /// <summary>
    /// What a button under a result opens the flow at (plan/15 §11 item 7): <see cref="NewAction"/> or
    /// <see cref="StatusesAction"/>; spent on the way in, so ◀️ Назад still shows the sub-menu.
    /// </summary>
    public const string GotoKey = "materials_goto";

    /// <summary>The setting that shows the sheet's plan prices to the foreman (plan/15 §11 item 1).</summary>
    public const string PricesSetting = "materials.foreman_sees_prices";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Materials;

    public string MenuKey => MaterialsTexts.Menu;

    public IReadOnlyList<IStep> Steps { get; } =
    [
        new ObjectStep(ObjectStepCode, ModuleCodes.Materials, ActionStepCode, state),
        new ActionStep(requests, links),
        new ItemsStep(ItemsStepCode, ConfirmStepCode, requests, links),
        new ConfirmStep(
            ConfirmStepCode,
            ModuleCodes.Materials,
            context => Summary(context, requests),
            (context, cancellationToken) => Complete(context, requests, cancellationToken),
            ItemsStepCode,
            policy,
            PolicyFlow),
        new StatusesStep(StatusesStepCode, requests),
        .. InvoiceSteps.Steps(deliveries, requests, policy, links),
    ];

    /// <summary>
    /// The card's lines, drawn from what the items step already resolved and put in the draft. The card asks the
    /// database nothing: by the time a person is looking at it, everything it says has been true since the moment
    /// they sent the message.
    /// </summary>
    private static IReadOnlyList<string> Summary(FlowContext context, RequestService requests) =>
        requests.Cards.Summary(
            context.Site?.Name ?? string.Empty,
            DraftLines.Read(context),
            context.Language,
            context.Setting<bool>(PricesSetting));

    /// <summary>✅, or the card skipped by the policy: the request is created here and nowhere else.</summary>
    private static Task<FlowResult> Complete(FlowContext context, RequestService requests, CancellationToken cancellationToken) =>
        requests.CreateAsync(context, DraftLines.Read(context), context.Draft.Get<string>(TextKey), cancellationToken);
}

/// <summary>
/// «Що робимо на «Соняшник»?» — the module's sub-menu: ➕ Нова заявка, 📄 Накладна, 📋 Стан заявок, and 🔁 Повторити
/// останню when the foreman has asked for something on this object before (plan/15 §11 item 8). Opened from a
/// button under a result (<see cref="RequestFlow.GotoKey"/>) it goes straight where the button said.
/// <para>
/// Where the Mini App is published, «📋 Стан заявок» is a keyboard button that opens the requests page of this object
/// (plan/15 §17, owner 2026-10-22: «через чат їх читати неможливо») — one tap, no step in between — and the ❌ of
/// that page comes back here as the answer of <see cref="MiniApp.RequestCancelFormPage"/>, so the toast lands on the
/// screen the person left. Without the app the chat list of <see cref="StatusesStep"/> is still the way.
/// </para>
/// </summary>
internal sealed record ActionStep(RequestService Requests, IMiniAppLinks Links)
    : UiStep(RequestFlow.ActionStepCode, "materials.action.title", null)
{
    public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

    public override Task<StepResult?> EnterAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string? target = context.Draft.Get<string>(RequestFlow.GotoKey);
        if (target is null)
        {
            return Task.FromResult<StepResult?>(null);
        }

        context.Draft.Remove(RequestFlow.GotoKey);
        return Task.FromResult(target switch
        {
            RequestFlow.NewAction => Go(context, RequestFlow.NewAction, RequestFlow.ItemsStepCode),
            RequestFlow.StatusesAction => Go(context, RequestFlow.StatusesAction, RequestFlow.StatusesStepCode),
            _ => null,
        });
    }

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        List<ScreenOption> options =
        [
            context.Option(RequestFlow.NewAction, "materials.action.new"),
            context.Option(RequestFlow.InvoiceAction, "materials.action.invoice"),
            Links.KeyboardButton(
                RequestFlow.StatusesAction,
                context.Text("materials.action.statuses"),
                MiniApp.RequestsPage.MineRoute(context.Draft.ObjectId ?? 0, cancel: true),
                "materials.action.statuses")
                ?? context.Option(RequestFlow.StatusesAction, "materials.action.statuses"),
        ];
        if (await LastAsync(context, cancellationToken) is not null)
        {
            options.Add(context.Option(RequestFlow.RepeatAction, "materials.action.repeat"));
        }

        return new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text("materials.action", context.Site?.Name ?? string.Empty),
            context.Text("materials.action.next"))
        {
            Keyboard = ScreenKeyboard.Pairs(options),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.WebAppData is { } sent)
        {
            return await CancelAsync(context, sent.Data, cancellationToken);
        }

        switch (input.Button)
        {
            case RequestFlow.NewAction:
                return Go(context, RequestFlow.NewAction, RequestFlow.ItemsStepCode);
            case RequestFlow.InvoiceAction:
                return Go(context, RequestFlow.InvoiceAction, InvoiceSteps.RequestStepCode);
            case RequestFlow.StatusesAction:
                return Go(context, RequestFlow.StatusesAction, RequestFlow.StatusesStepCode);
            case RequestFlow.RepeatAction when await LastAsync(context, cancellationToken) is { } last:
                // The card the ✅ of a new request would show, filled with what was asked last time (as sent; names,
                // prices and balances as now). ✏️ on it goes to the items step, as on any card.
                IReadOnlyList<DraftLine> lines = await Requests.RepeatAsync(last, cancellationToken);
                context.Draft.Set(RequestFlow.ActionKey, RequestFlow.NewAction);
                context.Draft.Set(RequestFlow.TextKey, last.RawText ?? string.Empty);
                DraftLines.Write(context, lines);
                return StepResult.Next(RequestFlow.ConfirmStepCode);
            default:
                return StepResult.Stay(context.Text("materials.action.hint"));
        }
    }

    /// <summary>
    /// The ❌ of the requests page: which request, and the switch that says it was meant. The page is a claim and
    /// nothing more — whose request it is and whether it may still be taken back is decided in the service, exactly
    /// as for the ❌ of the chat list.
    /// </summary>
    private async Task<StepResult> CancelAsync(FlowContext context, string? data, CancellationToken cancellationToken)
    {
        if (MiniAppFormAnswer.Parse(data) is not { } answer
            || answer.Form != MiniApp.RequestCancelFormPage.FormId
            || !long.TryParse(answer.Text(MiniApp.RequestCancelFormPage.RequestField), NumberStyles.None, CultureInfo.InvariantCulture, out long requestId))
        {
            return StepResult.Stay(context.Text("materials.action.cancel.unreadable"));
        }

        if (!answer.Flag(MiniApp.RequestCancelFormPage.ConfirmField))
        {
            return StepResult.Stay(context.Text("materials.action.cancel.unconfirmed"));
        }

        string toast = await Requests.CancelAsync(requestId, context.User, cancellationToken);
        return StepResult.Stay(toast);
    }

    /// <summary>This foreman's newest request on this object, whatever became of it.</summary>
    private async Task<Request?> LastAsync(FlowContext context, CancellationToken cancellationToken) =>
        context.Draft.ObjectId is { } objectId
            && await Requests.OfObjectAsync(objectId, context.User.Id, cancellationToken) is { Count: > 0 } requests
                ? requests[0]
                : null;

    private static StepResult Go(FlowContext context, string action, string step)
    {
        context.Draft.Set(RequestFlow.ActionKey, action);
        return StepResult.Next(step);
    }
}

/// <summary>
/// What the foreman needs. Since plan/15 §16 (owner, 2026-10-22) the list is the way: «📋 Обрати з відомості» opens
/// the Mini App's picker — every position with a counter, a search, the frequent ones as chips, a box for what the
/// sheet does not have — and its answer comes back here as the lines of the card. The message typed by hand
/// (UI_KIT §4 <c>TextPrompt</c>: «12 50. 15 200. скотч 10 шт») is the way only where the Mini App is not published,
/// so an object without the app still takes requests.
/// </summary>
internal sealed record ItemsStep(string Code, string ConfirmStep, RequestService Requests, IMiniAppLinks Links)
    : UiStep(Code, "materials.items.title", ConfirmStep)
{
    private const string SheetAction = "sheet";

    private const string PickAction = "pick";

    public override StepInput Accepts => StepInput.Text | StepInput.Buttons | StepInput.WebAppData;

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        long objectId = context.Draft.ObjectId ?? 0;
        if (Links.KeyboardButton(PickAction, context.Text("materials.items.pick_button"), MiniApp.RequestPickerPage.RouteFor(objectId)) is { } pick)
        {
            return new Screen(
                Where(context, ModuleCodes.Materials, TitleKey),
                context.Text("materials.items.use_list"),
                context.Text("materials.items.next"))
            {
                Keyboard = ScreenKeyboard.Column([pick]),
            };
        }

        int positions = await Requests.SheetSizeAsync(objectId, cancellationToken);
        List<ScreenOption> options = [];
        List<string> details = [];
        if (positions > 0)
        {
            options.Add(context.Option(SheetAction, "materials.items.sheet", positions.ToString(CultureInfo.InvariantCulture)));
        }
        else
        {
            details.Add(context.Text("materials.items.sheet.none"));
        }

        return new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text("materials.items"),
            context.Text("materials.items.next"))
        {
            Details = details,
            Keyboard = ScreenKeyboard.Column(options),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        long objectId = context.Draft.ObjectId ?? 0;
        bool listed = Links.IsPublished;

        IReadOnlyList<DraftLine> lines;
        if (input.WebAppData is { } sent)
        {
            // The picker's answer (plan/15 §16): which page, and only this object's.
            if (MiniAppFormAnswer.Parse(sent.Data) is not { } answer || answer.Form != MiniApp.RequestPickerPage.FormId)
            {
                return StepResult.Stay(context.Text("materials.items.pick.unreadable"));
            }

            lines = await Requests.ResolvePickAsync(objectId, answer.Text(MiniApp.RequestPickerPage.SheetField), answer.Text(MiniApp.RequestPickerPage.OffField), cancellationToken);
            if (lines.Count == 0)
            {
                return StepResult.Stay(context.Text("materials.items.pick.empty"));
            }

            return Accept(context, lines, Said(lines));
        }

        if (listed)
        {
            // The list is the way where the app is: a message typed by hand is answered with the button, not read.
            return StepResult.Stay(context.Text("materials.items.use_list"));
        }

        // 📖 З відомості: the first three positions of the sheet, shown to be copied. A picker with a keypad is the
        // Mini App's job (part 20) — on a reply keyboard, thirty buttons are worse than three examples.
        if (input.Button == SheetAction)
        {
            IReadOnlyList<ResourceItem> sheet = await Requests.SheetAsync(objectId, cancellationToken);
            return sheet.Count == 0
                ? StepResult.Stay(context.Text("materials.items.sheet.none"))
                : StepResult.Redraw(context.Text(
                    "materials.items.pick",
                    "1",
                    sheet.Count.ToString(CultureInfo.InvariantCulture),
                    sheet[0].PosNo));
        }

        lines = await Requests.ResolveAsync(objectId, input.Text, cancellationToken);
        if (lines.Count == 0)
        {
            return StepResult.Stay(context.Text("materials.items.hint"));
        }

        return Accept(context, lines, input.Text ?? string.Empty);
    }

    /// <summary>The lines, checked the same way whichever way they came, and the card next.</summary>
    private StepResult Accept(FlowContext context, IReadOnlyList<DraftLine> lines, string written)
    {
        if (lines.Count > RequestDraft.MaximumLines)
        {
            return StepResult.Stay(context.Text(
                "materials.items.too_many",
                RequestDraft.MaximumLines.ToString(CultureInfo.InvariantCulture)));
        }

        // A number the sheet does not have, or a quantity nobody means, is said here rather than drawn on the card
        // with a ❓ and no way to fix it: the person is still on the screen they typed on, and the message names the
        // lines. 🔴 off the sheet and ⚠️ over plan are not refusals — they are flags, and they go through (plan/15 §4).
        if (Trouble(lines, static line => line.Kind == DraftLineKind.Unknown, static line => "№" + line.PosNo) is { } unknown)
        {
            return StepResult.Stay(context.Text("materials.items.unknown", unknown));
        }

        if (Trouble(
                lines,
                static line => line.Problem.HasFlag(RequestLineProblem.Unit),
                line => context.Text("materials.items.bad_unit.line", line.PosNo ?? string.Empty, line.Unit ?? string.Empty)) is { } units)
        {
            return StepResult.Stay(context.Text("materials.items.bad_unit", units));
        }

        if (Trouble(lines, static line => line.Qty <= 0 || line.Problem.HasFlag(RequestLineProblem.Quantity), Name) is { } quantities)
        {
            return StepResult.Stay(context.Text("materials.items.bad_qty", quantities));
        }

        context.Draft.Set(RequestFlow.TextKey, written);
        DraftLines.Write(context, lines);
        return Advance();
    }

    /// <summary>
    /// The picked lines as a message would have said them — «12 50. 15 200. скотч 10 шт» — so the request's raw text
    /// reads the same whichever way the foreman asked.
    /// </summary>
    private static string Said(IReadOnlyList<DraftLine> lines) =>
        string.Join(". ", lines.Select(static line => line.Kind == DraftLineKind.Position
            ? line.PosNo + " " + Amount(line.Qty)
            : line.RawText ?? line.Name ?? string.Empty));

    private static string Amount(decimal value) =>
        (value == decimal.Truncate(value) ? ((long)value).ToString(CultureInfo.InvariantCulture) : value.ToString("0.###", CultureInfo.InvariantCulture)).Replace('.', ',');

    /// <summary>The offending lines, named, or <see langword="null"/> when there are none.</summary>
    private static string? Trouble(IReadOnlyList<DraftLine> lines, Func<DraftLine, bool> wrong, Func<DraftLine, string> name)
    {
        string[] bad = [.. lines.Where(wrong).Select(name)];
        return bad.Length == 0 ? null : string.Join(", ", bad);
    }

    private static string Name(DraftLine line) =>
        line.Name ?? line.RawText ?? ("№" + (line.PosNo ?? string.Empty));
}

/// <summary>
/// «📋 Стан заявок» (plan/00 §5.1, plan/15 §4): this foreman's requests for this object, newest first, each with
/// where it stands and what it asked for. ❌ is offered for the ones nobody has acted on yet — and only those,
/// because taking back something the office has already ordered would be a lie to whoever ordered it.
/// </summary>
internal sealed record StatusesStep(string Code, RequestService Requests) : UiStep(Code, "materials.statuses.title", null)
{
    private const string CancelAction = "cancel";

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        long objectId = context.Draft.ObjectId ?? 0;
        IReadOnlyList<Request> requests = await Requests.OfObjectAsync(objectId, context.User.Id, cancellationToken);
        List<string> lines = [];
        List<ScreenOption> options = [];

        foreach (Request request in requests)
        {
            lines.Add(Requests.Cards.Header(request, context.Language));
            lines.AddRange(request.Items.Select(item => Requests.Cards.Item(item, context.Language)));
            if (request.Cancellable.Any())
            {
                options.Add(ScreenOption.Literal(
                    CancelAction + ":" + request.Id.ToString(CultureInfo.InvariantCulture),
                    context.Text("materials.statuses.cancel", request.PublicId)));
            }
        }

        if (lines.Count == 0)
        {
            lines.Add(context.Text("materials.statuses.empty"));
        }

        // «❌ — скасувати…» only where there is a ❌ to press (plan/15 §11 item 6).
        return new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text("materials.statuses.what", Requests.ObjectName(objectId)),
            options.Count > 0 ? context.Text("materials.statuses.next") : null)
        {
            Details = lines,
            Keyboard = ScreenKeyboard.Column(options),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Button is not { } action
            || !action.StartsWith(CancelAction + ":", StringComparison.Ordinal)
            || !long.TryParse(action[(CancelAction.Length + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out long requestId))
        {
            return StepResult.Stay(context.Text("materials.statuses.hint"));
        }

        // Redrawn, not repeated: the request the person just took back has to leave the list they are looking at.
        string toast = await Requests.CancelAsync(requestId, context.User, cancellationToken);
        return StepResult.Redraw(toast);
    }
}

/// <summary>
/// The resolved lines, in the draft. They are written once — when the message arrives — and read by the card and by
/// the write, so what a person confirmed is exactly what is created, even if the sheet changed in between.
/// </summary>
internal static class DraftLines
{
    private const string Key = "lines";

    public static void Write(FlowContext context, IReadOnlyList<DraftLine> lines) =>
        context.Draft.SetList(Key, lines.Select(Pack));

    public static IReadOnlyList<DraftLine> Read(FlowContext context) => Read(context.Draft);

    /// <summary>The same, off a draft read outside the flow — the picker page, filling its counters from what was picked before.</summary>
    public static IReadOnlyList<DraftLine> Read(FlowDraft draft) =>
        [.. draft.GetList<string>(Key).Select(Unpack).OfType<DraftLine>()];

    /// <summary>
    /// One line as one short string. A draft is a sentence in the middle of being said (plan/08 §8), so it holds
    /// ids and short values and not a serialised object graph: tab-separated fields keep it small and readable in
    /// the admin screen of part 18.
    /// </summary>
    private static string Pack(DraftLine line) =>
        string.Join(
            '\t',
            (int)line.Kind,
            line.ResourceItemId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            line.PosNo ?? string.Empty,
            line.Name ?? string.Empty,
            line.Unit ?? string.Empty,
            line.Qty.ToString(CultureInfo.InvariantCulture),
            line.QtyLeft?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            line.PricePlanKop?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            (int)line.Problem,
            line.Exhausted ? "1" : string.Empty);

    private static DraftLine? Unpack(string packed)
    {
        string[] fields = packed.Split('\t');
        if (fields.Length < 9 || !int.TryParse(fields[0], CultureInfo.InvariantCulture, out int kind))
        {
            return null;
        }

        return new DraftLine(
            (DraftLineKind)kind,
            Long(fields[1]),
            Empty(fields[2]),
            Empty(fields[3]),
            Empty(fields[4]),
            Decimal(fields[5]) ?? 0,
            Decimal(fields[6]),
            Long(fields[7]),
            null,
            int.TryParse(fields[8], CultureInfo.InvariantCulture, out int problem) ? (RequestLineProblem)problem : RequestLineProblem.None)
        {
            // The tenth field is plan/15 §14's ⛔; a draft packed before it has nine, and none of its lines had run out.
            Exhausted = fields.Length > 9 && fields[9] == "1",
        };
    }

    private static string? Empty(string value) => value.Length == 0 ? null : value;

    private static long? Long(string value) =>
        long.TryParse(value, CultureInfo.InvariantCulture, out long parsed) ? parsed : null;

    private static decimal? Decimal(string value) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsed) ? parsed : null;
}
