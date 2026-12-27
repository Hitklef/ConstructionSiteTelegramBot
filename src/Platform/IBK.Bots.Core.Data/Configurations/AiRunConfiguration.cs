using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IBK.Bots.Core.Data.Configurations;

/// <summary>
/// <c>core.ai_runs</c> (DB_SCHEMA §1.7). Two questions are asked of it: "how much has this module spent this
/// month?" before every call, and "what happened to this submission?" from a module's screen — hence the two
/// indexes. Appended to, summed, never deleted.
/// </summary>
internal sealed class AiRunConfiguration : IEntityTypeConfiguration<AiRunRow>
{
    public void Configure(EntityTypeBuilder<AiRunRow> builder)
    {
        builder.ToTable("ai_runs");
        builder.HasKey(run => run.Id);
        builder.Property(run => run.At).HasDefaultValueSql("now()");
        builder.Property(run => run.ModuleCode).HasMaxLength(32);
        builder.Property(run => run.TaskCode).HasMaxLength(64);
        builder.Property(run => run.Runtime).HasMaxLength(32);
        builder.Property(run => run.Model).HasMaxLength(64);
        builder.Property(run => run.CostUsd).HasColumnType("numeric(10,4)");
        builder.Property(run => run.Outcome).HasMaxLength(32);
        builder.Property(run => run.Error).HasMaxLength(2000);
        builder.Property(run => run.SubjectType).HasMaxLength(64);

        builder.HasIndex(run => new { run.ModuleCode, run.At });
        builder.HasIndex(run => new { run.SubjectType, run.SubjectId });

        builder.HasOne<RegisteredModule>().WithMany().HasForeignKey(run => run.ModuleCode)
            .HasPrincipalKey(module => module.Code).OnDelete(DeleteBehavior.Restrict);
    }
}
