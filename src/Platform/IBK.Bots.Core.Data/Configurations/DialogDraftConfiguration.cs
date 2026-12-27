using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IBK.Bots.Core.Data.Configurations;

/// <summary><c>core.dialog_drafts</c> (DB_SCHEMA §1.4): keyed by the chat, read by the sweeper by expiry.</summary>
internal sealed class DialogDraftConfiguration : IEntityTypeConfiguration<DialogDraft>
{
    public void Configure(EntityTypeBuilder<DialogDraft> builder)
    {
        builder.ToTable("dialog_drafts");
        builder.HasKey(draft => new { draft.BotId, draft.ChatId });
        builder.Property(draft => draft.ModuleCode).HasMaxLength(32);
        builder.Property(draft => draft.FlowCode).HasMaxLength(48);
        builder.Property(draft => draft.StepCode).HasMaxLength(48);
        builder.Property(draft => draft.Draft).HasColumnType("jsonb");
        builder.Property(draft => draft.Stack).HasColumnType("jsonb");
        builder.Property(draft => draft.PendingQuestion).HasColumnType("jsonb");
        builder.Property(draft => draft.StartedAt).HasDefaultValueSql("now()");
        builder.Property(draft => draft.UpdatedAt).HasDefaultValueSql("now()");
        // The sweeper asks one question a minute — "which drafts have run out?" — and this is its index.
        builder.HasIndex(draft => draft.ExpiresAt);
        builder.HasIndex(draft => draft.UserId);
        builder.HasOne<Bot>().WithMany().HasForeignKey(draft => draft.BotId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<RegisteredModule>().WithMany().HasForeignKey(draft => draft.ModuleCode)
            .HasPrincipalKey(module => module.Code).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(draft => draft.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
