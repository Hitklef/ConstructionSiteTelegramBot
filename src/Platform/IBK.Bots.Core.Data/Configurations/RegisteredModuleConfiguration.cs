using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IBK.Bots.Core.Data.Configurations;

internal sealed class RegisteredModuleConfiguration : IEntityTypeConfiguration<RegisteredModule>
{
    public void Configure(EntityTypeBuilder<RegisteredModule> builder)
    {
        builder.ToTable("modules", table => table.HasCheckConstraint("ck_modules_code", "code ~ '^[a-z][a-z0-9-]*$'"));
        builder.HasKey(module => module.Code);
        builder.Property(module => module.Code).HasMaxLength(32);
        builder.Property(module => module.NameKey).HasMaxLength(120);
        builder.Property(module => module.IsEnabled).HasDefaultValue(true);
        builder.Property(module => module.IsHidden).HasDefaultValue(false);
        builder.Property(module => module.CreatedAt).HasDefaultValueSql("now()");
    }
}
