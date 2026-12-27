using IBK.Bots.Core.Abstractions.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Core.Configuration;

/// <summary>
/// Binds and validates every platform section (plan/03 §4, ARCHITECTURE §4). All validation runs at start
/// (<c>ValidateOnStart</c>), so a missing secret stops the process with the exact key to set instead of failing at first use.
/// </summary>
public static class PlatformOptionsServiceCollectionExtensions
{
    public static IServiceCollection AddPlatformOptions(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        AddSection<StorageOptions, StorageOptionsValidator>(services, configuration, StorageOptions.SectionName);
        AddSection<DatabaseOptions, DatabaseOptionsValidator>(services, configuration, DatabaseOptions.SectionName);
        AddSection<BackupOptions, BackupOptionsValidator>(services, configuration, BackupOptions.SectionName);
        AddSection<AiOptions, AiOptionsValidator>(services, configuration, AiOptions.SectionName);
        AddSection<DriveOptions, DriveOptionsValidator>(services, configuration, DriveOptions.SectionName);
        AddSection<SeedOptions, SeedOptionsValidator>(services, configuration, SeedOptions.SectionName);
        AddSection<MiniAppOptions, MiniAppOptionsValidator>(services, configuration, MiniAppOptions.SectionName);

        // Bot instances: Bots:Defaults overlaid by Bots:Instances:<name>, one named options instance per bot.
        IReadOnlyList<string> names = BotInstances.Names(configuration);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IConfigureOptions<BotInstanceOptions>>(new BotInstanceOptionsSetup(configuration)));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<BotInstanceOptions>, BotInstanceOptionsValidator>());
        foreach (string name in names)
        {
            services.AddOptions<BotInstanceOptions>(name).ValidateOnStart();
        }

        services.TryAddSingleton<IBotInstanceCatalog>(provider =>
            new BotInstanceCatalog(names, provider.GetRequiredService<IOptionsMonitor<BotInstanceOptions>>()));

        return services;
    }

    private static void AddSection<TOptions, TValidator>(IServiceCollection services, IConfiguration configuration, string section)
        where TOptions : class
        where TValidator : class, IValidateOptions<TOptions>
    {
        services.AddOptions<TOptions>().Bind(configuration.GetSection(section)).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<TOptions>, TValidator>());
    }
}
