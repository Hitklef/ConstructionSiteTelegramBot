using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.MasterData;

/// <summary>
/// The in-process copy of the runtime settings: every policy question on the hot path ("does this object still confirm
/// staffing?") is answered from memory. Starts on the catalogue defaults so a process is never policy-less, and is
/// replaced whole on <c>NOTIFY settings_changed</c>.
/// </summary>
public sealed class SettingsCache(IServiceScopeFactory scopes) : ISettings, IDisposable
{
    private volatile SettingsSnapshot _snapshot = SettingsSnapshot.Defaults;

    private readonly SemaphoreSlim _reloads = new(1, 1);

    public SettingsSnapshot Snapshot => _snapshot;

    /// <summary>True once the database values replaced the catalogue defaults.</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>Reads the settings and their overrides and swaps the snapshot; one reload at a time, as in <see cref="MasterDataCache"/>.</summary>
    public async Task ReloadAsync(CancellationToken cancellationToken)
    {
        await _reloads.WaitAsync(cancellationToken);
        try
        {
            using IServiceScope scope = scopes.CreateScope();
            CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            List<SettingDescriptor> settings = await context.Settings.AsNoTracking()
                .Select(setting => new SettingDescriptor(
                    setting.Key,
                    setting.ValueType,
                    setting.Value,
                    setting.ModuleCode,
                    setting.DescriptionKey,
                    setting.IsScoped,
                    setting.Overrides
                        .Where(item => item.IsActive)
                        .Select(item => new SettingOverrideInfo(item.ScopeType, item.ScopeId, item.Value))
                        .ToList()))
                .ToListAsync(cancellationToken);

            _snapshot = new SettingsSnapshot(settings);
            IsLoaded = true;
        }
        finally
        {
            _reloads.Release();
        }
    }

    public T Resolve<T>(string key, long? userId = null, long? objectId = null) => _snapshot.Resolve<T>(key, userId, objectId);

    public string? ResolveRaw(string key, long? userId = null, long? objectId = null) => _snapshot.Resolve(key, userId, objectId);

    public IReadOnlyList<SettingDescriptor> All() => _snapshot.Settings;

    public SettingDescriptor? Describe(string key) => _snapshot.Describe(key);

    public void Dispose() => _reloads.Dispose();
}
