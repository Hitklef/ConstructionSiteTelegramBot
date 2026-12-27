using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Data.Entities;
using IBK.Bots.Core.Data.External;
using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace IBK.Bots.Materials.Infrastructure.Persistence;

/// <summary>
/// Schema <c>materials</c> (DB_SCHEMA §4): the versioned resource sheet of each object, the requests made against
/// it, their positions and the trail of everything that happened to each one (part 15); the delivery notes that
/// arrive, their lines, the analogues both sides agreed to and what the matcher could not settle (part 16).
/// Nothing here is ever deleted — a request that was refused, a document that was rejected, a line that was struck
/// off are all facts about the site, and part 22's reports are going to want them.
/// </summary>
public sealed class MaterialsDbContext(DbContextOptions<MaterialsDbContext> options)
    : ModuleDbContextBase(options), IMigratableContext
{
    public static int Order => ModuleMigrationOrder.Materials;

    public static string Schema => ModuleCodes.Materials;

    /// <summary>A request lives for weeks and its history is the point; nothing is removed.</summary>
    public static IReadOnlyList<string> DeletableTables => [];

    public DbSet<ResourceVersionRow> ResourceVersions => Set<ResourceVersionRow>();

    public DbSet<ResourceItemRow> ResourceItems => Set<ResourceItemRow>();

    public DbSet<RequestRow> Requests => Set<RequestRow>();

    public DbSet<RequestItemRow> RequestItems => Set<RequestItemRow>();

    public DbSet<RequestEventRow> RequestEvents => Set<RequestEventRow>();

    public DbSet<DeliveryRow> Deliveries => Set<DeliveryRow>();

    public DbSet<DeliveryItemRow> DeliveryItems => Set<DeliveryItemRow>();

    public DbSet<DeliveryFileRow> DeliveryFiles => Set<DeliveryFileRow>();

    public DbSet<DeliveryDocumentRow> DeliveryDocuments => Set<DeliveryDocumentRow>();

    public DbSet<SubstitutionRow> Substitutions => Set<SubstitutionRow>();

    public DbSet<MatchDictionaryRow> MatchDictionary => Set<MatchDictionaryRow>();

    public DbSet<QuestionRow> Questions => Set<QuestionRow>();

    public DbSet<ActRow> Acts => Set<ActRow>();

    public DbSet<ActItemRow> ActItems => Set<ActItemRow>();

    protected override string ModuleSchema => Schema;

    protected override void OnModuleCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        // An imported sheet remembers the workbook it came from, so a discrepancy can be checked against the file.
        CoreExternalEntities.MapFilesAndAiRuns(modelBuilder);

        modelBuilder.Entity<ResourceVersionRow>(entity =>
        {
            entity.ToTable("resource_versions");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.LoadedAt).HasDefaultValueSql("now()");
            entity.Property(static row => row.Note).HasMaxLength(1000);

            // One current sheet per object, kept by the database rather than by whoever imports next.
            entity.HasIndex(static row => row.ObjectId)
                .IsUnique()
                .HasFilter("is_current");
            entity.HasIndex(static row => new { row.ObjectId, row.VersionNo }).IsUnique();

            entity.HasOne<ConstructionObject>().WithMany().HasForeignKey(static row => row.ObjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.LoadedBy).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<FileRow>().WithMany().HasForeignKey(static row => row.SourceFileId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ResourceItemRow>(entity =>
        {
            entity.ToTable("resource_items");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.PosNo).HasMaxLength(32);
            entity.Property(static row => row.Name).HasMaxLength(ResourceSheet.MaximumNameLength);
            entity.Property(static row => row.Unit).HasMaxLength(32);
            entity.Property(static row => row.QtyPlan).HasPrecision(18, 3);

            // Unique among the live positions only (plan/15 §14): a struck-off position keeps its row and its number,
            // and a new material may be written under that number in the same version.
            entity.HasIndex(static row => new { row.VersionId, row.PosNo }).IsUnique().HasFilter("removed_at IS NULL");
            entity.HasIndex(static row => new { row.ObjectId, row.PosNo });

            entity.HasOne<ResourceVersionRow>().WithMany().HasForeignKey(static row => row.VersionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ConstructionObject>().WithMany().HasForeignKey(static row => row.ObjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.AddedBy).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.ExhaustedBy).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.RemovedBy).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RequestRow>(entity =>
        {
            entity.ToTable("requests");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.PublicId).HasMaxLength(PublicId.MaximumLength);
            entity.Property(static row => row.RawText).HasMaxLength(4000);
            entity.Property(static row => row.CreatedAt).HasDefaultValueSql("now()");

            entity.HasIndex(static row => row.PublicId).IsUnique();
            entity.HasIndex(static row => new { row.ObjectId, row.CreatedAt });
            entity.HasIndex(static row => new { row.CreatedBy, row.CreatedAt });

            entity.HasOne<ConstructionObject>().WithMany().HasForeignKey(static row => row.ObjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RequestItemRow>(entity =>
        {
            entity.ToTable("request_items");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.PosNo).HasMaxLength(32);
            entity.Property(static row => row.Name).HasMaxLength(ResourceSheet.MaximumNameLength);
            entity.Property(static row => row.Unit).HasMaxLength(32);
            entity.Property(static row => row.QtyOrdered).HasPrecision(18, 3);
            entity.Property(static row => row.RejectComment).HasMaxLength(500);
            entity.Property(static row => row.Comment).HasMaxLength(500);
            entity.Property(static row => row.CloseReason).HasMaxLength(500);

            entity.HasIndex(static row => new { row.RequestId, row.LineNo }).IsUnique();
            entity.HasIndex(static row => row.ResourceItemId);

            // «Стан заявок» asks one question of this table — what is open on this object — and part 16 asks the
            // same one before matching a delivery line, so the open rows are indexed apart from the closed ones.
            entity.HasIndex(static row => new { row.ObjectId, row.ApprovedAt })
                .HasFilter("rejected_at IS NULL AND cancelled_at IS NULL");

            entity.HasOne<RequestRow>().WithMany().HasForeignKey(static row => row.RequestId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ConstructionObject>().WithMany().HasForeignKey(static row => row.ObjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ResourceItemRow>().WithMany().HasForeignKey(static row => row.ResourceItemId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.ApprovedBy).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.RejectedBy).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.OrderedBy).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.CancelledBy).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.ClosedBy).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RequestEventRow>(entity =>
        {
            entity.ToTable("request_events");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.Event).HasMaxLength(32);
            entity.Property(static row => row.At).HasDefaultValueSql("now()");
            entity.Property(static row => row.Details).HasColumnType("jsonb");

            entity.HasIndex(static row => new { row.RequestItemId, row.At });

            entity.HasOne<RequestItemRow>().WithMany().HasForeignKey(static row => row.RequestItemId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DeliveryRow>(entity =>
        {
            entity.ToTable("deliveries");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.PublicId).HasMaxLength(32);
            entity.Property(static row => row.Source).HasMaxLength(32);
            entity.Property(static row => row.Status).HasMaxLength(32);
            entity.Property(static row => row.DocNo).HasMaxLength(64);
            entity.Property(static row => row.Supplier).HasMaxLength(200);
            entity.Property(static row => row.RejectReason).HasMaxLength(500);
            entity.Property(static row => row.ReverseReason).HasMaxLength(500);
            entity.Property(static row => row.TelegramFileUniqueId).HasMaxLength(200);
            entity.Property(static row => row.CreatedAt).HasDefaultValueSql("now()");

            entity.HasIndex(static row => row.PublicId).IsUnique();
            entity.HasIndex(static row => new { row.ObjectId, row.Status });
            entity.HasIndex(static row => row.RequestId);
            entity.HasIndex(static row => new { row.ReportedBy, row.CreatedAt });

            // The same photograph twice is the same document; refused before a byte is downloaded (plan/16 §4).
            entity.HasIndex(static row => row.TelegramFileUniqueId)
                .IsUnique()
                .HasFilter("telegram_file_unique_id IS NOT NULL");

            entity.HasOne<ConstructionObject>().WithMany().HasForeignKey(static row => row.ObjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<RequestRow>().WithMany().HasForeignKey(static row => row.RequestId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.ReportedBy).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.RejectedBy).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.PostedBy).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.ReversedBy).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<AiRunRow>().WithMany().HasForeignKey(static row => row.AiRunId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DeliveryDocumentRow>(entity =>
        {
            entity.ToTable("delivery_documents");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.DocNo).HasMaxLength(64);
            entity.Property(static row => row.Supplier).HasMaxLength(200);
            entity.Property(static row => row.CreatedAt).HasDefaultValueSql("now()");

            entity.HasIndex(static row => new { row.DeliveryId, row.No }).IsUnique();

            entity.HasOne<DeliveryRow>().WithMany().HasForeignKey(static row => row.DeliveryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DeliveryItemRow>(entity =>
        {
            entity.ToTable("delivery_items");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.NameInDoc).HasMaxLength(ResourceSheet.MaximumNameLength);
            entity.Property(static row => row.Unit).HasMaxLength(32);
            entity.Property(static row => row.Qty).HasPrecision(18, 3);
            entity.Property(static row => row.SurplusQty).HasPrecision(18, 3);
            entity.Property(static row => row.ShortageQty).HasPrecision(18, 3);
            entity.Property(static row => row.MatchKind).HasMaxLength(32);
            entity.Property(static row => row.MatchConfidence).HasPrecision(4, 3);
            entity.Property(static row => row.Status).HasMaxLength(32);
            entity.Property(static row => row.Note).HasMaxLength(500);
            entity.Property(static row => row.PriceSource).HasMaxLength(16);

            entity.HasIndex(static row => new { row.DeliveryId, row.LineNo }).IsUnique();

            // What a request item has received: the one question posting and v_request_items both ask.
            entity.HasIndex(static row => row.RequestItemId).HasFilter("status = 'posted'");

            entity.HasOne<DeliveryRow>().WithMany().HasForeignKey(static row => row.DeliveryId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<DeliveryDocumentRow>().WithMany().HasForeignKey(static row => row.DocumentId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<RequestItemRow>().WithMany().HasForeignKey(static row => row.RequestItemId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ResourceItemRow>().WithMany().HasForeignKey(static row => row.ResourceItemId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<SubstitutionRow>().WithMany().HasForeignKey(static row => row.SubstitutionId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DeliveryFileRow>(entity =>
        {
            entity.ToTable("delivery_files");
            entity.HasKey(static row => new { row.DeliveryId, row.FileId });

            entity.HasOne<DeliveryRow>().WithMany().HasForeignKey(static row => row.DeliveryId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<FileRow>().WithMany().HasForeignKey(static row => row.FileId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SubstitutionRow>(entity =>
        {
            entity.ToTable("substitutions");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.SupplierNormalized).HasMaxLength(200);
            entity.Property(static row => row.OrderedNameNormalized).HasMaxLength(ResourceSheet.MaximumNameLength);
            entity.Property(static row => row.DeliveredNameNormalized).HasMaxLength(ResourceSheet.MaximumNameLength);
            entity.Property(static row => row.CreatedAt).HasDefaultValueSql("now()");

            // One analogue per (ordered, delivered, supplier, object); nulls mean "any", so `nulls not distinct`.
            entity.HasIndex(static row => new { row.OrderedNameNormalized, row.DeliveredNameNormalized, row.SupplierNormalized, row.ObjectId })
                .IsUnique()
                .AreNullsDistinct(false);
            entity.HasIndex(static row => row.DeliveredNameNormalized);

            entity.HasOne<ConstructionObject>().WithMany().HasForeignKey(static row => row.ObjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ResourceItemRow>().WithMany().HasForeignKey(static row => row.OrderedResourceItemId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.ConfirmedByForeman).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.ConfirmedByOffice).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<MatchDictionaryRow>(entity =>
        {
            entity.ToTable("match_dictionary");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.DocTextNormalized).HasMaxLength(ResourceSheet.MaximumNameLength);
            entity.Property(static row => row.SupplierNormalized).HasMaxLength(200);
            entity.Property(static row => row.ResourceItemPosNo).HasMaxLength(32);
            entity.Property(static row => row.TargetName).HasMaxLength(ResourceSheet.MaximumNameLength);
            entity.Property(static row => row.Source).HasMaxLength(32);
            entity.Property(static row => row.CreatedAt).HasDefaultValueSql("now()");

            entity.HasIndex(static row => new { row.DocTextNormalized, row.SupplierNormalized, row.ObjectId })
                .IsUnique()
                .AreNullsDistinct(false);

            entity.HasOne<ConstructionObject>().WithMany().HasForeignKey(static row => row.ObjectId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<QuestionRow>(entity =>
        {
            entity.ToTable("questions");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.Kind).HasMaxLength(32);
            entity.Property(static row => row.Question).HasMaxLength(500);
            entity.Property(static row => row.Options).HasColumnType("jsonb");
            entity.Property(static row => row.Answer).HasColumnType("jsonb");
            entity.Property(static row => row.Status).HasMaxLength(16);
            entity.Property(static row => row.AskedAt).HasDefaultValueSql("now()");

            entity.HasIndex(static row => new { row.ObjectId, row.Status });
            entity.HasIndex(static row => row.DeliveryItemId);

            entity.HasOne<DeliveryItemRow>().WithMany().HasForeignKey(static row => row.DeliveryItemId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ConstructionObject>().WithMany().HasForeignKey(static row => row.ObjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.ResolvedBy).OnDelete(DeleteBehavior.Restrict);
        });

        // Acts of completed work (plan/15 §13): what takes material off a site. An act's number uploaded again is a
        // new row that supersedes the earlier one — the report reads what nothing has superseded.
        modelBuilder.Entity<ActRow>(entity =>
        {
            entity.ToTable("acts");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.ActNo).HasMaxLength(64);
            entity.Property(static row => row.UploadedAt).HasDefaultValueSql("now()");

            entity.HasIndex(static row => new { row.ObjectId, row.ActDate });
            entity.HasIndex(static row => new { row.ObjectId, row.ActNo })
                .HasFilter("superseded_at IS NULL");

            entity.HasOne<ConstructionObject>().WithMany().HasForeignKey(static row => row.ObjectId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<User>().WithMany().HasForeignKey(static row => row.UploadedBy).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<FileRow>().WithMany().HasForeignKey(static row => row.SourceFileId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ActRow>().WithMany().HasForeignKey(static row => row.SupersededBy).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ActItemRow>(entity =>
        {
            entity.ToTable("act_items");
            entity.HasKey(static row => row.Id);
            entity.Property(static row => row.PosNo).HasMaxLength(32);
            entity.Property(static row => row.Name).HasMaxLength(ResourceSheet.MaximumNameLength);
            entity.Property(static row => row.Unit).HasMaxLength(32);
            entity.Property(static row => row.Qty).HasPrecision(18, 3);

            entity.HasIndex(static row => new { row.ActId, row.PosNo }).IsUnique();
            entity.HasIndex(static row => new { row.ObjectId, row.PosNo });

            entity.HasOne<ActRow>().WithMany().HasForeignKey(static row => row.ActId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ConstructionObject>().WithMany().HasForeignKey(static row => row.ObjectId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
