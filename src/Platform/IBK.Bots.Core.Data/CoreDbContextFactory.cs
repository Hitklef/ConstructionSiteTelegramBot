using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace IBK.Bots.Core.Data;

/// <summary>
/// Design-time factory for <c>dotnet ef migrations add &lt;Name&gt; --project src/Platform/IBK.Bots.Core.Data</c> (README):
/// scaffolding needs the model only, so the connection string is a placeholder that is never opened.
/// </summary>
internal sealed class CoreDbContextFactory : IDesignTimeDbContextFactory<CoreDbContext>
{
    public CoreDbContext CreateDbContext(string[] args)
    {
        DbContextOptionsBuilder<CoreDbContext> builder = new();
        builder.ConfigureNpgsql("Host=localhost;Database=ibk_bots;Username=ibk_owner", CoreDbContext.SchemaName);
        return new CoreDbContext(builder.Options);
    }
}
