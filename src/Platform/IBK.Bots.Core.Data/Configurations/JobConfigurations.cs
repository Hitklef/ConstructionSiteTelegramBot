using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IBK.Bots.Core.Data.Configurations;

/// <summary>
/// <c>core.scheduled_jobs</c> (DB_SCHEMA §1.6): the queue is read by exactly one question a second — "what is due?" —
/// so that question gets the index, and the dedup key gets the uniqueness that makes enqueuing idempotent.
/// </summary>
internal sealed class ScheduledJobConfiguration : IEntityTypeConfiguration<ScheduledJob>
{
    public void Configure(EntityTypeBuilder<ScheduledJob> builder)
    {
        builder.ToTable("scheduled_jobs");
        builder.HasKey(job => job.Id);
        builder.Property(job => job.ModuleCode).HasMaxLength(32);
        builder.Property(job => job.Kind).HasMaxLength(64);
        builder.Property(job => job.Payload).HasColumnType("jsonb");
        builder.Property(job => job.Cron).HasMaxLength(64);
        builder.Property(job => job.Status).HasMaxLength(16);
        builder.Property(job => job.MaxAttempts).HasDefaultValue(5);
        builder.Property(job => job.LockedBy).HasMaxLength(64);
        builder.Property(job => job.LastError).HasMaxLength(500);
        builder.Property(job => job.DedupeKey).HasMaxLength(200);
        builder.Property(job => job.CreatedAt).HasDefaultValueSql("now()");

        // The worker's one question; everything else about this table is read by people, not by the loop.
        builder.HasIndex(job => new { job.Status, job.DueAt });
        builder.HasIndex(job => job.DedupeKey).IsUnique();
        builder.HasIndex(job => job.Kind);
        builder.HasOne<RegisteredModule>().WithMany().HasForeignKey(job => job.ModuleCode)
            .HasPrincipalKey(module => module.Code).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary><c>core.job_runs</c> (DB_SCHEMA §1.6): the history of one job, read newest first when somebody asks why.</summary>
internal sealed class JobRunConfiguration : IEntityTypeConfiguration<JobRun>
{
    public void Configure(EntityTypeBuilder<JobRun> builder)
    {
        builder.ToTable("job_runs");
        builder.HasKey(run => run.Id);
        builder.Property(run => run.Outcome).HasMaxLength(16);
        builder.Property(run => run.Error).HasMaxLength(500);
        builder.Property(run => run.StartedAt).HasDefaultValueSql("now()");
        builder.HasIndex(run => new { run.JobId, run.StartedAt });
        builder.HasIndex(run => run.StartedAt);
        builder.HasOne<ScheduledJob>().WithMany().HasForeignKey(run => run.JobId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary><c>core.reminder_rules</c> (DB_SCHEMA §1.6): read whole, once a minute — there are tens of them, not thousands.</summary>
internal sealed class ReminderRuleConfiguration : IEntityTypeConfiguration<ReminderRuleRow>
{
    public void Configure(EntityTypeBuilder<ReminderRuleRow> builder)
    {
        builder.ToTable("reminder_rules");
        builder.HasKey(rule => rule.Id);
        builder.Property(rule => rule.ModuleCode).HasMaxLength(32);
        builder.Property(rule => rule.Kind).HasMaxLength(64);
        builder.Property(rule => rule.ScopeType).HasMaxLength(16);
        builder.Property(rule => rule.Status).HasMaxLength(16);
        builder.Property(rule => rule.CreatedAt).HasDefaultValueSql("now()");
        builder.Property(rule => rule.UpdatedAt).HasDefaultValueSql("now()");
        builder.HasIndex(rule => new { rule.Status, rule.ModuleCode });
        builder.HasOne<RegisteredModule>().WithMany().HasForeignKey(rule => rule.ModuleCode)
            .HasPrincipalKey(module => module.Code).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>
/// <c>core.reminder_deliveries</c> (DB_SCHEMA §1.6). The unique index is the feature: it is what makes "one reminder
/// per rule per day per person" true no matter how often the evaluator runs or how many containers run it. The
/// object is folded through <c>coalesce</c> because a rule on a person has none, and in PostgreSQL two NULLs are not
/// equal — which would have let a person be reminded twice.
/// </summary>
internal sealed class ReminderDeliveryConfiguration : IEntityTypeConfiguration<ReminderDelivery>
{
    public void Configure(EntityTypeBuilder<ReminderDelivery> builder)
    {
        builder.ToTable("reminder_deliveries");
        builder.HasKey(delivery => delivery.Id);
        builder.Property(delivery => delivery.Outcome).HasMaxLength(24);
        builder.Property(delivery => delivery.SentAt).HasDefaultValueSql("now()");
        builder.HasIndex(delivery => new { delivery.RuleId, delivery.ForDate });
        builder.HasOne<ReminderRuleRow>().WithMany().HasForeignKey(delivery => delivery.RuleId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(delivery => delivery.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ConstructionObject>().WithMany().HasForeignKey(delivery => delivery.ObjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<NotificationRow>().WithMany().HasForeignKey(delivery => delivery.NotificationId).OnDelete(DeleteBehavior.Restrict);
    }
}
