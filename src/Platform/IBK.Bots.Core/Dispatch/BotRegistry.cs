using IBK.Bots.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.Dispatch;

/// <summary>
/// The bridge between the name a bot has in configuration (<c>main</c>) and the id it has in the database
/// (<c>core.bots.id</c>), which every row the dispatcher writes needs. Bots change only when configuration changes,
/// and configuration changes only with a restart, so this is loaded once after the seeders and then never again —
/// there is nothing here for a cache invalidation to be right about.
/// </summary>
public sealed class BotRegistry(IServiceScopeFactory scopes)
{
    private volatile Dictionary<string, long> _ids = new(StringComparer.Ordinal);

    /// <summary>Whether the registry has been loaded; before that every lookup fails.</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>Reads <c>core.bots</c>; called by the dispatcher host once the migrations and seeders are done.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        _ids = await context.Bots.AsNoTracking().ToDictionaryAsync(static bot => bot.Code, static bot => bot.Id, StringComparer.Ordinal, cancellationToken);
        IsLoaded = true;
    }

    /// <summary>The database id of a bot instance, or <see langword="null"/> when it has no row (it is not configured).</summary>
    public long? Find(string bot) => _ids.TryGetValue(bot, out long id) ? id : null;

    /// <summary>The instance name behind a database id — what a row read back from a table has to be turned into.</summary>
    public string? Find(long botId)
    {
        foreach (KeyValuePair<string, long> entry in _ids)
        {
            if (entry.Value == botId)
            {
                return entry.Key;
            }
        }

        return null;
    }

    /// <summary>The database id, or a failure that names the bot — a caller that gets here has a composition bug.</summary>
    public long Require(string bot) =>
        Find(bot) ?? throw new InvalidOperationException(
            $"The bot instance \"{bot}\" has no row in core.bots; the registry seeder writes one for every configured instance.");
}
