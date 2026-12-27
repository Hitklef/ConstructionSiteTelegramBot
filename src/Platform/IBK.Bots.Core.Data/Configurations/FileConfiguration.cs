using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IBK.Bots.Core.Data.Configurations;

/// <summary>
/// <c>core.files</c> (DB_SCHEMA §1.7, plan/12). Three questions are asked of it: "was this Telegram file seen
/// before?" on every photo (the unique index answers), "which files does this thing have?" from a module's screen,
/// and "what still has to go to Drive, and what may leave the disk?" by the two jobs — hence the three indexes.
/// Rows are never deleted: a file the business once received stays known, even after both copies are gone.
/// </summary>
internal sealed class FileConfiguration : IEntityTypeConfiguration<FileRow>
{
    public void Configure(EntityTypeBuilder<FileRow> builder)
    {
        builder.ToTable("files");
        builder.HasKey(file => file.Id);
        builder.Property(file => file.ModuleCode).HasMaxLength(32);
        builder.Property(file => file.Kind).HasMaxLength(32);
        builder.Property(file => file.TgFileId).HasMaxLength(256);
        builder.Property(file => file.TgFileUniqueId).HasMaxLength(128);
        builder.Property(file => file.Mime).HasMaxLength(128);
        builder.Property(file => file.LocalPath).HasMaxLength(1024);
        builder.Property(file => file.DriveFileId).HasMaxLength(128);
        builder.Property(file => file.DriveUrl).HasMaxLength(512);
        builder.Property(file => file.UploadStatus).HasMaxLength(32);
        builder.Property(file => file.SubjectType).HasMaxLength(64);
        builder.Property(file => file.SubjectLabel).HasMaxLength(200);
        builder.Property(file => file.CreatedAt).HasDefaultValueSql("now()");

        builder.HasIndex(file => file.TgFileUniqueId).IsUnique();
        builder.HasIndex(file => new { file.SubjectType, file.SubjectId });
        builder.HasIndex(file => new { file.UploadStatus, file.CreatedAt });

        builder.HasOne<RegisteredModule>().WithMany().HasForeignKey(file => file.ModuleCode)
            .HasPrincipalKey(module => module.Code).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ConstructionObject>().WithMany().HasForeignKey(file => file.ObjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(file => file.CreatedBy).OnDelete(DeleteBehavior.Restrict);
    }
}
