using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IBK.Bots.Core.Data.Configurations;

internal sealed class UserModuleStateConfiguration : IEntityTypeConfiguration<UserModuleStateRow>
{
    public void Configure(EntityTypeBuilder<UserModuleStateRow> builder)
    {
        builder.ToTable("user_module_state");
        builder.HasKey(state => new { state.UserId, state.ModuleCode });
        builder.Property(state => state.ModuleCode).HasMaxLength(32);
        builder.Property(state => state.State).HasColumnType("jsonb");
        builder.Property(state => state.CreatedAt).HasDefaultValueSql("now()");
        builder.HasOne(state => state.User).WithMany().HasForeignKey(state => state.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(state => state.Module).WithMany().HasForeignKey(state => state.ModuleCode).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(state => state.LastObject).WithMany().HasForeignKey(state => state.LastObjectId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CounterConfiguration : IEntityTypeConfiguration<Counter>
{
    public void Configure(EntityTypeBuilder<Counter> builder)
    {
        builder.ToTable("counters", table => table.HasCheckConstraint("ck_counters_value", "value >= 0"));
        builder.HasKey(counter => counter.Key);
        builder.Property(counter => counter.Key).HasMaxLength(64);
        builder.Property(counter => counter.Value).HasDefaultValue(0L);
        builder.Property(counter => counter.CreatedAt).HasDefaultValueSql("now()");
    }
}
