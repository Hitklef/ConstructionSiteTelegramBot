using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Modules;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.Tests.Modules;

/// <summary>
/// The module contract as a composition root exercises it (plan/09 §7): two bots from one binary with different
/// menus (A01), and every way a module can claim ground somebody else already has (A02). The refusals are the
/// interesting half — each of them is a bug that would otherwise surface months later as data in the wrong module.
/// </summary>
public sealed class ModuleContractTests
{
    /// <summary>A01: one Host, two bots, two menus — decided by configuration and nothing else.</summary>
    [DatabaseFact]
    public async Task TwoBotsFromOneHostShowDifferentMenusAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(TwoBotsFromOneHostShowDifferentMenusAsync),
            bot: "main",
            modules: [new DemoModule(), new ClarifyingModule(), new ProbeModule()],
            bots:
            [
                new TestBot("main", [ModuleCodes.Expenses, ModuleCodes.Staffing, ModuleCodes.Materials]),
                new TestBot("office-only", [ModuleCodes.Materials]),
            ]);

        UserInfo person = await ForemanAsync(harness);

        Assert.Equal(
            [DemoFlow.FlowCode, ClarifyingFlow.FlowCode, ProbeModule.FlowCode],
            harness.Menu.Compose("main", person).Select(static item => item.EntryFlow.Code));

        Assert.Equal(
            [ProbeModule.FlowCode],
            harness.Menu.Compose("office-only", person).Select(static item => item.EntryFlow.Code));

        // Both bots are real: each has its own row, its own transport and its own chat queue.
        Assert.Equal(2, harness.Transports.Count);
        Assert.NotEqual(harness.Bots.Require("main"), harness.Bots.Require("office-only"));
    }

    /// <summary>A01: a bot that lists a module this binary does not carry gets a shorter menu, not a dead process.</summary>
    [DatabaseFact]
    public async Task AModuleNameNobodyBuiltIsSimplyNotInTheMenuAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AModuleNameNobodyBuiltIsSimplyNotInTheMenuAsync),
            bot: "main",
            modules: [new DemoModule()],
            bots: [new TestBot("main", [ModuleCodes.Expenses, ModuleCodes.Office])]);

        UserInfo person = await ForemanAsync(harness);

        Assert.Equal([DemoFlow.FlowCode], harness.Menu.Compose("main", person).Select(static item => item.EntryFlow.Code));
        Assert.Null(harness.Modules.Find(ModuleCodes.Office));
    }

    /// <summary>A01: the entry a module reserves for a role stays off everybody else's keyboard (UI_KIT §3).</summary>
    [DatabaseFact]
    public async Task AnEntryReservedForARoleIsOnlyShownToThatRoleAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AnEntryReservedForARoleIsOnlyShownToThatRoleAsync),
            bot: "main",
            modules: [new DemoModule(), new AdminOnlyModule()],
            bots: [new TestBot("main", [ModuleCodes.Expenses, ModuleCodes.Admin])]);

        UserInfo foreman = await ForemanAsync(harness);
        UserInfo admin = (await harness.Users.CreateAsync(
            new NewUser("Оксана Адмін", "+380441234567", RoleCodes.Admin, TelegramUserId: 4242), actorUserId: null)).Value;
        await harness.ReloadAsync();

        Assert.Equal([DemoFlow.FlowCode], harness.Menu.Compose("main", foreman).Select(static item => item.EntryFlow.Code));
        Assert.Equal(
            [DemoFlow.FlowCode, AdminOnlyModule.FlowCode],
            harness.Menu.Compose("main", harness.UserDirectory.FindById(admin.Id)!).Select(static item => item.EntryFlow.Code));
    }

    /// <summary>A02: every way two modules can claim the same ground, and the sentence each of them gets.</summary>
    [Theory]
    [MemberData(nameof(Collisions))]
    public void AModuleClaimingSomebodyElsesGroundStopsTheProcess(IBotModule first, IBotModule second, string expected)
    {
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => Build(first, second));

        Assert.Contains(expected, failure.Message, StringComparison.Ordinal);
        Assert.Contains(first.GetType().Name, failure.Message, StringComparison.Ordinal);
        Assert.Contains(second.GetType().Name, failure.Message, StringComparison.Ordinal);
    }

    public static TheoryData<IBotModule, IBotModule, string> Collisions() => new()
    {
        { new DemoModule(), new TwinModule(), "Two modules are registered as \"expenses\"" },
        { new ProbeModule(), new EventTwinModule(), "The event code \"materials.probe\" is claimed by" },
    };

    /// <summary>A02: a module whose code or two letters are not this platform's is refused before anything else.</summary>
    [Theory]
    [InlineData(ModuleCodes.Core, CallbackPrefixes.Core, "is not one of the module codes")]
    [InlineData("invented", CallbackPrefixes.Expenses, "is not one of the module codes")]
    [InlineData(ModuleCodes.Expenses, CallbackPrefixes.Materials, "which UI_KIT §3 does not give")]
    [InlineData(ModuleCodes.Expenses, CallbackPrefixes.Approvals, "which UI_KIT §3 does not give")]
    public void AModuleThatNamesItselfWronglyStopsTheProcess(string code, string prefix, string expected)
    {
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(
            () => Build(new WrongNameModule(code, prefix)));

        Assert.Contains(expected, failure.Message, StringComparison.Ordinal);
    }

    /// <summary>A02: a menu button that starts nothing is the one bug people report as "кнопка не працює".</summary>
    [Fact]
    public void AMenuButtonThatStartsNothingStopsTheProcess()
    {
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => Build(new EmptyModule()));

        Assert.Contains("starts the flow \"missing\", which it did not register", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>A02: a flow that arrives in the container naming a module nobody registered would answer invisibly.</summary>
    [Fact]
    public void AFlowWhoseModuleIsNotRegisteredStopsTheProcess()
    {
        ServiceCollection services = Compose(new DemoModule());
        services.AddSingleton<IFlow, ClarifyingFlow>();
        using ServiceProvider provider = services.BuildServiceProvider();

        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ModuleRegistry>());

        Assert.Contains("says it belongs to module \"staffing\", which is not registered", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>A module's texts and event codes reach the shared catalogues, and only through activation.</summary>
    [Fact]
    public void ActivationIsWhatPutsAModulesEventsIntoTheCatalogue()
    {
        using ServiceProvider provider = Compose(new ProbeModule()).BuildServiceProvider();

        Assert.Null(provider.GetRequiredService<IEventCatalog>().Find(ProbeModule.EventCode));

        provider.ActivateModules();

        Assert.NotNull(provider.GetRequiredService<IEventCatalog>().Find(ProbeModule.EventCode));
    }

    private static ModuleRegistry Build(params IBotModule[] modules)
    {
        using ServiceProvider provider = Compose(modules).BuildServiceProvider();
        return provider.GetRequiredService<ModuleRegistry>();
    }

    /// <summary>The module graph alone — no database, because none of these refusals should need one.</summary>
    private static ServiceCollection Compose(params IBotModule[] modules)
    {
        ServiceCollection services = new();
        IConfiguration configuration = new ConfigurationBuilder().Build();
        services.AddPlatformStubs();
        foreach (IBotModule module in modules)
        {
            services.AddBotModule(module, configuration);
        }

        return services;
    }

    private static async Task<UserInfo> ForemanAsync(MasterDataHarness harness)
    {
        UserInfo person = (await harness.Users.CreateAsync(
            new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, TelegramUserId: 100), actorUserId: null)).Value;
        await harness.ReloadAsync();
        return harness.UserDirectory.FindById(person.Id)!;
    }

    /// <summary>A second module calling itself <c>expenses</c>.</summary>
    private sealed class TwinModule : IBotModule
    {
        public string Code => ModuleCodes.Expenses;

        public string CallbackPrefix => CallbackPrefixes.Expenses;

        public ModuleMenuEntry MenuEntry => new() { CaptionKey = "twin.menu", EntryFlowCode = DemoFlow.FlowCode };

        public void ConfigureServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services, IConfiguration section)
        {
        }
    }

    /// <summary>A module declaring an event code another module already declared.</summary>
    private sealed class EventTwinModule : IBotModule
    {
        public string Code => ModuleCodes.Staffing;

        public string CallbackPrefix => CallbackPrefixes.Staffing;

        public ModuleMenuEntry MenuEntry => new() { CaptionKey = ClarifyingFlow.Menu, EntryFlowCode = ClarifyingFlow.FlowCode };

        public IEnumerable<EventDefinition> Events =>
        [
            new EventDefinition(ProbeModule.EventCode, ErrorLevel.Info, ModuleCodes.Staffing, "a", "b"),
        ];

        public void ConfigureServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services, IConfiguration section) =>
            services?.AddSingleton<IFlow, ClarifyingFlow>();
    }

    /// <summary>A module with a code or a prefix that is not its own.</summary>
    private sealed class WrongNameModule(string code, string prefix) : IBotModule
    {
        public string Code => code;

        public string CallbackPrefix => prefix;

        public ModuleMenuEntry MenuEntry => new() { CaptionKey = "wrong.menu", EntryFlowCode = "wrong" };

        public void ConfigureServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services, IConfiguration section)
        {
        }
    }

    /// <summary>A module whose menu button names a flow it never registered.</summary>
    private sealed class EmptyModule : IBotModule
    {
        public string Code => ModuleCodes.Office;

        public string CallbackPrefix => CallbackPrefixes.Office;

        public ModuleMenuEntry MenuEntry => new() { CaptionKey = "empty.menu", EntryFlowCode = "missing" };

        public void ConfigureServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services, IConfiguration section)
        {
        }
    }

    /// <summary>A module whose entry is for admins only — the ⚙️ Адмін row of UI_KIT §3.</summary>
    private sealed class AdminOnlyModule : IBotModule
    {
        public const string FlowCode = "admin_probe";

        public string Code => ModuleCodes.Admin;

        public string CallbackPrefix => CallbackPrefixes.Admin;

        public ModuleMenuEntry MenuEntry => new()
        {
            CaptionKey = "admin.menu",
            EntryFlowCode = FlowCode,
            Roles = [RoleCodes.Admin],
            SortOrder = 9,
        };

        public void ConfigureServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services, IConfiguration section) =>
            services?.AddSingleton<IFlow>(new SingleStepFlow(FlowCode, ModuleCodes.Admin, "admin.menu"));
    }

    /// <summary>The smallest flow there is: one text step and nothing after it.</summary>
    private sealed class SingleStepFlow(string code, string moduleCode, string menuKey) : IFlow
    {
        public string Code => code;

        public string ModuleCode => moduleCode;

        public string MenuKey => menuKey;

        public IReadOnlyList<IStep> Steps { get; } = [new TextStep("only", moduleCode, menuKey, "text", Next: null)];
    }
}
