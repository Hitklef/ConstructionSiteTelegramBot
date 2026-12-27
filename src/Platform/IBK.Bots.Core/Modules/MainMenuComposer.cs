using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;

namespace IBK.Bots.Core.Modules;

/// <summary>One module as it appears on somebody's main menu.</summary>
/// <param name="Module">The module.</param>
/// <param name="EntryFlow">The conversation its button starts — the module's first flow.</param>
public sealed record MainMenuItem(IBotModule Module, IFlow EntryFlow)
{
    public ModuleMenuEntry Entry => Module.MenuEntry;
}

/// <summary>
/// What one person sees in the main menu of one bot (plan/09 §4, UI_KIT §3). Three filters, in this order, and each
/// of them answers a different question:
/// <list type="number">
/// <item><b>what does this bot do at all</b> — the modules its <c>Bots:Instances:&lt;name&gt;:Modules</c> lists, in
/// that order, which is how one Host serves a full bot and an office-only bot from one binary;</item>
/// <item><b>whose screen is this</b> — an entry that names roles is for those roles, which is how 📥 Перевірка and
/// ⚙️ Адмін stay off a foreman's keyboard;</item>
/// <item><b>may this person use it here</b> — <c>access.module.&lt;code&gt;</c>, resolved per person and per object,
/// which is the admin's switch of part 18 and the only one that changes without a deployment.</item>
/// </list>
/// A bot that lists a module nobody registered is not an error: the configuration of a server that has not been
/// redeployed yet may name a module this binary does not carry, and the honest answer is a shorter menu, not a bot
/// that refuses to start.
/// <para>
/// The registry is reached lazily because it is built from the flows, and a flow's service may need the notifier,
/// which needs this composer (part 13: the Expenses steps acknowledge through <c>INotifyUser</c>). The menu is never
/// composed before the modules are activated, so the registry is always there by the time it is asked for.
/// </para>
/// </summary>
public sealed class MainMenuComposer(
    Lazy<ModuleRegistry> modules,
    Lazy<ModuleOperationsRegistry> operations,
    IBotInstanceCatalog bots,
    ISettings settings,
    IObjectDirectory objects)
{
    /// <summary>The settings key that decides whether a person may use a module at all.</summary>
    public static string AccessSetting(string moduleCode) => "access.module." + moduleCode;

    /// <summary>The menu of this bot for this person, in the order the buttons are drawn.</summary>
    public IReadOnlyList<MainMenuItem> Compose(string bot, UserInfo person)
    {
        ArgumentNullException.ThrowIfNull(person);

        return
        [
            .. Exposed(bot)
                .Where(module => Allows(module, person))
                .Select(module => modules.Value.EntryFlow(module.Code) is { } entry ? new MainMenuItem(module, entry) : null)
                .Where(static item => item is not null)
                .Select(static item => item!)
                .OrderBy(static item => item.Entry.SortOrder),
        ];
    }

    /// <summary>
    /// Whether this person may start this flow right now — asked again when a button is pressed (SECURITY §3).
    /// <para>
    /// Core's own flows are startable on every bot: they are the platform's, not a module's, and they are never in
    /// anybody's menu because <see cref="Compose"/> only walks the modules a bot exposes. The one that exists is the
    /// question "why?" put to somebody refusing an approval (part 25); without this, Core would have no way to open
    /// a conversation of its own at all.
    /// </para>
    /// </summary>
    public bool CanStart(string bot, UserInfo person, IFlow flow)
    {
        ArgumentNullException.ThrowIfNull(person);
        ArgumentNullException.ThrowIfNull(flow);

        if (flow.ModuleCode == ModuleCodes.Core)
        {
            return true;
        }

        // The module has to be this bot's and switched on for the person; then who may start this particular flow:
        // the flow's own roles when it names them (the office's decision, the estimator's correction); otherwise the
        // menu entry's roles — or, for a flow that is also an operation's, the operation's roles as well, because the
        // office and the panel start the materials module's operations without the foreman's role (2026-10-15).
        if (Exposed(bot).FirstOrDefault(module => module.Code == flow.ModuleCode) is not { } owner || !SwitchedOn(owner, person))
        {
            return false;
        }

        if (flow.AllowedRoles.Count > 0)
        {
            return RolesAllow(flow.AllowedRoles, person);
        }

        return RolesAllow(owner.MenuEntry.Roles, person)
            || operations.Value.All.Any(operation => operation.Flow.Code == flow.Code && ModuleOperationsRegistry.Allows(operation, person));
    }

    /// <summary>The modules this bot exposes, in its configured order; unknown names are simply not there.</summary>
    /// <summary>
    /// Whether this bot serves <paramref name="moduleCode"/> to this person: the module is the bot's and its switch is on
    /// for them. It is what a card, a status message, a reminder and the digest ask before choosing the bot to send on —
    /// not the menu: an estimator gets the materials module's cards without the module on their menu (2026-10-15).
    /// </summary>
    public bool Serves(string bot, string moduleCode, UserInfo person)
    {
        ArgumentNullException.ThrowIfNull(person);

        return Exposed(bot).FirstOrDefault(module => module.Code == moduleCode) is { } owner && SwitchedOn(owner, person);
    }

    public IReadOnlyList<IBotModule> Exposed(string bot)
    {
        BotInstanceOptions? instance = Instance(bot);
        if (instance is null)
        {
            return [];
        }

        return [.. instance.Modules.Select(modules.Value.Find).Where(static module => module is not null).Select(static module => module!)];
    }

    private BotInstanceOptions? Instance(string bot)
    {
        try
        {
            return bots.Resolve(bot);
        }
        catch (KeyNotFoundException)
        {
            // A chat of a bot this process no longer serves. Nothing to offer, and nothing to fail about.
            return null;
        }
    }

    /// <summary>
    /// Whether this person gets this module's button: their role, when the entry names roles, and the access setting,
    /// when the catalogue declares one. A key nobody declared means "not a policy", not "denied".
    /// <para>
    /// The policy is resolved the way the picker resolves it — person → object → global (plan/18 §4) — for each of
    /// the person's objects: the button is there when the module is allowed on at least one of them, and gone when
    /// it is allowed on none, which is what "switched off for the only site this foreman works on" has to mean. A
    /// person with no objects is answered by the person-level setting alone; the flow itself will tell them about
    /// the objects. Until part 21's review only the person-level setting was asked, so an object-level 🚫 left the
    /// button in place and the flow behind it answered «жодного об'єкта».
    /// </para>
    /// </summary>
    /// <summary>The module's menu is this person's: the entry's roles, then the module's switch.</summary>
    private bool Allows(IBotModule module, UserInfo person) =>
        RolesAllow(module.MenuEntry.Roles, person) && SwitchedOn(module, person);

    private static bool RolesAllow(IReadOnlyList<string> roles, UserInfo person) =>
        roles.Count == 0 || roles.Any(person.HasRole);

    /// <summary>
    /// Whether <c>access.module.&lt;code&gt;</c> lets this person use the module at all. The key is read on the
    /// person's objects; a person with none, and an administrator, read it at the person level.
    /// </summary>
    private bool SwitchedOn(IBotModule module, UserInfo person)
    {
        string key = AccessSetting(module.Code);
        if (settings.Describe(key) is null)
        {
            return true;
        }

        // An administrator is not narrowed by objects (owner, 2026-10-15): a module switched off on a site is switched
        // off for the foremen of that site, and the administrator still reaches it for that site. Only the global
        // switch and an override on the administrator's own person count.
        if (person.IsAdmin)
        {
            return settings.Resolve<bool>(key, person.Id);
        }

        // «Усі об'єкти» works on every active one; the others on what they are assigned to.
        IReadOnlyList<long> sites = person.AllObjects ? [.. objects.Active().Select(static item => item.Id)] : person.ObjectIds;
        return sites.Count == 0
            ? settings.Resolve<bool>(key, person.Id)
            : sites.Any(objectId => settings.Resolve<bool>(key, person.Id, objectId));
    }
}
