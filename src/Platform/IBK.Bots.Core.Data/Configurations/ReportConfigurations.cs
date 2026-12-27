using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IBK.Bots.Core.Data.Configurations;

/// <summary>
/// <c>core.reports</c> (DB_SCHEMA §1.8). Read in one order only — the menu, by module and position — and found by
/// one key, the definition's code, which is what the seeder upserts by and therefore unique.
/// </summary>
internal sealed class ReportConfiguration : IEntityTypeConfiguration<ReportDefinitionRow>
{
    public void Configure(EntityTypeBuilder<ReportDefinitionRow> builder)
    {
        builder.ToTable("reports");
        builder.HasKey(report => report.Id);
        builder.Property(report => report.ModuleCode).HasMaxLength(32);
        builder.Property(report => report.Code).HasMaxLength(64);
        builder.Property(report => report.NameKey).HasMaxLength(128);
        builder.Property(report => report.DescriptionKey).HasMaxLength(128);
        builder.Property(report => report.FunctionName).HasMaxLength(128);
        builder.Property(report => report.IsActive).HasDefaultValue(true);
        builder.Property(report => report.RowLimit).HasDefaultValue(5000);
        builder.Property(report => report.UpdatedAt).HasDefaultValueSql("now()");

        builder.HasIndex(report => report.Code).IsUnique();
        builder.HasIndex(report => new { report.ModuleCode, report.SortOrder });

        builder.HasOne<RegisteredModule>().WithMany().HasForeignKey(report => report.ModuleCode)
            .HasPrincipalKey(module => module.Code).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(report => report.Parameters).WithOne().HasForeignKey(parameter => parameter.ReportId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>
/// <c>core.report_parameters</c> (DB_SCHEMA §1.8). The unique pair is the seeder's key: a parameter is identified by
/// its code inside its report, so renaming one adds a question and drops another — which is exactly what it is.
/// </summary>
internal sealed class ReportParameterConfiguration : IEntityTypeConfiguration<ReportParameterRow>
{
    public void Configure(EntityTypeBuilder<ReportParameterRow> builder)
    {
        builder.ToTable("report_parameters");
        builder.HasKey(parameter => parameter.Id);
        builder.Property(parameter => parameter.Code).HasMaxLength(64);
        builder.Property(parameter => parameter.Type).HasMaxLength(32);
        builder.Property(parameter => parameter.DefaultRule).HasMaxLength(32);
        builder.Property(parameter => parameter.HintKey).HasMaxLength(128);
        builder.Property(parameter => parameter.DependsOn).HasMaxLength(64);
        builder.Property(parameter => parameter.Options).HasColumnType("jsonb");
        builder.Property(parameter => parameter.Required).HasDefaultValue(true);

        builder.HasIndex(parameter => new { parameter.ReportId, parameter.Code }).IsUnique();
    }
}

/// <summary>
/// <c>core.report_runs</c> (DB_SCHEMA §1.8). Two questions are asked of it: "what did this person run last?" — for
/// 🔁 — and "has anybody already rendered this?" — for the file cache; both are one index. The rows are purged with
/// their files by the maintenance job, which is why the table is deletable.
/// </summary>
internal sealed class ReportRunConfiguration : IEntityTypeConfiguration<ReportRunRow>
{
    public void Configure(EntityTypeBuilder<ReportRunRow> builder)
    {
        builder.ToTable("report_runs");
        builder.HasKey(run => run.Id);
        builder.Property(run => run.Parameters).HasColumnName("params").HasColumnType("jsonb");
        builder.Property(run => run.Status).HasMaxLength(16);
        builder.Property(run => run.Error).HasMaxLength(1000);
        builder.Property(run => run.StartedAt).HasDefaultValueSql("now()");

        builder.HasIndex(run => new { run.UserId, run.ReportId, run.StartedAt });
        builder.HasIndex(run => new { run.ReportId, run.Status, run.StartedAt });

        builder.HasOne<ReportDefinitionRow>().WithMany().HasForeignKey(run => run.ReportId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(run => run.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FileRow>().WithMany().HasForeignKey(run => run.PdfFileId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FileRow>().WithMany().HasForeignKey(run => run.XlsxFileId).OnDelete(DeleteBehavior.Restrict);
    }
}
