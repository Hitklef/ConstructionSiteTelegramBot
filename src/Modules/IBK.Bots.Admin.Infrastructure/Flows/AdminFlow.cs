using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Modules;
using IBK.Bots.Core.Reminders;
using IBK.Bots.Core.Ui;

namespace IBK.Bots.Admin.Infrastructure.Flows;

/// <summary>
/// The administrator's panel: one flow with a sub-menu and a branch behind each button (plan/18 §4). It is one flow
/// and not eight for the reason part 16 found and part 17 kept — a step can only move inside its own flow, and a
/// module has one menu entry — so the sub-menu is the first step and every section is a path through the same list.
/// <para>
/// Nothing here deletes. There is no button for it on any screen, because the owner's decision (plan/18 §2) is that
/// removing a person or an object is a database statement somebody has to mean, and a panel that could do it is a
/// panel that can do it by accident.
/// </para>
/// </summary>
public sealed class AdminFlow : IFlow
{
    public const string FlowCode = "admin.panel";

    public const string MenuStepCode = "menu";

    public AdminFlow(
        AdminService service,
        AdminCards cards,
        PlatformStatus status,
        IUserDirectory users,
        IObjectDirectory objects,
        ISettings settings,
        Core.Abstractions.Telegram.ITelegramTransports transports,
        ReminderKindRegistry kinds,
        Core.Data.Logging.AppLogStore logs,
        Core.Abstractions.Incidents.IIncidentService incidents,
        Lazy<ModuleOperationsRegistry> operations,
        Core.Abstractions.MiniApp.IMiniAppLinks links)
    {
        Steps =
        [
            new MenuStep(operations),
            .. ObjectSteps.All(service, objects, users, links),
            .. PeopleSteps.All(service, users, objects, transports, links),
            .. AccessSteps.All(service, users, objects, settings, links),
            .. ReminderSteps.All(service, cards, users, objects, kinds, links),
            .. LogSteps.All(cards, logs, incidents, links),
            .. SettingSteps.All(service, settings, links),
            .. StatusSteps.All(cards, status),
        ];
    }

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Admin;

    public string MenuKey => AdminTexts.Menu;

    public IReadOnlyList<IStep> Steps { get; }
}

/// <summary>
/// ⚙️ Адмін itself: the eight sections, plus whatever the other modules offer an administrator through the
/// operations registry — which is how 📊 Звіти is on this screen without this module knowing the reports engine
/// exists (the same arrangement the office uses, part 17). «👤 Мій профіль» is the administrator's own card, reached
/// without looking for oneself in the list (owner's request 2026-09-28: the admin sets up his own roles and objects).
/// </summary>
internal sealed record MenuStep(Lazy<ModuleOperationsRegistry> Operations)
    : UiStep(AdminFlow.MenuStepCode, "admin.menu.title", null)
{
    /// <summary>The action of an operation button; the rest of the payload is its code.</summary>
    private const string OperationPrefix = "op:";

    /// <summary>«👤 Мій профіль»: the person card, of the one pressing it.</summary>
    private const string MeAction = "me";

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        List<ScreenOption> options =
        [
            context.Option(AdminSteps.Objects, "admin.menu.objects"),
            context.Option(AdminSteps.People, "admin.menu.people"),
            context.Option(MeAction, "admin.menu.me"),
            context.Option(AdminSteps.Access, "admin.menu.access"),
            context.Option(AdminSteps.Rules, "admin.menu.rules"),
            context.Option(AdminSteps.Logs, "admin.menu.logs"),
            .. Operations.Value.For(context.User).Select(operation =>
                ScreenOption.Literal(OperationPrefix + operation.Code, context.Text(operation.CaptionKey))),
            context.Option(AdminSteps.Status, "admin.menu.status"),
            context.Option(AdminSteps.Settings, "admin.menu.settings"),
        ];

        return Task.FromResult(new Screen(
            Where(context, ModuleCodes.Admin, "admin.menu.title"),
            context.Text("admin.menu.what"),
            context.Text("admin.menu.next"))
        {
            Keyboard = ScreenKeyboard.Pairs(options),
        });
    }

    public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Button is not { } action)
        {
            return Task.FromResult(StepResult.Stay(context.Text("admin.menu.hint")));
        }

        if (action.StartsWith(OperationPrefix, StringComparison.Ordinal))
        {
            // Authorised again by the engine when the flow starts: a button is never a permission (SECURITY §3).
            string code = action[OperationPrefix.Length..];
            return Task.FromResult(Operations.Value.Find(code) is { } operation
                ? StepResult.Start(operation.Flow.Code)
                : StepResult.Stay(context.Text("admin.menu.hint")));
        }

        if (action == MeAction)
        {
            // One's own card as if opened from this menu: ◀️ from it comes back here, not to the list of people.
            context.Draft.Set(PeopleSteps.SelectedKey, context.User.Id);
            context.Draft.Remove(PeopleSteps.FromListKey);
            return Task.FromResult(StepResult.Open(AdminSteps.PersonCard, from: AdminFlow.MenuStepCode));
        }

        return Task.FromResult(AdminSteps.IsSection(action)
            ? StepResult.Next(action)
            : StepResult.Stay(context.Text("admin.menu.hint")));
    }
}

/// <summary>
/// The step codes of the panel. They are written here rather than beside each step because the menu names five of
/// them and the branches jump between them — one list is one place to look when a jump goes somewhere unexpected.
/// </summary>
internal static class AdminSteps
{
    public const string Objects = "objects";
    public const string ObjectCard = "object_card";
    public const string ObjectEdit = "object_edit";
    public const string ObjectForm = "object_form";

    public const string People = "people";
    public const string PersonCard = "person_card";
    public const string PersonEdit = "person_edit";
    public const string PersonForm = "person_form";

    public const string Access = "access";
    public const string AccessScope = "access_scope";
    public const string AccessEdit = "access_edit";

    public const string Rules = "rules";
    public const string RuleForm = "rule_form";
    public const string RuleStatus = "rule_status";

    public const string Logs = "logs";
    public const string LogCode = "log_code";

    public const string Settings = "settings";
    public const string SettingCard = "setting_card";
    public const string SettingEdit = "setting_edit";

    public const string Status = "status";

    /// <summary>The five the menu offers directly, plus the two the operations row sits between.</summary>
    public static bool IsSection(string action) =>
        action is Objects or People or Access or Rules or Logs or Status or Settings;

    /// <summary>Where a branch's ◀️ goes: back to the panel, never out of the flow.</summary>
    public const string Back = AdminFlow.MenuStepCode;
}
