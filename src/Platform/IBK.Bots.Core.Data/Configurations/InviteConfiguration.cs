using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IBK.Bots.Core.Data.Configurations;

/// <summary><c>core.invites</c> (DB_SCHEMA §1.2): looked up by code on a <c>/start</c>, and by person on a card.</summary>
internal sealed class InviteConfiguration : IEntityTypeConfiguration<InviteRow>
{
    public void Configure(EntityTypeBuilder<InviteRow> builder)
    {
        builder.ToTable("invites");
        builder.HasKey(invite => invite.Id);
        builder.Property(invite => invite.Code).HasMaxLength(32).IsRequired();
        builder.Property(invite => invite.CreatedAt).HasDefaultValueSql("now()");

        // The code is the whole of the lookup on a /start, and two rows with one code would make "which person" a
        // question with two answers.
        builder.HasIndex(invite => invite.Code).IsUnique();

        // "Is there a link outstanding for this person?" — asked by every foreman card the panel draws.
        builder.HasIndex(invite => new { invite.UserId, invite.UsedAt });

        builder.HasOne(invite => invite.User).WithMany().HasForeignKey(invite => invite.UserId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(invite => invite.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
