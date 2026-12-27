using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IBK.Bots.Core.Data.Configurations;

internal sealed class ConstructionObjectConfiguration : IEntityTypeConfiguration<ConstructionObject>
{
    public const int CodeLength = 16;

    public const int NameLength = 160;

    public void Configure(EntityTypeBuilder<ConstructionObject> builder)
    {
        builder.ToTable("objects", table =>
        {
            table.HasCheckConstraint("ck_objects_code", "code ~ '^[A-Z0-9][A-Z0-9_-]*$'");
            table.HasCheckConstraint("ck_objects_status", $"status IN ('{ObjectStatuses.Active}', '{ObjectStatuses.Archived}')");
            table.HasCheckConstraint("ck_objects_request_seq", "request_seq >= 0");
        });
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Code).HasMaxLength(CodeLength);
        builder.HasIndex(item => item.Code).IsUnique();
        builder.Property(item => item.Name).HasMaxLength(NameLength);
        builder.HasIndex(item => item.Name);
        builder.Property(item => item.Status).HasMaxLength(16).HasDefaultValue(ObjectStatuses.Active);
        builder.Property(item => item.DriveFolderId).HasMaxLength(128);
        builder.Property(item => item.State).HasColumnType("jsonb");
        builder.Property(item => item.RequestSeq).HasDefaultValue(0);
        builder.Property(item => item.CreatedAt).HasDefaultValueSql("now()");
        builder.HasOne<User>().WithMany().HasForeignKey(item => item.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(item => item.ArchivedBy).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class UserObjectConfiguration : IEntityTypeConfiguration<UserObject>
{
    public void Configure(EntityTypeBuilder<UserObject> builder)
    {
        builder.ToTable("user_objects");
        builder.HasKey(link => new { link.UserId, link.ObjectId });
        builder.Property(link => link.AssignedAt).HasDefaultValueSql("now()");
        builder.HasOne(link => link.User).WithMany(user => user.Objects).HasForeignKey(link => link.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(link => link.ConstructionObject).WithMany(item => item.Foremen).HasForeignKey(link => link.ObjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(link => link.AssignedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(link => link.ObjectId);
    }
}
