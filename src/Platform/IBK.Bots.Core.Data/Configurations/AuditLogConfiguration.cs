using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IBK.Bots.Core.Data.Configurations;

internal sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLogEntry>
{
    public void Configure(EntityTypeBuilder<AuditLogEntry> builder)
    {
        builder.ToTable("audit_log");
        builder.HasKey(entry => entry.Id);
        builder.Property(entry => entry.At).HasDefaultValueSql("now()");
        builder.Property(entry => entry.ActorRole).HasMaxLength(32);
        builder.Property(entry => entry.ModuleCode).HasMaxLength(32);
        builder.Property(entry => entry.Action).HasMaxLength(80);
        builder.Property(entry => entry.Entity).HasMaxLength(64);
        builder.Property(entry => entry.EntityId).HasMaxLength(64);
        builder.Property(entry => entry.Details).HasColumnType("jsonb");
        // The trail is read by actor, by entity and by the update that caused it (part 18 screens, incident lookups).
        builder.HasIndex(entry => entry.At);
        builder.HasIndex(entry => new { entry.Entity, entry.EntityId });
        builder.HasIndex(entry => entry.ActorUserId);
        builder.HasIndex(entry => entry.CorrelationId);
        builder.HasOne<User>().WithMany().HasForeignKey(entry => entry.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ConstructionObject>().WithMany().HasForeignKey(entry => entry.ObjectId).OnDelete(DeleteBehavior.Restrict);
    }
}
