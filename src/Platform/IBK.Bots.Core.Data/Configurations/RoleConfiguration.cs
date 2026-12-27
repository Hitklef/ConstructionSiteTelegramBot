using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IBK.Bots.Core.Data.Configurations;

internal sealed class RoleConfiguration : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> builder)
    {
        builder.ToTable("roles", table => table.HasCheckConstraint("ck_roles_code", "code ~ '^[a-z][a-z0-9_]*$'"));
        builder.HasKey(role => role.Code);
        builder.Property(role => role.Code).HasMaxLength(32);
        builder.Property(role => role.NameKey).HasMaxLength(120);
        builder.Property(role => role.IsSystem).HasDefaultValue(true);
        builder.Property(role => role.CreatedAt).HasDefaultValueSql("now()");
    }
}

internal sealed class UserRoleConfiguration : IEntityTypeConfiguration<UserRole>
{
    public void Configure(EntityTypeBuilder<UserRole> builder)
    {
        builder.ToTable("user_roles");
        builder.HasKey(link => new { link.UserId, link.RoleCode });
        builder.Property(link => link.RoleCode).HasMaxLength(32);
        builder.Property(link => link.GrantedAt).HasDefaultValueSql("now()");
        builder.HasOne(link => link.User).WithMany(user => user.Roles).HasForeignKey(link => link.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(link => link.Role).WithMany().HasForeignKey(link => link.RoleCode).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(link => link.GrantedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(link => link.RevokedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(link => link.RoleCode);
    }
}
