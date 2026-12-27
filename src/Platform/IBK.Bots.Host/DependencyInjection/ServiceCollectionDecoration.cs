namespace IBK.Bots.Host.DependencyInjection;

/// <summary>
/// Minimal decorator support for the composition root: wraps the last registration of a service without
/// naming its (possibly internal) implementation type, keeping the original lifetime.
/// </summary>
internal static class ServiceCollectionDecoration
{
    /// <summary>Replaces the last non-keyed registration of <typeparamref name="TService"/> with a decorated one.</summary>
    /// <exception cref="InvalidOperationException">No registration of <typeparamref name="TService"/> exists.</exception>
    public static IServiceCollection Decorate<TService>(this IServiceCollection services, Func<TService, IServiceProvider, TService> decorate)
        where TService : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(decorate);

        ServiceDescriptor inner = services.LastOrDefault(d => d.ServiceType == typeof(TService) && !d.IsKeyedService)
            ?? throw new InvalidOperationException($"Cannot decorate {typeof(TService).Name}: it is not registered.");

        services[services.IndexOf(inner)] = ServiceDescriptor.Describe(
            typeof(TService),
            provider => decorate((TService)Instantiate(provider, inner), provider),
            inner.Lifetime);

        return services;
    }

    private static object Instantiate(IServiceProvider provider, ServiceDescriptor descriptor) =>
        descriptor.ImplementationInstance
        ?? descriptor.ImplementationFactory?.Invoke(provider)
        ?? ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType!);
}
