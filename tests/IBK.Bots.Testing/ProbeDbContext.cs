using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Data.Entities;
using IBK.Bots.Core.Data.External;
using IBK.Bots.Core.Data.Startup;
using Microsoft.EntityFrameworkCore;

namespace IBK.Bots.Testing;

/// <summary>One row a module writes: who wrote it, about which object, and what they said.</summary>
public sealed class ProbeNote
{
    public long Id { get; set; }

    /// <summary>Foreign key into <c>core.users</c> — the whole point of the external mapping.</summary>
    public long UserId { get; set; }

    public long? ObjectId { get; set; }

    public required string Text { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// A module's schema, as plan/09 §4 describes the pattern: its own schema, its own <c>__ef_migrations</c>, its own
/// tables, and foreign keys into <c>core</c> tables it references but does not own. Everything here except the one
/// entity is inherited, which is the point — a module author writes the tables and nothing else.
/// </summary>
public sealed class ProbeDbContext(DbContextOptions<ProbeDbContext> options)
    : ModuleDbContextBase(options), IMigratableContext
{
    public static int Order => ModuleMigrationOrder.Materials;

    public static string Schema => ModuleCodes.Materials;

    /// <summary>Nothing here is technical, so nothing may be deleted: a note is a record (SECURITY §2).</summary>
    public static IReadOnlyList<string> DeletableTables => [];

    public DbSet<ProbeNote> Notes => Set<ProbeNote>();

    protected override string ModuleSchema => Schema;

    protected override void OnModuleCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<ProbeNote>(entity =>
        {
            entity.ToTable("notes");
            entity.HasKey(static note => note.Id);
            entity.Property(static note => note.Text).HasMaxLength(200);
            entity.Property(static note => note.CreatedAt).HasDefaultValueSql("now()");
            entity.HasOne<User>().WithMany().HasForeignKey(static note => note.UserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ConstructionObject>().WithMany().HasForeignKey(static note => note.ObjectId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
