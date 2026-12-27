using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data;
using IBK.Bots.Core.Data.Entities;
using IBK.Bots.Core.Data.Seeding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Core.MasterData;

/// <summary>DB_SCHEMA §7: the roles the platform owns, inserted once and never changed by a deployment afterwards.</summary>
public sealed class RolesSeeder : IDataSeeder
{
    public int Order => 10;

    public async Task SeedAsync(ISeedingSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        CoreDbContext context = session.Context<CoreDbContext>();

        HashSet<string> existing = [.. await context.Roles.Select(role => role.Code).ToListAsync(cancellationToken)];
        foreach (string code in RoleCodes.All.Where(code => !existing.Contains(code)))
        {
            context.Roles.Add(new Role { Code = code, NameKey = RoleCodes.NameKey(code), IsSystem = true });
        }

        await context.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// DB_SCHEMA §7: the settings catalogue. Only missing keys are inserted — a value an admin changed survives every
/// deployment — while the type, the module and the scoped flag are kept in step with the code, because those are the
/// platform's decision, not the admin's. The monitoring chat id is taken from configuration the first time.
/// </summary>
public sealed partial class SettingsSeeder(IBotInstanceCatalog bots, ILogger<SettingsSeeder> logger) : IDataSeeder
{
    public int Order => 20;

    public async Task SeedAsync(ISeedingSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        CoreDbContext context = session.Context<CoreDbContext>();

        Dictionary<string, Setting> existing = await context.Settings.ToDictionaryAsync(setting => setting.Key, StringComparer.Ordinal, cancellationToken);
        int added = 0;
        foreach (SettingDefinition definition in SettingsCatalogue.All)
        {
            if (existing.TryGetValue(definition.Key, out Setting? setting))
            {
                setting.ValueType = definition.ValueType;
                setting.ModuleCode = definition.ModuleCode;
                setting.DescriptionKey = definition.DescriptionKey;
                setting.IsScoped = definition.IsScoped;
                if (definition.Key == SettingsCatalogue.MonitoringChatId)
                {
                    FollowConfiguration(setting);
                }

                continue;
            }

            context.Settings.Add(new Setting
            {
                Key = definition.Key,
                Value = definition.DefaultValue ?? DefaultFromConfiguration(definition.Key),
                ValueType = definition.ValueType,
                ModuleCode = definition.ModuleCode,
                DescriptionKey = definition.DescriptionKey,
                IsScoped = definition.IsScoped,
            });
            added++;
        }

        await context.SaveChangesAsync(cancellationToken);
        if (added > 0)
        {
            LogSeeded(logger, added);
        }
    }

    /// <summary>The monitoring group is configured per bot; the settings row is where the rest of the platform reads it.</summary>
    private string? DefaultFromConfiguration(string key)
    {
        if (key != SettingsCatalogue.MonitoringChatId)
        {
            return null;
        }

        long chatId = bots.Names
            .Select(bots.Resolve)
            .Where(static instance => instance.Enabled && instance.HasMonitoringChat)
            .Select(static instance => instance.MonitoringChatId)
            .FirstOrDefault();
        return chatId == 0 ? null : chatId.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The one setting that follows the configuration on every start rather than only on the first (plan/21 §4):
    /// the id lives in <c>.env</c>, and the runbook's first start is made with the placeholder
    /// (<see cref="BotInstanceOptions.MonitoringChatIdNotYet"/>) because the real id is learned from the running bot.
    /// Left to the ordinary rule, that placeholder would have been the group's id for good — the seeder never
    /// touches an existing value — and nothing would ever have reached the group. A value an administrator set on
    /// the screen survives only while the configuration names no real group.
    /// </summary>
    private void FollowConfiguration(Setting setting)
    {
        string? configured = DefaultFromConfiguration(SettingsCatalogue.MonitoringChatId);
        if (configured is not null)
        {
            setting.Value = configured;
        }
        else if (setting.Value == BotInstanceOptions.MonitoringChatIdNotYet.ToString(CultureInfo.InvariantCulture))
        {
            setting.Value = null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Settings catalogue: {Added} new key(s) inserted")]
    private static partial void LogSeeded(ILogger logger, int added);
}

/// <summary>
/// The owner (DB_SCHEMA §7): the first administrator exists before anybody can add one, seeded from
/// <c>Seed:FirstAdmin</c>. Idempotent — the row is created once, the Telegram id is kept in step with configuration,
/// and the <c>admin</c> role is granted if it is missing. The name, the number and the language are the panel's once
/// the row exists: the owner sets them on his own card like anybody else's (2026-09-28). Without the configuration
/// nothing happens.
/// </summary>
public sealed partial class FirstAdminSeeder(IOptions<SeedOptions> options, IClock clock, ILogger<FirstAdminSeeder> logger) : IDataSeeder
{
    public int Order => 30;

    public async Task SeedAsync(ISeedingSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);

        FirstAdminOptions admin = options.Value.FirstAdmin;
        if (!admin.IsConfigured || !PhoneNumber.TryNormalise(admin.Phone, out string phone))
        {
            return;
        }

        // The owner is his Telegram account first and his number second: the account never changes, and the number
        // does whenever he types a new one on his own card. Found by the number alone, the next start would have made
        // a second owner of the old number — and failed on the way, because an account belongs to one person.
        CoreDbContext context = session.Context<CoreDbContext>();
        User? user = admin.TelegramUserId == 0
            ? null
            : await context.Users.FirstOrDefaultAsync(existing => existing.TgUserId == admin.TelegramUserId, cancellationToken);
        user ??= await context.Users.FirstOrDefaultAsync(existing => existing.Phone == phone, cancellationToken);
        if (user is null)
        {
            user = new User
            {
                FullName = string.IsNullOrWhiteSpace(admin.FullName) ? phone : admin.FullName.Trim(),
                Phone = phone,
                Lang = Languages.Default,
                TgUserId = admin.TelegramUserId == 0 ? null : admin.TelegramUserId,
                CreatedAt = clock.UtcNow,
            };
            context.Users.Add(user);
            await context.SaveChangesAsync(cancellationToken);
            LogCreated(logger, phone);
        }
        else if (admin.TelegramUserId != 0 && user.TgUserId != admin.TelegramUserId)
        {
            user.TgUserId = admin.TelegramUserId;
            await context.SaveChangesAsync(cancellationToken);
        }

        // The configured owner is an administrator whatever happened in the panel: a revoked row is given back rather
        // than added a second time (the key is the person and the role, and rows are never deleted).
        UserRole? role = await context.UserRoles.FirstOrDefaultAsync(link => link.UserId == user.Id && link.RoleCode == RoleCodes.Admin, cancellationToken);
        if (role is null)
        {
            context.UserRoles.Add(new UserRole { UserId = user.Id, RoleCode = RoleCodes.Admin, GrantedAt = clock.UtcNow });
            await context.SaveChangesAsync(cancellationToken);
            LogGranted(logger, phone);
        }
        else if (role.RevokedAt is not null)
        {
            role.RevokedAt = null;
            role.RevokedBy = null;
            role.GrantedAt = clock.UtcNow;
            role.GrantedBy = null;
            await context.SaveChangesAsync(cancellationToken);
            LogGranted(logger, phone);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "First administrator seeded from configuration ({Phone})")]
    private static partial void LogCreated(ILogger logger, string phone);

    [LoggerMessage(Level = LogLevel.Information, Message = "The admin role was granted to the configured first administrator ({Phone})")]
    private static partial void LogGranted(ILogger logger, string phone);
}
