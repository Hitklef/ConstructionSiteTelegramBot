using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IBK.Bots.Core.Data.Configurations;

internal sealed class BotConfiguration : IEntityTypeConfiguration<Bot>
{
    public void Configure(EntityTypeBuilder<Bot> builder)
    {
        builder.ToTable("bots", table => table.HasCheckConstraint("ck_bots_code", "code ~ '^[a-z][a-z0-9-]*$'"));
        builder.HasKey(bot => bot.Id);
        builder.Property(bot => bot.Code).HasMaxLength(32);
        builder.HasIndex(bot => bot.Code).IsUnique();
        builder.Property(bot => bot.Name).HasMaxLength(120);
        builder.Property(bot => bot.IsEnabled).HasDefaultValue(true);
        builder.Property(bot => bot.CreatedAt).HasDefaultValueSql("now()");
        builder.HasMany(bot => bot.Modules)
            .WithOne(link => link.Bot)
            .HasForeignKey(link => link.BotId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
