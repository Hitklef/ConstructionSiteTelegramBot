using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data;
using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.MasterData;

/// <summary>
/// The write side of the runtime settings (plan/05 §4): an admin changes a global value or sets one for a single
/// object or person. A value is parsed against the key's type before it is stored, so a bad number can never reach a
/// handler; an override is only possible on keys the catalogue marks scoped; dropping an override deactivates the row
/// instead of deleting it, so the trail stays.
/// </summary>
public sealed class SettingsAdministration(
    IServiceScopeFactory scopes,
    SettingsCache cache,
    IAudit audit,
    IClock clock) : ISettingsAdministration
{
    public async Task<Result> SetGlobalAsync(string key, string? value, long? actorUserId, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        Setting? setting = await context.Settings.FirstOrDefaultAsync(item => item.Key == key, cancellationToken);
        if (setting is null)
        {
            return Unknown(key);
        }

        if (Validate(setting.ValueType, value) is { } failure)
        {
            return failure;
        }

        string? previous = setting.Value;
        setting.Value = value;
        setting.UpdatedBy = actorUserId;
        setting.UpdatedAt = clock.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(
            new AuditRecord("settings.set", "settings", key, actorUserId,
                Details: new Dictionary<string, string?> { ["from"] = previous, ["to"] = value }),
            cancellationToken);
        await cache.ReloadAsync(cancellationToken);
        return Result.Ok();
    }

    public async Task<Result> SetOverrideAsync(string key, string scopeType, long scopeId, string? value, long? actorUserId, CancellationToken cancellationToken = default)
    {
        if (!SettingScopes.IsKnown(scopeType))
        {
            return new AppError(MasterDataErrors.SettingScopeUnknown, ErrorLevel.Error, $"\"{scopeType}\" is not a scope: use object or user.");
        }

        using IServiceScope serviceScope = scopes.CreateScope();
        CoreDbContext context = serviceScope.ServiceProvider.GetRequiredService<CoreDbContext>();
        Setting? setting = await context.Settings.FirstOrDefaultAsync(item => item.Key == key, cancellationToken);
        if (setting is null)
        {
            return Unknown(key);
        }

        if (!setting.IsScoped)
        {
            return new AppError(
                MasterDataErrors.SettingNotScoped,
                ErrorLevel.Error,
                $"\"{key}\" is a platform-wide setting; it cannot be set for one object or one person.");
        }

        if (Validate(setting.ValueType, value) is { } failure)
        {
            return failure;
        }

        SettingOverride? row = await context.SettingOverrides
            .FirstOrDefaultAsync(item => item.Key == key && item.ScopeType == scopeType && item.ScopeId == scopeId, cancellationToken);
        if (row is null)
        {
            row = new SettingOverride { Key = key, ScopeType = scopeType, ScopeId = scopeId };
            context.SettingOverrides.Add(row);
        }

        string? previous = row.IsActive ? row.Value : null;
        row.Value = value;
        row.IsActive = true;
        row.UpdatedBy = actorUserId;
        row.UpdatedAt = clock.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(
            new AuditRecord("settings.override.set", "settings", key, actorUserId,
                ObjectId: scopeType == SettingScopes.ObjectScope ? scopeId : null,
                Details: new Dictionary<string, string?> { ["scope"] = scopeType, ["scope_id"] = scopeId.ToString(System.Globalization.CultureInfo.InvariantCulture), ["from"] = previous, ["to"] = value }),
            cancellationToken);
        await cache.ReloadAsync(cancellationToken);
        return Result.Ok();
    }

    public async Task<Result> ClearOverrideAsync(string key, string scopeType, long scopeId, long? actorUserId, CancellationToken cancellationToken = default)
    {
        using IServiceScope serviceScope = scopes.CreateScope();
        CoreDbContext context = serviceScope.ServiceProvider.GetRequiredService<CoreDbContext>();
        SettingOverride? row = await context.SettingOverrides
            .FirstOrDefaultAsync(item => item.Key == key && item.ScopeType == scopeType && item.ScopeId == scopeId, cancellationToken);
        if (row is null || !row.IsActive)
        {
            return Result.Ok();
        }

        row.IsActive = false;
        row.UpdatedBy = actorUserId;
        row.UpdatedAt = clock.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(
            new AuditRecord("settings.override.clear", "settings", key, actorUserId,
                ObjectId: scopeType == SettingScopes.ObjectScope ? scopeId : null,
                Details: new Dictionary<string, string?> { ["scope"] = scopeType, ["scope_id"] = scopeId.ToString(System.Globalization.CultureInfo.InvariantCulture) }),
            cancellationToken);
        await cache.ReloadAsync(cancellationToken);
        return Result.Ok();
    }

    private static Result Unknown(string key) =>
        new AppError(MasterDataErrors.SettingUnknown, ErrorLevel.Error, $"\"{key}\" is not a settings key of this platform.");

    /// <summary>A value that does not parse as its type never reaches the database (plan/05 §4).</summary>
    private static Result? Validate(string valueType, string? value)
    {
        if (value is null || SettingValueTypes.IsValid(valueType, value))
        {
            return null;
        }

        return new AppError(
            MasterDataErrors.SettingValueInvalid,
            ErrorLevel.Error,
            $"\"{value}\" is not a valid {valueType} value.");
    }
}
