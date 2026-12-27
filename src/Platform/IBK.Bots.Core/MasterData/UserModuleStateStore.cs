using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data;
using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.MasterData;

/// <summary>
/// "Where this person left off" (DB_SCHEMA §1.2 <c>user_module_state</c>): one row per person and module, upserted
/// after a successful action. Not cached — it is written as often as it is read and only on paths that already touch
/// the database.
/// </summary>
public sealed class UserModuleStateStore(IServiceScopeFactory scopes, IClock clock, IObjectDirectory objects) : IUserModuleState
{
    public async Task<long?> GetLastObjectAsync(long userId, string moduleCode, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        long? lastObjectId = await context.UserModuleState.AsNoTracking()
            .Where(state => state.UserId == userId && state.ModuleCode == moduleCode)
            .Select(state => state.LastObjectId)
            .FirstOrDefaultAsync(cancellationToken);

        // An object that was archived (or taken away from this person) must not be offered as the first button.
        return lastObjectId is { } id && objects.FindById(id) is { IsActive: true } ? id : null;
    }

    public async Task SetLastObjectAsync(long userId, string moduleCode, long objectId, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        UserModuleStateRow row = await FindOrAddAsync(context, userId, moduleCode, cancellationToken);
        row.LastObjectId = objectId;
        row.LastUsedAt = clock.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<string?> GetStateAsync(long userId, string moduleCode, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        return await context.UserModuleState.AsNoTracking()
            .Where(state => state.UserId == userId && state.ModuleCode == moduleCode)
            .Select(state => state.State)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task SetStateAsync(long userId, string moduleCode, string? state, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        UserModuleStateRow row = await FindOrAddAsync(context, userId, moduleCode, cancellationToken);
        row.State = state;
        row.LastUsedAt = clock.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
    }

    private static async Task<UserModuleStateRow> FindOrAddAsync(CoreDbContext context, long userId, string moduleCode, CancellationToken cancellationToken)
    {
        UserModuleStateRow? row = await context.UserModuleState
            .FirstOrDefaultAsync(state => state.UserId == userId && state.ModuleCode == moduleCode, cancellationToken);
        if (row is null)
        {
            row = new UserModuleStateRow { UserId = userId, ModuleCode = moduleCode };
            context.UserModuleState.Add(row);
        }

        return row;
    }
}
