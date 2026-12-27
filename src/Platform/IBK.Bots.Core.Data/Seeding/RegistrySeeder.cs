using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace IBK.Bots.Core.Data.Seeding;

/// <summary>
/// DB_SCHEMA §1.1 / §7: <c>modules</c> from <see cref="ModuleCodes"/> (insert missing, refresh name key and visibility, never
/// touch an admin's <c>is_enabled</c>), <c>bots</c> upserted from the configured instances (a bot that left configuration is
/// disabled, never deleted) and <c>bot_modules</c> synchronised with each bot's module list in menu order.
/// </summary>
public sealed class RegistrySeeder(IBotInstanceCatalog bots) : IDataSeeder
{
    public int Order => 0;

    public async Task SeedAsync(ISeedingSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        CoreDbContext context = session.Context<CoreDbContext>();

        await SeedModulesAsync(context, cancellationToken);
        await SeedBotsAsync(context, cancellationToken);
    }

    /// <summary>The numeric bot id is the part of a BotFather token before the colon; <see langword="null"/> without a usable token.</summary>
    public static long? TelegramBotId(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        ReadOnlySpan<char> prefix = token.AsSpan().Trim();
        int colon = prefix.IndexOf(':');
        if (colon <= 0)
        {
            return null;
        }

        return long.TryParse(prefix[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out long id) ? id : null;
    }

    private static async Task SeedModulesAsync(CoreDbContext context, CancellationToken cancellationToken)
    {
        Dictionary<string, RegisteredModule> existing = await context.Modules.ToDictionaryAsync(static module => module.Code, StringComparer.Ordinal, cancellationToken);
        foreach (string code in ModuleCodes.All)
        {
            string nameKey = ModuleCodes.NameKey(code);
            bool hidden = ModuleCodes.IsHidden(code);
            if (existing.TryGetValue(code, out RegisteredModule? module))
            {
                module.NameKey = nameKey;
                module.IsHidden = hidden;
            }
            else
            {
                context.Modules.Add(new RegisteredModule { Code = code, NameKey = nameKey, IsHidden = hidden });
            }
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    private async Task SeedBotsAsync(CoreDbContext context, CancellationToken cancellationToken)
    {
        Dictionary<string, Bot> existing = await context.Bots
            .Include(static bot => bot.Modules)
            .ToDictionaryAsync(static bot => bot.Code, StringComparer.Ordinal, cancellationToken);

        HashSet<string> configured = new(StringComparer.Ordinal);
        foreach (string name in bots.Names)
        {
            configured.Add(name);
            BotInstanceOptions options = bots.Resolve(name);
            if (!existing.TryGetValue(name, out Bot? bot))
            {
                bot = new Bot { Code = name, Name = name };
                context.Bots.Add(bot);
            }

            bot.IsEnabled = options.Enabled;
            if (TelegramBotId(options.Token) is { } telegramBotId)
            {
                bot.TgBotId = telegramBotId;
            }

            SynchroniseModules(context, bot, options.Modules);
        }

        foreach (Bot orphan in existing.Values.Where(bot => !configured.Contains(bot.Code) && bot.IsEnabled))
        {
            orphan.IsEnabled = false;
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The link rows follow the configured list exactly: missing ones are added, extra ones removed, positions refreshed.</summary>
    private static void SynchroniseModules(CoreDbContext context, Bot bot, List<string> desired)
    {
        foreach (BotModule link in bot.Modules.Where(link => !desired.Contains(link.ModuleCode, StringComparer.Ordinal)).ToList())
        {
            bot.Modules.Remove(link);
            context.BotModules.Remove(link);
        }

        for (int position = 0; position < desired.Count; position++)
        {
            string code = desired[position];
            BotModule? link = bot.Modules.FirstOrDefault(link => link.ModuleCode == code);
            if (link is null)
            {
                bot.Modules.Add(new BotModule { ModuleCode = code, SortOrder = position });
            }
            else
            {
                link.SortOrder = position;
            }
        }
    }
}
