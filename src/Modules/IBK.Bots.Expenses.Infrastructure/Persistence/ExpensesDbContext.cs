using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Data.Entities;
using IBK.Bots.Core.Data.External;
using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Expenses.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace IBK.Bots.Expenses.Infrastructure.Persistence;

/// <summary>
/// Schema <c>expenses</c> (DB_SCHEMA §2): what a foreman sent, what was written from it, and the duplicate guard's
/// memory. The context exists for the model and its migrations (plan/09 §4 — one context per schema, core's tables
/// as external keys); the stores of this module talk to the same tables through Npgsql, as core's own do.
/// </summary>
public sealed class ExpensesDbContext(DbContextOptions<ExpensesDbContext> options)
    : ModuleDbContextBase(options), IMigratableContext
{
    public static int Order => ModuleMigrationOrder.Expenses;

    public static string Schema => ModuleCodes.Expenses;

    /// <summary>The duplicate guard is memory with a retention, not a ledger: its purge job deletes.</summary>
    public static IReadOnlyList<string> DeletableTables => ["receipt_index"];

    public DbSet<SubmissionRow> Submissions => Set<SubmissionRow>();

    public DbSet<RecordRow> Records => Set<RecordRow>();

    public DbSet<ReceiptIndexRow> ReceiptIndex => Set<ReceiptIndexRow>();

    protected override string ModuleSchema => Schema;

    protected override void OnModuleCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        CoreExternalEntities.MapFilesAndAiRuns(modelBuilder);

        modelBuilder.Entity<SubmissionRow>(entity =>
        {
            entity.ToTable("submissions");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.Kind).HasMaxLength(16);
            entity.Property(static row => row.RawText).HasMaxLength(4000);
            entity.Property(static row => row.TgFileId).HasMaxLength(256);
            entity.Property(static row => row.TgFileUniqueId).HasMaxLength(128);
            entity.Property(static row => row.Status).HasMaxLength(32);
            entity.Property(static row => row.OcrSummary).HasColumnType("jsonb");
            entity.Property(static row => row.Prepared).HasColumnType("jsonb");
            entity.Property(static row => row.FailureCode).HasMaxLength(64);
            entity.Property(static row => row.ReceivedAt).HasDefaultValueSql("now()");

            entity.HasIndex(static row => new { row.BotId, row.ChatId, row.MessageId }).IsUnique();
            entity.HasIndex(static row => new { row.UserId, row.ReceivedAt });
            entity.HasIndex(static row => new { row.Status, row.ReceivedAt });

            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.UserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ConstructionObject>().WithMany().HasForeignKey(static row => row.ObjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<FileRow>().WithMany().HasForeignKey(static row => row.FileId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<AiRunRow>().WithMany().HasForeignKey(static row => row.AiRunId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RecordRow>(entity =>
        {
            entity.ToTable("records");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.Description).HasMaxLength(500);
            entity.Property(static row => row.Currency).HasMaxLength(3).IsFixedLength().HasDefaultValue("UAH");
            entity.Property(static row => row.Qty).HasColumnType("numeric(14,3)");
            entity.Property(static row => row.Unit).HasMaxLength(32);
            entity.Property(static row => row.Vendor).HasMaxLength(200);
            entity.Property(static row => row.Comment).HasMaxLength(500);
            entity.Property(static row => row.Confidence).HasColumnType("numeric(4,3)");
            entity.Property(static row => row.SourceKind).HasMaxLength(16);
            entity.Property(static row => row.Status).HasMaxLength(16);
            entity.Property(static row => row.CancelReason).HasMaxLength(500);
            entity.Property(static row => row.WrittenAt).HasDefaultValueSql("now()");

            entity.HasIndex(static row => new { row.ObjectId, row.ExpenseDate });
            entity.HasIndex(static row => new { row.UserId, row.WrittenAt });

            entity.HasOne<SubmissionRow>().WithMany().HasForeignKey(static row => row.SubmissionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.UserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.CancelledBy).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ConstructionObject>().WithMany().HasForeignKey(static row => row.ObjectId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ReceiptIndexRow>(entity =>
        {
            entity.ToTable("receipt_index");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.VendorNormalized).HasMaxLength(200);
            entity.Property(static row => row.TgFileUniqueId).HasMaxLength(128);
            entity.Property(static row => row.CreatedAt).HasDefaultValueSql("now()");

            entity.HasIndex(static row => new { row.ObjectId, row.ExpenseDate, row.AmountKop });
            entity.HasIndex(static row => row.TgFileUniqueId);
            entity.HasIndex(static row => row.CreatedAt);

            entity.HasOne<RecordRow>().WithMany().HasForeignKey(static row => row.RecordId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ConstructionObject>().WithMany().HasForeignKey(static row => row.ObjectId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
