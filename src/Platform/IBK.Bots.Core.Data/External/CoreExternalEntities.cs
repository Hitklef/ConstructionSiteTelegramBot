using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace IBK.Bots.Core.Data.External;

/// <summary>
/// The <c>core</c> tables a module's own schema may point at (plan/09 §4). A module records who did something and on
/// which object, so its rows carry foreign keys to <c>core.users</c> and <c>core.objects</c> — but it does not own
/// those tables, must not create them and must not migrate them. EF is told exactly that: the entities are in the
/// model, so a relationship and its foreign key are real, and they are excluded from migrations, so the module's own
/// migration creates only the module's own tables.
/// <para>
/// That is the whole of the isolation promise from the database's side: removing a module removes its schema and
/// nothing else, and two modules that both reference a person do not fight over her row.
/// </para>
/// </summary>
public static class CoreExternalEntities
{
    /// <summary>Call this first in a module context's <c>OnModelCreating</c>.</summary>
    public static ModelBuilder Map(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("users", CoreDbContext.SchemaName, static table => table.ExcludeFromMigrations());
            entity.HasKey(static user => user.Id);
            // Everything else about a person is core's business: the module needs the key and nothing more.
            entity.Ignore(static user => user.Roles);
            entity.Ignore(static user => user.Objects);
        });

        modelBuilder.Entity<ConstructionObject>(entity =>
        {
            entity.ToTable("objects", CoreDbContext.SchemaName, static table => table.ExcludeFromMigrations());
            entity.HasKey(static site => site.Id);
            entity.Ignore(static site => site.Foremen);
        });

        return modelBuilder;
    }

    /// <summary>
    /// <c>core.files</c> and <c>core.ai_runs</c> as a module sees them — keys to point a foreign key at (part 13: a
    /// submission remembers its photo and the run that read it). Called after <see cref="Map"/> by the contexts that
    /// need them; the probe of part 09 does not, and its snapshot stays what it was.
    /// </summary>
    public static ModelBuilder MapFilesAndAiRuns(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<FileRow>(entity =>
        {
            entity.ToTable("files", CoreDbContext.SchemaName, static table => table.ExcludeFromMigrations());
            entity.HasKey(static file => file.Id);
        });

        modelBuilder.Entity<AiRunRow>(entity =>
        {
            entity.ToTable("ai_runs", CoreDbContext.SchemaName, static table => table.ExcludeFromMigrations());
            entity.HasKey(static run => run.Id);
        });

        return modelBuilder;
    }
}
