using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Data.Entities;
using IBK.Bots.Core.Data.External;
using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Staffing.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace IBK.Bots.Staffing.Infrastructure.Persistence;

/// <summary>
/// Schema <c>staffing</c> (DB_SCHEMA §3): who worked where, on which day, and the history of every correction. Two
/// tables, one partial unique index, and no deletions at all — a replaced report is kept, a cancelled one is kept,
/// and that is the whole audit the office was promised.
/// </summary>
public sealed class StaffingDbContext(DbContextOptions<StaffingDbContext> options)
    : ModuleDbContextBase(options), IMigratableContext
{
    public static int Order => ModuleMigrationOrder.Staffing;

    public static string Schema => ModuleCodes.Staffing;

    /// <summary>Nothing here is ever deleted: a report's whole point is that its history stands.</summary>
    public static IReadOnlyList<string> DeletableTables => [];

    public DbSet<ReportRow> Reports => Set<ReportRow>();

    public DbSet<ReportPersonRow> ReportPeople => Set<ReportPersonRow>();

    protected override string ModuleSchema => Schema;

    protected override void OnModuleCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<ReportRow>(entity =>
        {
            entity.ToTable("reports");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.Status).HasMaxLength(16);
            entity.Property(static row => row.Note).HasMaxLength(500);
            entity.Property(static row => row.SubmittedAt).HasDefaultValueSql("now()");
            entity.Property(static row => row.CreatedAt).HasDefaultValueSql("now()");

            // The one rule the database keeps for this module: one current report per object and day (plan/14 §4).
            entity.HasIndex(static row => new { row.ObjectId, row.WorkDate })
                .IsUnique()
                .HasFilter("status = 'current'");
            entity.HasIndex(static row => new { row.UserId, row.WorkDate });
            entity.HasIndex(static row => new { row.ObjectId, row.WorkDate, row.Status });

            entity.HasOne<ConstructionObject>().WithMany().HasForeignKey(static row => row.ObjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.UserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.CancelledBy).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ReportRow>().WithMany().HasForeignKey(static row => row.SupersededBy).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ReportPersonRow>(entity =>
        {
            entity.ToTable("report_people");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.NameRaw).HasMaxLength(120);
            entity.Property(static row => row.NameNormalized).HasMaxLength(120);

            entity.HasIndex(static row => new { row.ReportId, row.Position }).IsUnique();
            entity.HasIndex(static row => row.NameNormalized);

            entity.HasOne<ReportRow>().WithMany().HasForeignKey(static row => row.ReportId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
