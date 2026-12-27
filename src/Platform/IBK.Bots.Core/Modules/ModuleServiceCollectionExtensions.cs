using System.Resources;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.Telegram;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using CoreIncidents = IBK.Bots.Core.Incidents;
using CoreLocalization = IBK.Bots.Core.Localization;

namespace IBK.Bots.Core.Modules;

/// <summary>
/// How a module joins the platform (plan/09 §4): one line in the composition root per module, and no scanning. The
/// call does the wiring a module would otherwise have to remember — its flows reach the conversation engine, its
/// buttons reach the callback router, its texts reach the localisation, its events reach the catalogue — so that a
/// module author writes the module and not its plumbing, and so that forgetting one of those is impossible.
/// </summary>
public static class ModuleServiceCollectionExtensions
{
    /// <summary>The configuration section a module is handed: its own, and nothing else.</summary>
    public static string SectionOf(string moduleCode) => "Modules:" + moduleCode;

    /// <summary>
    /// Registers one module. <paramref name="configuration"/> is the root; the module is handed
    /// <see cref="SectionOf">its own section</see>.
    /// </summary>
    public static IServiceCollection AddBotModule<TModule>(this IServiceCollection services, IConfiguration configuration)
        where TModule : IBotModule, new() =>
        services.AddBotModule(new TModule(), configuration);

    /// <summary>Registers a module instance; the overload a module with constructor arguments uses.</summary>
    public static IServiceCollection AddBotModule(this IServiceCollection services, IBotModule module, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton(module);

        // The module's own services — and its flows, buttons, operations and status provider, which it registers
        // like any other service because they need the platform's own. The registry collects them from the container
        // and refuses anything that belongs to a module nobody registered.
        module.ConfigureServices(services, configuration.GetSection(SectionOf(module.Code)));

        // The texts and the event catalogue are single mutable instances shared by the whole process, so a module
        // must not write to them from inside a DI factory — the order factories run in is nobody's business. They
        // are applied once, by ActivateModules, after the container exists.
        services.AddSingleton<IModuleContribution>(new TextsAndEvents(module));
        return services;
    }

    /// <summary>
    /// Applies every module's contributions and builds the registry — which is where a duplicate callback prefix, or
    /// a flow belonging to somebody else, stops the process. Called once by the Host's start sequence, before the
    /// first update can arrive.
    /// </summary>
    public static ModuleRegistry ActivateModules(this IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        foreach (IModuleContribution contribution in services.GetServices<IModuleContribution>())
        {
            contribution.Apply(services);
        }

        ModuleRegistry registry = services.GetRequiredService<ModuleRegistry>();
        registry.CheckCallbacks(services.GetServices<ICallbackHandler>());
        return registry;
    }

    /// <summary>Something a module adds to a service the platform already owns, applied once after the container is built.</summary>
    public interface IModuleContribution
    {
        void Apply(IServiceProvider services);
    }

    /// <summary>Puts a module's <c>.resx</c> under its own prefix and its event codes into the catalogue.</summary>
    private sealed class TextsAndEvents(IBotModule module) : IModuleContribution
    {
        public void Apply(IServiceProvider services)
        {
            if (services.GetRequiredService<ITexts>() is CoreLocalization.Texts texts)
            {
                foreach (ResourceManager resources in module.Texts)
                {
                    texts.Register(module.Code, resources);
                }
            }

            if (services.GetRequiredService<IEventCatalog>() is CoreIncidents.EventCatalog catalogue)
            {
                foreach (EventDefinition definition in module.Events)
                {
                    catalogue.Register(definition);
                }
            }
        }
    }
}
