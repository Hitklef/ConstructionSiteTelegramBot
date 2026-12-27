using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IBK.Bots.Core.Data.Configurations;

internal sealed class BotModuleConfiguration : IEntityTypeConfiguration<BotModule>
{
    public void Configure(EntityTypeBuilder<BotModule> builder)
    {
        builder.ToTable("bot_modules");
        builder.HasKey(link => new { link.BotId, link.ModuleCode });
        builder.Property(link => link.ModuleCode).HasMaxLength(32);
        builder.Property(link => link.CreatedAt).HasDefaultValueSql("now()");
        builder.HasOne(link => link.Module)
            .WithMany()
            .HasForeignKey(link => link.ModuleCode)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
