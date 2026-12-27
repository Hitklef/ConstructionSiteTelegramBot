namespace IBK.Bots.Host;

/// <summary>
/// How the host is built: command-line arguments plus optional in-memory configuration
/// that wins over every file and environment variable (tests, <c>--check-startup</c>).
/// </summary>
/// <param name="Args">Command-line arguments as received by <c>Main</c>.</param>
internal sealed record HostApplicationOptions(IReadOnlyList<string> Args)
{
    /// <summary>Configuration keys applied last (highest precedence), e.g. <c>Storage:DataDirectory</c>.</summary>
    public IReadOnlyDictionary<string, string?> ConfigurationOverrides { get; init; } =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Runs after every registration of the composition root — tests replace a service (e.g. the Telegram gateway) here.</summary>
    public Action<IServiceCollection>? ConfigureServices { get; init; }
}
