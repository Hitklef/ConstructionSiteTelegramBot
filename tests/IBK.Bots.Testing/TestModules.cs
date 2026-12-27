using System.Resources;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Data.DependencyInjection;
using IBK.Bots.Core.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Testing;

/// <summary>
/// The expenses module as part 09 needs it to exist: a code, two letters, a menu entry and one flow made of the
/// platform's own steps. Part 13 replaces it with the real one; until then it is what proves that a module needs
/// nothing else to be a module.
/// </summary>
public sealed class DemoModule(
    Func<FlowContext, CancellationToken, Task<FlowResult>>? complete = null,
    IReminderKind? reminder = null,
    IApprovalHandler? approval = null,
    IProcessingStatusProvider? status = null) : IBotModule
{
    public string Code => ModuleCodes.Expenses;

    public string CallbackPrefix => CallbackPrefixes.Expenses;

    public ModuleMenuEntry MenuEntry => new()
    {
        CaptionKey = DemoFlow.Menu,
        EntryFlowCode = DemoFlow.FlowCode,
        SortOrder = 1,
    };

    /// <summary>The demo keys, translated to themselves (<c>DemoTexts.resx</c>), the way a real module ships its <c>.resx</c>.</summary>
    public IEnumerable<ResourceManager> Texts => [DemoTexts.Resources];

    public void ConfigureServices(IServiceCollection services, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IFlow>(provider => new DemoFlow(
            provider.GetRequiredService<IUserModuleState>(),
            provider.GetRequiredService<PolicyGate>(),
            complete));

        // A module contributes its reminder kinds the same way it contributes everything else (plan/10 §4).
        if (reminder is not null)
        {
            services.AddSingleton(reminder);
        }

        // And its approval handlers (plan/25 §4): what a decision card says, and what a verdict changes.
        if (approval is not null)
        {
            services.AddSingleton(approval);
        }

        // And where its submissions have got to (plan/23 §4, NOTIFICATIONS §2) — what the progress notice asks.
        if (status is not null)
        {
            services.AddSingleton(status);
        }
    }
}

/// <summary>The staffing module, reduced to the one thing the platform has no other example of: a step that asks back.</summary>
public sealed class ClarifyingModule : IBotModule
{
    public string Code => ModuleCodes.Staffing;

    public string CallbackPrefix => CallbackPrefixes.Staffing;

    public ModuleMenuEntry MenuEntry => new()
    {
        CaptionKey = ClarifyingFlow.Menu,
        EntryFlowCode = ClarifyingFlow.FlowCode,
        SortOrder = 2,
    };

    public void ConfigureServices(IServiceCollection services, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IFlow, ClarifyingFlow>();
    }
}

/// <summary>
/// A module that carries everything a module can carry, so that the contract is proved rather than described: its own
/// schema with a foreign key into <c>core</c>, a callback handler on its own two letters, an event code, a text of its
/// own and an operation somebody else's screen can start. It is the plan's <c>PingModule</c> under a code the platform
/// actually has — a schema called <c>ping</c> would be a fiction the registry is right to refuse.
/// </summary>
public sealed class ProbeModule : IBotModule
{
    public const string FlowCode = "probe";

    public const string Menu = "probe.menu";

    /// <summary>The event it logs; <c>materials.*</c> because that is the code it runs under.</summary>
    public const string EventCode = "materials.probe";

    public string Code => ModuleCodes.Materials;

    public string CallbackPrefix => CallbackPrefixes.Materials;

    public ModuleMenuEntry MenuEntry => new()
    {
        CaptionKey = Menu,
        EntryFlowCode = FlowCode,
        SortOrder = 3,
    };

    public IEnumerable<EventDefinition> Events =>
    [
        new EventDefinition(EventCode, ErrorLevel.Info, ModuleCodes.Materials, "event." + EventCode, "monitoring." + EventCode),
    ];

    public Type? DbContextType => typeof(ProbeDbContext);

    public void ConfigureServices(IServiceCollection services, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IFlow, ProbeFlow>();
        services.AddSingleton<ICallbackHandler, ProbeCallbackHandler>();
        services.AddMigratableContext<ProbeDbContext>();
    }
}

/// <summary>One text step that writes a note into the module's own table — the shortest flow that touches a schema.</summary>
public sealed class ProbeFlow : IFlow
{
    public const string TextKey = "note";

    public const string StepCode = "note";

    public string Code => ProbeModule.FlowCode;

    public string ModuleCode => ModuleCodes.Materials;

    public string MenuKey => ProbeModule.Menu;

    public IReadOnlyList<IStep> Steps { get; } =
    [
        new TextStep(StepCode, ModuleCodes.Materials, "probe.what", TextKey, Next: null),
    ];
}

/// <summary>Its inline buttons; it answers with a toast so a test can see the press arrived where it belongs.</summary>
public sealed class ProbeCallbackHandler : ICallbackHandler
{
    public string Prefix => CallbackPrefixes.Materials;

    public Task<string?> HandleAsync(CallbackData data, IncomingUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Task.FromResult<string?>($"probe:{data.Action}:{data.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
    }
}

/// <summary>One configured bot instance and the modules it exposes — a <c>Bots:Instances:&lt;name&gt;</c> in one line.</summary>
/// <param name="Name">The instance name, as configuration spells it.</param>
/// <param name="Modules">The module codes it lists, in menu order.</param>
public sealed record TestBot(string Name, IReadOnlyList<string> Modules);

/// <summary>The demo module's resource file (<c>DemoTexts.resx</c> and its two copies).</summary>
public static class DemoTexts
{
    public static ResourceManager Resources { get; } = new("IBK.Bots.Testing.DemoTexts", typeof(DemoTexts).Assembly);
}
