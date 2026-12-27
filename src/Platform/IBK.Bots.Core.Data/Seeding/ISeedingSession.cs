using Microsoft.EntityFrameworkCore;

namespace IBK.Bots.Core.Data.Seeding;

/// <summary>Gives a seeder the migratable contexts bound to the owner connection; one instance per context type per run.</summary>
public interface ISeedingSession
{
    TContext Context<TContext>()
        where TContext : DbContext;
}
