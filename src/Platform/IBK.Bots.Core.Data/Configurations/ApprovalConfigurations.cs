using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IBK.Bots.Core.Data.Configurations;

/// <summary>
/// <c>core.approvals</c> (DB_SCHEMA §1.5). The one question this table is asked all day is "what is waiting for my
/// role?", so that is the index; the subject pair gets one too, because a module that is about to create a second
/// approval for the same record needs to find the first.
/// </summary>
internal sealed class ApprovalConfiguration : IEntityTypeConfiguration<ApprovalRow>
{
    public void Configure(EntityTypeBuilder<ApprovalRow> builder)
    {
        builder.ToTable("approvals");
        builder.HasKey(approval => approval.Id);
        builder.Property(approval => approval.ModuleCode).HasMaxLength(32);
        builder.Property(approval => approval.Kind).HasMaxLength(64);
        builder.Property(approval => approval.SubjectType).HasMaxLength(64);
        builder.Property(approval => approval.AssignedRole).HasMaxLength(32);
        builder.Property(approval => approval.Status).HasMaxLength(16);
        builder.Property(approval => approval.Decision).HasColumnType("jsonb");
        builder.Property(approval => approval.Comment).HasMaxLength(1000);
        builder.Property(approval => approval.CardMessageRefs).HasColumnType("jsonb");
        builder.Property(approval => approval.CreatedAt).HasDefaultValueSql("now()");

        builder.HasIndex(approval => new { approval.AssignedRole, approval.Status, approval.CreatedAt });
        builder.HasIndex(approval => new { approval.ModuleCode, approval.SubjectType, approval.SubjectId });

        builder.HasOne<RegisteredModule>().WithMany().HasForeignKey(approval => approval.ModuleCode)
            .HasPrincipalKey(module => module.Code).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Role>().WithMany().HasForeignKey(approval => approval.AssignedRole)
            .HasPrincipalKey(role => role.Code).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(approval => approval.RequestedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(approval => approval.AssignedUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(approval => approval.DecidedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ConstructionObject>().WithMany().HasForeignKey(approval => approval.ObjectId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>
/// <c>core.approval_events</c> (DB_SCHEMA §1.5). Read in one order only — one approval's story, oldest first — and
/// never deleted: "who approved this?" is a question that arrives months later, holding an invoice.
/// </summary>
internal sealed class ApprovalEventConfiguration : IEntityTypeConfiguration<ApprovalEventRow>
{
    public void Configure(EntityTypeBuilder<ApprovalEventRow> builder)
    {
        builder.ToTable("approval_events");
        builder.HasKey(entry => entry.Id);
        builder.Property(entry => entry.Action).HasMaxLength(32);
        builder.Property(entry => entry.Details).HasColumnType("jsonb");
        builder.Property(entry => entry.At).HasDefaultValueSql("now()");
        builder.HasIndex(entry => new { entry.ApprovalId, entry.At });
        builder.HasOne<ApprovalRow>().WithMany().HasForeignKey(entry => entry.ApprovalId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(entry => entry.ActorUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
