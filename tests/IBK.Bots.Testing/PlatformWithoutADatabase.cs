using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.DependencyInjection;
using IBK.Bots.Core.Incidents;
using IBK.Bots.Core.Localization;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Testing;

/// <summary>
/// The few platform services a module needs to be <b>constructed</b> — the texts, the event catalogue, the settings
/// tier and the per-module state — with nothing behind them. It exists so that the checks a composition root makes
/// (two modules claiming one prefix, a flow belonging to nobody, a menu button that starts nothing) can be tested in
/// milliseconds: none of them has anything to do with a database, and a test that needed one to prove that would be
/// saying the opposite of what it means.
/// </summary>
public static class PlatformWithoutADatabase
{
    public static IServiceCollection AddPlatformStubs(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddModules();
        services.AddSingleton<ITexts>(static _ => Texts.CreateDefault());
        services.AddSingleton<IEventCatalog>(static _ => EventCatalog.CreateDefault());
        services.AddSingleton<ISettings, NoSettings>();
        services.AddSingleton<IUserModuleState, NoModuleState>();
        services.AddSingleton<PolicyGate>();
        return services;
    }

    /// <summary>A settings tier that declares nothing, so every policy falls back to its safe answer.</summary>
    private sealed class NoSettings : ISettings
    {
        public T Resolve<T>(string key, long? userId = null, long? objectId = null) => default!;

        public string? ResolveRaw(string key, long? userId = null, long? objectId = null) => null;

        public IReadOnlyList<SettingDescriptor> All() => [];

        public SettingDescriptor? Describe(string key) => null;
    }

    /// <summary>A module state that remembers nothing; a flow built on it simply asks every time.</summary>
    private sealed class NoModuleState : IUserModuleState
    {
        public Task<long?> GetLastObjectAsync(long userId, string moduleCode, CancellationToken cancellationToken = default) =>
            Task.FromResult<long?>(null);

        public Task SetLastObjectAsync(long userId, string moduleCode, long objectId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<string?> GetStateAsync(long userId, string moduleCode, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task SetStateAsync(long userId, string moduleCode, string? state, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
