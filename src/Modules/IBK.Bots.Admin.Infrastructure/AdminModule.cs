using System.Resources;
using IBK.Bots.Admin.Infrastructure.Flows;
using IBK.Bots.Admin.Infrastructure.MiniApp;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace IBK.Bots.Admin.Infrastructure;

/// <summary>
/// The administrator's module (plan/18). It owns nothing: no schema, no migration, no store. Every write it makes
/// goes through the administration services parts 05 and 10 already built, which is what makes each of them audited,
/// cache-invalidating and refused by the same rules from the panel as from anywhere else — an administrator's own
/// admin role is not guarded here, it is simply the answer <see cref="IUserAdministration.SetRolesAsync"/> gives.
/// <para>
/// It is the second viewer in the platform, after the office (part 17), and it borrows that module's two habits: the
/// sub-menu is the flow's first step, and the other modules' <c>IModuleOperation</c>s are rendered on it — which is
/// how 📊 Звіти reaches the reports wizard of part 19 without this module knowing that wizard exists.
/// </para>
/// </summary>
public sealed class AdminModule : IBotModule
{
    public string Code => ModuleCodes.Admin;

    public string CallbackPrefix => CallbackPrefixes.Admin;

    public ModuleMenuEntry MenuEntry => new()
    {
        CaptionKey = AdminTexts.Menu,
        EntryFlowCode = AdminFlow.FlowCode,
        Roles = [RoleCodes.Admin],
        SortOrder = 20,
    };

    public IEnumerable<EventDefinition> Events =>
    [
        Event(AdminEvents.ObjectCreated, ErrorLevel.Info),
        Event(AdminEvents.PersonCreated, ErrorLevel.Info),
        Event(AdminEvents.RolesChanged, ErrorLevel.Info),
        Event(AdminEvents.InviteIssued, ErrorLevel.Info),
        Event(AdminEvents.AccessChanged, ErrorLevel.Info),
        Event(AdminEvents.SettingChanged, ErrorLevel.Info),
        Event(AdminEvents.RuleCreated, ErrorLevel.Info),
        Event(AdminEvents.DraftReset, ErrorLevel.Info),
    ];

    public IEnumerable<ResourceManager> Texts => [AdminTexts.Resources];

    public Type? DbContextType => null;

    public void ConfigureServices(IServiceCollection services, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<AdminCards>();
        services.TryAddSingleton<AdminService>();
        services.TryAddSingleton<PlatformStatus>();
        services.AddSingleton<IFlow, AdminFlow>();
        services.AddSingleton<ICallbackHandler, Callbacks.AdminCallbackHandler>();

        // The Mini App pages of plan/18 §5: the three lists that are too long for a chat. They are page models, not
        // markup — this module never references the MiniApp project (plan/20 §1).
        services.AddSingleton<IMiniAppPageProvider, LogsPage>();
        services.AddSingleton<IMiniAppPageProvider, PeoplePage>();
        services.AddSingleton<IMiniAppPageProvider, ObjectsPage>();
        services.AddSingleton<IMiniAppPageProvider, RulesPage>();
        services.AddSingleton<IMiniAppPageProvider, SettingsPage>();
        services.AddSingleton<IMiniAppPageProvider, AccessPage>();
        services.AddSingleton<IMiniAppPageProvider, PersonFormPage>();
        services.AddSingleton<IMiniAppPageProvider, ObjectFormPage>();
        services.AddSingleton<IMiniAppPageProvider, RuleFormPage>();
        services.AddSingleton<IMiniAppPageProvider, SettingFormPage>();
        services.AddSingleton<IMiniAppPageProvider, AccessFormPage>();
    }

    private static EventDefinition Event(string code, ErrorLevel level, bool needsHuman = false)
    {
        string name = code[(ModuleCodes.Admin.Length + 1)..];
        return new EventDefinition(code, level, ModuleCodes.Admin, "admin.event." + name, "admin.monitoring." + name, needsHuman);
    }
}

/// <summary>What this module writes into the log; every code starts with the module's own (part 06).</summary>
public static class AdminEvents
{
    public const string ObjectCreated = "admin.object_created";
    public const string PersonCreated = "admin.person_created";
    public const string RolesChanged = "admin.roles_changed";
    public const string InviteIssued = "admin.invite_issued";
    public const string AccessChanged = "admin.access_changed";
    public const string SettingChanged = "admin.setting_changed";
    public const string RuleCreated = "admin.rule_created";
    public const string DraftReset = "admin.draft_reset";
}

/// <summary>The module's texts, registered under its own code so nothing it says can shadow anything else.</summary>
public static class AdminTexts
{
    public const string Menu = "admin.menu";

    public static ResourceManager Resources { get; } =
        new("IBK.Bots.Admin.Infrastructure.Localization.AdminTexts", typeof(AdminTexts).Assembly);
}
