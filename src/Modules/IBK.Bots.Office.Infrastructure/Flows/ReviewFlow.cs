using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Modules;
using IBK.Bots.Core.Ui;
using IBK.Bots.Office.Application.Abstractions;
using IBK.Bots.Office.Infrastructure.Callbacks;

namespace IBK.Bots.Office.Infrastructure.Flows;

/// <summary>
/// «📥 Перевірка» (plan/17 §4): the one conversation of this module. Its first screen is the sub-menu — the queue,
/// and whatever the other modules offer this role to do — and its second is the queue itself. There is no third:
/// every action beyond looking is another module's operation, started as its own flow, and every decision is part
/// 25's three buttons under a card that module drew.
/// </summary>
public sealed class ReviewFlow(
    IPendingDecisions queue,
    OfficeCards cards,
    Lazy<ModuleOperationsRegistry> operations,
    IMiniAppLinks links,
    IClock clock,
    ISettings settings) : IFlow
{
    public const string FlowCode = "office.review";

    public const string MenuStepCode = "menu";

    public const string QueueStepCode = "queue";

    /// <summary>plan/16 §4 / plan/05 §4: the office reads its state here and changes it in the admin settings.</summary>
    public const string AutoPostSetting = "office.auto_post";

    /// <summary>How far into the list the person has paged.</summary>
    public const string PageKey = "page";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Office;

    public string MenuKey => OfficeTexts.Menu;

    public IReadOnlyList<IStep> Steps { get; } =
    [
        new ReviewMenuStep(operations, links),
        new QueueStep(queue, cards, clock, settings),
    ];
}

/// <summary>
/// The sub-menu. One of its buttons is this module's own — the queue — and the rest are discovered: whatever
/// operations the registered modules offer role <c>office</c>, in their own words. That is why this file never
/// mentions materials, and why «📖 Відомість» appears here without anybody wiring it.
/// <para>
/// Only the operations <em>of this role</em> are offered, whatever other roles the person holds: the owner works
/// from one account as administrator, foreman and estimator at once, and the estimator's screen is for what an
/// estimator does — an operation allowed to administrators alone is on ⚙️ Адмін, where it belongs (owner's request,
/// 2026-10-13: «зменшити кількість кнопок в меню кошторисника»).
/// </para>
/// </summary>
internal sealed record ReviewMenuStep(Lazy<ModuleOperationsRegistry> Operations, IMiniAppLinks Links)
    : UiStep(ReviewFlow.MenuStepCode, "office.menu.title", ReviewFlow.QueueStepCode)
{
    public const string QueueAction = "queue";

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        List<ScreenOption> options = [context.Option(QueueAction, "office.menu.queue")];
        foreach (IModuleOperation operation in Offered(context.User))
        {
            // An operation that is a page of the Mini App (2026-10-15, «📊 Звіти») opens there when the app is
            // published; the chat flow is what the button starts when it is not. The engine stamps the person's ticket
            // on the address when the keyboard is sent.
            string caption = context.Text(operation.CaptionKey);
            options.Add(
                operation.PageRoute is { } route && Links.KeyboardButton(operation.Code, caption, route) is { } page
                    ? page
                    : ScreenOption.Literal(operation.Code, caption));
        }

        return Task.FromResult(new Screen(
            Where(context, ModuleCodes.Office, TitleKey),
            context.Text("office.menu.what"),
            context.Text("office.menu.next"))
        {
            Keyboard = ScreenKeyboard.Column(options),
        });
    }

    public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Button is not { Length: > 0 } action)
        {
            return Task.FromResult(StepResult.Stay(context.Text("office.menu.hint")));
        }

        if (action == QueueAction)
        {
            context.Draft.Set(ReviewFlow.PageKey, "0");
            return Task.FromResult(Advance());
        }

        // An operation of another module. The office knows its code and its caption and nothing else — not its
        // steps, not its module — so it hands the person over by flow code and the engine authorises them again.
        if (Offered(context.User).FirstOrDefault(candidate => candidate.Code == action) is { } operation)
        {
            return Task.FromResult(StepResult.Start(operation.Flow.Code));
        }

        return Task.FromResult(StepResult.Stay(context.Text("office.menu.hint")));
    }

    /// <summary>The estimator's operations: allowed to the office role, and to this person.</summary>
    private IEnumerable<IModuleOperation> Offered(UserInfo person) =>
        Operations.Value.For(person).Where(static operation => operation.AllowedRoles.Contains(RoleCodes.Office, StringComparer.Ordinal));
}

/// <summary>
/// The queue: how many are waiting, whether clean delivery notes post themselves, and then one line per decision
/// with a button that opens it. The cards are not sent here — eight cards at once is not a screen, and every one
/// of them was already sent when the decision was asked for. This is the index: you pick the one you want and it
/// is drawn, once, with the buttons that decide it.
/// </summary>
internal sealed record QueueStep(IPendingDecisions Queue, OfficeCards Cards, IClock Clock, ISettings Settings)
    : UiStep(ReviewFlow.QueueStepCode, "office.queue.title", null)
{
    private const string MoreAction = "more";

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        IReadOnlyList<QueueEntry> waiting = await Queue.PendingAsync(RoleCodes.Office, cancellationToken: cancellationToken);
        int page = Page(context);
        IReadOnlyList<QueueEntry> shown = [.. waiting.Skip(page * OfficeCards.PageSize).Take(OfficeCards.PageSize)];

        List<string> lines = [.. Cards.Header(waiting.Count, Settings.Resolve<bool>(ReviewFlow.AutoPostSetting, context.User.Id, null), context.Language)];
        List<ScreenButton> open = [];
        foreach (QueueEntry entry in shown)
        {
            lines.Add(Cards.Line(entry, Clock.UtcNow, context.Language));

            // Opening one is a decision on one record, so it is an inline button under the line that names it
            // (UI_KIT §3). Eight cards sent at once would not be a screen, and each of them was already sent when
            // the decision was asked for — the queue is the index you use to find the one you missed.
            if (entry.IsRenderable)
            {
                open.Add(new ScreenButton(Cards.Button(entry, context.Language), OfficeCallbacks.Open(entry.Approval.Id)));
            }
        }

        if (waiting.Count == 0)
        {
            lines.Add(context.Text("office.queue.empty"));
        }

        List<ScreenOption> options = [];
        if (waiting.Count > (page + 1) * OfficeCards.PageSize)
        {
            options.Add(context.Option(MoreAction, "office.queue.more"));
        }

        lines.Add(Cards.Tally(await Queue.TallyAsync(RoleCodes.Office, Formats.Today(Clock), cancellationToken), context.Language));

        return new Screen(
            Where(context, ModuleCodes.Office, TitleKey),
            context.Text(waiting.Count > 0 ? "office.queue.what" : "office.queue.what.empty"),
            context.Text("office.queue.next"))
        {
            Details = lines,
            Inline = [.. open.Select(static button => (IReadOnlyList<ScreenButton>)[button])],
            Keyboard = ScreenKeyboard.Column(options),
        };
    }

    public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Button != MoreAction)
        {
            return Task.FromResult(StepResult.Stay(context.Text("office.queue.hint")));
        }

        context.Draft.Set(ReviewFlow.PageKey, (Page(context) + 1).ToString(CultureInfo.InvariantCulture));
        return Task.FromResult(StepResult.Redraw());
    }

    private static int Page(FlowContext context) =>
        int.TryParse(context.Draft.Get<string>(ReviewFlow.PageKey), NumberStyles.None, CultureInfo.InvariantCulture, out int page) ? page : 0;
}
