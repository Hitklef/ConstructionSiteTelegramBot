using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Data.Conversation;
using IBK.Bots.Core.Data.Dispatch;
using IBK.Bots.Core.Data.Logging;
using IBK.Bots.Core.Data.Readiness;
using IBK.Bots.Core.Data.Seeding;
using IBK.Bots.Core.Data.Startup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace IBK.Bots.Core.Data.DependencyInjection;

/// <summary>Explicit registration of the data layer (AGENT_GUIDE §2.10); modules add their own contexts with <see cref="AddMigratableContext{TContext}"/>.</summary>
public static class CoreDataServiceCollectionExtensions
{
    /// <summary>Connections, the core context, the migrator with roles/grants/seeders, the grants verifier and the readiness probes.</summary>
    public static IServiceCollection AddCoreData(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (services.Any(static descriptor => descriptor.ServiceType == typeof(MigrationState)))
        {
            return services;
        }

        services.TryAddSingleton<IDatabaseConnections, DatabaseConnections>();
        services.AddSingleton<MigrationState>();
        // The migration state is one object seen as two services: the migrator writes it, /readyz reads it as a probe.
        services.AddSingleton<IReadinessProbe>(static provider => provider.GetRequiredService<MigrationState>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IReadinessProbe, DatabaseProbe>());
        services.TryAddSingleton<DatabaseMigrator>();
        services.TryAddSingleton<GrantsVerifier>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDataSeeder, RegistrySeeder>());
        // core.app_log is not part of the model (AppLogSchema says why): its writer, its id blocks and its
        // partition maintenance are plain Npgsql, used by the logging sinks of part 06.
        services.TryAddSingleton<AppLogStore>();
        services.TryAddSingleton<IAppLogWriter>(static provider => provider.GetRequiredService<AppLogStore>());
        services.TryAddSingleton<AppLogIds>();
        // The dedup table and the outbox are read and written row by row on the dispatcher's hot path (part 07).
        services.TryAddSingleton<UpdateStore>();
        services.TryAddSingleton<NotificationStore>();
        // The conversation's state (part 08); the engine keeps it in memory and writes through to here.
        services.TryAddSingleton<DraftRepository>();
        services.AddMigratableContext<CoreDbContext>();
        return services;
    }

    /// <summary>
    /// Registers a schema context twice: as a scoped runtime context on the application pool (<c>ibk_runtime</c>) and with the
    /// migrator, which builds it on the owner connection while migrating and seeding (plan/04 §4).
    /// </summary>
    public static IServiceCollection AddMigratableContext<TContext>(this IServiceCollection services)
        where TContext : DbContext, IMigratableContext
    {
        ArgumentNullException.ThrowIfNull(services);

        if (services.Any(static descriptor => descriptor.ImplementationInstance is MigratableContextRegistration registration && registration.ContextType == typeof(TContext)))
        {
            return services;
        }

        services.AddDbContext<TContext>(static (provider, builder) =>
            builder.ConfigureNpgsql(provider.GetRequiredService<IDatabaseConnections>().Runtime, TContext.Schema, provider.GetService<ILoggerFactory>()));

        services.AddSingleton(new MigratableContextRegistration(
            typeof(TContext),
            TContext.Order,
            TContext.Schema,
            TContext.DeletableTables,
            static (provider, dataSource) => CreateOn<TContext>(provider, dataSource),
            TContext.UnprotectedTables));
        return services;
    }

    /// <summary>A context of the given type bound to a specific data source (the owner's while migrating).</summary>
    public static TContext CreateOn<TContext>(IServiceProvider provider, NpgsqlDataSource dataSource)
        where TContext : DbContext, IMigratableContext
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(dataSource);

        DbContextOptionsBuilder<TContext> builder = new();
        builder.ConfigureNpgsql(dataSource, TContext.Schema, provider.GetService<ILoggerFactory>());
        return ActivatorUtilities.CreateInstance<TContext>(provider, builder.Options);
    }
}
