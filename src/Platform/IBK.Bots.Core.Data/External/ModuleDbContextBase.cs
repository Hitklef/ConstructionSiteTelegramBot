using IBK.Bots.Core.Data.Conventions;
using IBK.Bots.Core.Data.Startup;
using Microsoft.EntityFrameworkCore;

namespace IBK.Bots.Core.Data.External;

/// <summary>
/// What a module's <c>DbContext</c> inherits so that its schema looks like every other schema in this database
/// (plan/09 §4): snake_case names, the module's own schema as the default, its own <c>__ef_migrations</c> table, and
/// the <c>core</c> tables it is allowed to point at already mapped as external.
/// <para>
/// A module still says three things for itself — its <c>Order</c> (10 and up, so core migrates first and its tables
/// exist to be referenced), its <c>Schema</c> (the module code) and its <c>DeletableTables</c> — and adds its own
/// entity configurations in <see cref="OnModuleCreating"/>. Everything else is the same everywhere, which is the
/// point: a person reading a module's schema should not have to learn a new set of conventions first.
/// </para>
/// </summary>
public abstract class ModuleDbContextBase(DbContextOptions options) : DbContext(options)
{
    /// <summary>The first migration order a module may take; core is 0 and must be applied before any module's.</summary>
    public const int FirstModuleOrder = 10;

    /// <summary>The schema this context owns — the module's code.</summary>
    protected abstract string ModuleSchema { get; }

    protected sealed override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Conventions.Add(static _ => new SnakeCaseNamingConvention());
    }

    protected sealed override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.HasDefaultSchema(ModuleSchema);
        CoreExternalEntities.Map(modelBuilder);
        OnModuleCreating(modelBuilder);
    }

    /// <summary>The module's own tables. The core entities are already mapped and excluded from migrations.</summary>
    protected abstract void OnModuleCreating(ModelBuilder modelBuilder);
}

/// <summary>
/// What the migrator needs to know about a module's schema, in one place so the numbers stay comparable: core is
/// <see cref="IMigratableContext"/> order 0, and every module takes a distinct order from
/// <see cref="ModuleDbContextBase.FirstModuleOrder"/> upwards in the order the modules were written.
/// </summary>
public static class ModuleMigrationOrder
{
    public const int Expenses = ModuleDbContextBase.FirstModuleOrder;

    public const int Staffing = ModuleDbContextBase.FirstModuleOrder + 1;

    public const int Materials = ModuleDbContextBase.FirstModuleOrder + 2;

    public const int Office = ModuleDbContextBase.FirstModuleOrder + 3;

    public const int Admin = ModuleDbContextBase.FirstModuleOrder + 4;
}
