using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IBK.Bots.Core.Data.Configurations;

/// <summary><c>core.tg_updates</c> (DB_SCHEMA §1.4): the dedup key is the whole point, so it is the primary key.</summary>
internal sealed class TelegramUpdateConfiguration : IEntityTypeConfiguration<TelegramUpdate>
{
    public void Configure(EntityTypeBuilder<TelegramUpdate> builder)
    {
        builder.ToTable("tg_updates");
        builder.HasKey(update => new { update.BotId, update.UpdateId });
        builder.Property(update => update.ReceivedAt).HasDefaultValueSql("now()");
        builder.Property(update => update.Kind).HasMaxLength(16);
        builder.Property(update => update.ErrorCode).HasMaxLength(64);
        // The purge reads by age; the trace is read by chat (what happened to this person) and by correlation id.
        builder.HasIndex(update => update.ReceivedAt);
        builder.HasIndex(update => new { update.ChatId, update.ReceivedAt });
        builder.HasIndex(update => update.CorrelationId);
        builder.HasOne<Bot>().WithMany().HasForeignKey(update => update.BotId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary><c>core.notifications</c> (DB_SCHEMA §1.4): the outbox, read by the worker through (status, not_before).</summary>
internal sealed class NotificationConfiguration : IEntityTypeConfiguration<NotificationRow>
{
    public void Configure(EntityTypeBuilder<NotificationRow> builder)
    {
        builder.ToTable("notifications");
        builder.HasKey(notification => notification.Id);
        builder.Property(notification => notification.ModuleCode).HasMaxLength(32);
        builder.Property(notification => notification.Kind).HasMaxLength(24);
        builder.Property(notification => notification.Payload).HasColumnType("jsonb");
        builder.Property(notification => notification.DedupeKey).HasMaxLength(200);
        builder.Property(notification => notification.Status).HasMaxLength(16);
        builder.Property(notification => notification.LastError).HasMaxLength(500);
        builder.Property(notification => notification.NotBefore).HasDefaultValueSql("now()");
        builder.Property(notification => notification.CreatedAt).HasDefaultValueSql("now()");
        // Saying the same thing twice is the failure mode of every outbox; the database refuses it, not the code.
        builder.HasIndex(notification => notification.DedupeKey).IsUnique();
        builder.HasIndex(notification => new { notification.Status, notification.NotBefore });
        builder.HasIndex(notification => notification.CreatedAt);
        builder.HasOne<Bot>().WithMany().HasForeignKey(notification => notification.BotId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RegisteredModule>().WithMany().HasForeignKey(notification => notification.ModuleCode)
            .HasPrincipalKey(module => module.Code).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(notification => notification.RecipientUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
