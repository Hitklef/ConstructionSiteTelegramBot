using IBK.Bots.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace IBK.Bots.Materials.Infrastructure.Persistence;

/// <summary>
/// Design-time factory for <c>dotnet ef migrations add &lt;Name&gt; --project src/Modules/IBK.Bots.Materials.Infrastructure</c>
/// (README): scaffolding needs the model only, so the connection string is a placeholder that is never opened.
/// </summary>
internal sealed class MaterialsDbContextFactory : IDesignTimeDbContextFactory<MaterialsDbContext>
{
    public MaterialsDbContext CreateDbContext(string[] args)
    {
        DbContextOptionsBuilder<MaterialsDbContext> builder = new();
        builder.ConfigureNpgsql("Host=localhost;Database=ibk_bots;Username=ibk_owner", MaterialsDbContext.Schema);
        return new MaterialsDbContext(builder.Options);
    }
}
