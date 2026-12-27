using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IBK.Bots.Core.Data.Configurations;

internal sealed class SettingConfiguration : IEntityTypeConfiguration<Setting>
{
    public const int KeyLength = 80;

    public const int ValueLength = 4000;

    public void Configure(EntityTypeBuilder<Setting> builder)
    {
        builder.ToTable("settings", table =>
        {
            table.HasCheckConstraint("ck_settings_key", "key ~ '^[a-z][a-z0-9_.]*$'");
            table.HasCheckConstraint("ck_settings_value_type", ValueTypeCheck("value_type"));
        });
        builder.HasKey(setting => setting.Key);
        builder.Property(setting => setting.Key).HasMaxLength(KeyLength);
        builder.Property(setting => setting.Value).HasMaxLength(ValueLength);
        builder.Property(setting => setting.ValueType).HasMaxLength(16);
        builder.Property(setting => setting.ModuleCode).HasMaxLength(32);
        builder.Property(setting => setting.DescriptionKey).HasMaxLength(120);
        builder.Property(setting => setting.IsScoped).HasDefaultValue(false);
        builder.Property(setting => setting.CreatedAt).HasDefaultValueSql("now()");
        builder.Property(setting => setting.UpdatedAt).HasDefaultValueSql("now()");
        builder.HasOne<RegisteredModule>().WithMany().HasForeignKey(setting => setting.ModuleCode).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(setting => setting.UpdatedBy).OnDelete(DeleteBehavior.Restrict);
    }

    internal static string ValueTypeCheck(string column) =>
        $"{column} IN ({string.Join(", ", SettingValueTypes.All.Select(static type => $"'{type}'"))})";
}

internal sealed class SettingOverrideConfiguration : IEntityTypeConfiguration<SettingOverride>
{
    public void Configure(EntityTypeBuilder<SettingOverride> builder)
    {
        builder.ToTable("setting_overrides", table =>
            table.HasCheckConstraint("ck_setting_overrides_scope_type", $"scope_type IN ('{SettingScopes.ObjectScope}', '{SettingScopes.UserScope}')"));
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Key).HasMaxLength(SettingConfiguration.KeyLength);
        builder.Property(item => item.ScopeType).HasMaxLength(16);
        builder.Property(item => item.Value).HasMaxLength(SettingConfiguration.ValueLength);
        builder.Property(item => item.IsActive).HasDefaultValue(true);
        builder.Property(item => item.CreatedAt).HasDefaultValueSql("now()");
        builder.Property(item => item.UpdatedAt).HasDefaultValueSql("now()");
        builder.HasIndex(item => new { item.Key, item.ScopeType, item.ScopeId }).IsUnique();
        builder.HasOne(item => item.Setting).WithMany(setting => setting.Overrides).HasForeignKey(item => item.Key).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(item => item.UpdatedBy).OnDelete(DeleteBehavior.Restrict);
    }
}
