using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IBK.Bots.Core.Data.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    /// <summary>Lengths are bounds, not decoration (SECURITY §2: data written by users is bounded and typed).</summary>
    public const int FullNameLength = 120;

    public const int PhoneLength = 20;

    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users", table =>
        {
            table.HasCheckConstraint("ck_users_phone", "phone ~ '^\\+[1-9][0-9]{7,14}$'");
            // A person is found by a phone (a contact shared) or by an account (Telegram's picker): never by neither.
            table.HasCheckConstraint("ck_users_identity", "phone IS NOT NULL OR tg_user_id IS NOT NULL");
            table.HasCheckConstraint("ck_users_lang", $"lang IN ('{Languages.Ukrainian}', '{Languages.English}', '{Languages.Russian}')");
        });
        builder.HasKey(user => user.Id);
        builder.Property(user => user.FullName).HasMaxLength(FullNameLength);
        builder.Property(user => user.Phone).HasMaxLength(PhoneLength);
        // Unique where present: a person from Telegram's picker has an account and no phone (2026-10-06).
        builder.HasIndex(user => user.Phone).IsUnique().HasFilter("phone IS NOT NULL");
        builder.Property(user => user.TgUsername).HasMaxLength(64);
        builder.HasIndex(user => user.TgUserId).IsUnique().HasFilter("tg_user_id IS NOT NULL");
        builder.Property(user => user.Lang).HasMaxLength(2).HasDefaultValue(Languages.Default);
        builder.Property(user => user.IsActive).HasDefaultValue(true);
        builder.Property(user => user.AllObjects).HasDefaultValue(false);
        builder.Property(user => user.CreatedAt).HasDefaultValueSql("now()");
        builder.HasOne<User>().WithMany().HasForeignKey(user => user.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(user => user.DeactivatedBy).OnDelete(DeleteBehavior.Restrict);
    }
}
