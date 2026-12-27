using IBK.Bots.Core.Abstractions.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.Configuration;

/// <summary>Module-side helpers for <c>Modules:&lt;Code&gt;</c> (plan/03 §4).</summary>
public static class ModuleConfiguration
{
    /// <summary>Binds <typeparamref name="TOptions"/> from <c>Modules:&lt;Code&gt;</c> and validates it on start; the module registers its own <c>IValidateOptions</c>.</summary>
    public static IServiceCollection AddModuleOptions<TOptions>(this IServiceCollection services, IConfiguration configuration, string code)
        where TOptions : ModuleOptionsBase
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);

        services.AddOptions<TOptions>()
            .Bind(configuration.GetSection(ConfigurationSections.Module(code)))
            .ValidateOnStart();
        return services;
    }
}
