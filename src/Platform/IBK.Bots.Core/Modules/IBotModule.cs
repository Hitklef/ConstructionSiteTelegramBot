using System.Resources;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.Modules;

/// <summary>
/// Everything a module is, from the platform's side (plan/09 §4). One class per module, registered by name in the
/// composition root — there is no assembly scanning anywhere in this solution, because a bot that starts by finding
/// out what it contains is a bot nobody can read.
/// <para>
/// A module says two kinds of thing here. The first is what it <b>is</b>: its code, its two letters, its line in the
/// menu, its event codes, its texts, its schema — plain data, known before anything is running. The second is what it
/// <b>does</b>: its flows, its buttons, its operations. Those need the platform's own services to be built, so a
/// module registers them in <see cref="ConfigureServices"/> like any other service and the platform collects them
/// from the container — the same way <c>IJobHandler</c>, <c>ICallbackHandler</c> and <c>IFlow</c> have worked since
/// parts 06-08. <see cref="ModuleRegistry"/> then checks that everything it collected belongs to a module that
/// declared it (plan/09 §4 listed them as properties of the module; a property cannot see the container).
/// </para>
/// <para>
/// Every member but the first four has a default, so a later part can add one without breaking a module written
/// today: part 10 adds jobs, 19 reports, 20 Mini App pages.
/// </para>
/// <para>
/// It lives in <c>IBK.Bots.Core</c> rather than in <c>Core.Abstractions</c> for one reason: it takes
/// <see cref="IServiceCollection"/> and <see cref="IConfiguration"/>, and ARCHITECTURE §1 requires the abstractions
/// project to have zero package dependencies. Everything a module contributes that is package-free is declared there.
/// </para>
/// </summary>
public interface IBotModule
{
    /// <summary>One of <see cref="Abstractions.ModuleCodes"/>; the key of settings, drafts, limits, logs and reports.</summary>
    string Code { get; }

    /// <summary>The two letters of this module's buttons (UI_KIT §3); no two modules may claim the same.</summary>
    string CallbackPrefix { get; }

    /// <summary>How the module appears in the main menu, to whom, and which of its flows the button starts.</summary>
    ModuleMenuEntry MenuEntry { get; }

    /// <summary>
    /// The module's own services, <b>and</b> everything it contributes that needs one: its flows
    /// (<c>services.AddSingleton&lt;IFlow, …&gt;()</c>), its callback handlers, its status provider, its operations,
    /// its approval handlers and its reminder kinds. It is handed its own configuration section
    /// (<c>Modules:&lt;Code&gt;</c>) and nothing else: a module that reached for another section would be depending
    /// on a layout it does not own.
    /// </summary>
    void ConfigureServices(IServiceCollection services, IConfiguration section);

    /// <summary>The event codes it logs (part 06); each must start with <see cref="Code"/>.</summary>
    IEnumerable<EventDefinition> Events => [];

    /// <summary>Its texts, registered under the <see cref="Code"/> prefix so they can override nothing else.</summary>
    IEnumerable<ResourceManager> Texts => [];

    /// <summary>Recurring work it wants on the scheduler (part 10); plain data, so it is declared here.</summary>
    IEnumerable<JobDefinition> RecurringJobs => [];

    /// <summary>The reports it declares (part 19); seeded into <c>core.reports</c> on start.</summary>
    IEnumerable<ReportDefinition> Reports => [];

    /// <summary>
    /// Its <c>DbContext</c>, migrated after core in <c>IMigratableContext.Order</c>; <see langword="null"/> when the
    /// module stores nothing of its own. The module names it and registers it in <see cref="ConfigureServices"/> with
    /// <c>AddMigratableContext</c>; naming it here is what lets <c>--check-startup</c> and the admin screens say
    /// which schema belongs to whom.
    /// </summary>
    Type? DbContextType => null;
}

/// <summary>
/// A module's line in the main menu (UI_KIT §3): the caption people read, who sees it, which flow it starts and where
/// it sits. Init-only, like everything else a later part may add to. The emoji that opens the module's *messages* is
/// not here — it is <c>ScreenRenderer.ModuleEmoji</c>, one place for the whole platform, because a second home for it
/// would drift.
/// </summary>
public sealed class ModuleMenuEntry
{
    /// <summary>
    /// Resource key of the caption, in the module's own <c>.resx</c> in all three languages — emoji included, the way
    /// every other button caption in this platform carries its own (<c>◀️ Назад</c>, <c>✅ Все вірно</c>). One key per
    /// caption is also what makes a keyboard left on a phone in another language still recognisable, because the
    /// parser resolves exactly this key in the other two.
    /// </summary>
    public required string CaptionKey { get; init; }

    /// <summary>The flow this button starts; the module registers it in <c>ConfigureServices</c>.</summary>
    public required string EntryFlowCode { get; init; }

    /// <summary>
    /// Who sees this entry. Empty means everyone the module is available to — which is what a foreman-facing module
    /// wants, because access there is decided by <c>access.module.&lt;code&gt;</c> per person and per object, not by
    /// a role. The office and admin entries name their role instead (UI_KIT §3: role-dependent rows).
    /// </summary>
    public IReadOnlyList<string> Roles { get; init; } = [];

    /// <summary>Where it sits among the others; equal values keep registration order.</summary>
    public int SortOrder { get; init; }
}
