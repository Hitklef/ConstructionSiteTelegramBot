using System.Globalization;
using IBK.Bots.Core.Logging;
using Microsoft.Extensions.Primitives;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Hosting;
using Serilog.Formatting;
using Serilog.Formatting.Compact;
using Serilog.Formatting.Display;

namespace IBK.Bots.Host.Logging;

/// <summary>
/// Serilog composition root (ARCHITECTURE §5). Three sinks: the console (human text in Development, compact JSON
/// elsewhere), the database (<see cref="PostgresBatchSink"/> → <c>core.app_log</c>) and the monitoring group
/// (Warning and worse). No file sink exists any more — a file on a container's disk is a log nobody reads and nobody
/// rotates (plan/06 §7 A06). Every console line goes through <see cref="ScrubbingFormatter"/>: what the container
/// runtime collects carries no more secrets than the database does (SECURITY §4, part 24).
/// </summary>
internal static class HostLogging
{
    private const string TextTemplate = "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}";

    /// <summary>Logger used until the host is built, so that startup failures are never silent.</summary>
    public static ReloadableLogger CreateBootstrapLogger() =>
        new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Console(TextFormatter())
            .CreateBootstrapLogger();

    /// <summary>The human-readable console line, scrubbed of secrets.</summary>
    internal static ITextFormatter TextFormatter() =>
        new ScrubbingFormatter(new MessageTemplateTextFormatter(TextTemplate, CultureInfo.InvariantCulture));

    /// <summary>The configuration section that switches one module's namespace to another level.</summary>
    public const string ModulesSection = "Logging:Modules";

    /// <summary>Full configuration applied once the host services exist.</summary>
    public static void Configure(LoggerConfiguration configuration, IServiceProvider services, IHostEnvironment environment)
    {
        configuration
            .ReadFrom.Services(services)
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .Enrich.With(new CorrelationEnricher())
            .Enrich.WithProperty("Application", "IBK.Bots.Host");

        ApplyModuleLevels(configuration, services.GetService<IConfiguration>());

        if (environment.IsDevelopment())
        {
            configuration.WriteTo.Console(TextFormatter());
        }
        else
        {
            // Production console carries what `docker compose logs` has to explain: the errors, and the Host's own
            // lifecycle lines — the start summary and the reports of --check-startup and --migrate-only.
            // Those are written through the static Serilog logger and so carry no SourceContext,
            // which is what tells them apart; everything the platform logs through ILogger lives in the database.
            // Until part 21's deployment the console let errors only through, and what --migrate-only had to say could
            // not be read in Production.
            configuration.WriteTo.Logger(console => console
                .Filter.ByIncludingOnly(static logEvent => IsForTheConsole(logEvent))
                .WriteTo.Console(new ScrubbingFormatter(new RenderedCompactJsonFormatter())));
        }

        // Both sinks take the container and resolve what they need on their own background paths: this callback runs
        // while the logger is being built, and everything they would need logs through that very logger.
        configuration.WriteTo.Sink(new PostgresBatchSink(services));
        configuration.WriteTo.Sink(new MonitoringGroupSink(services));
    }

    /// <summary>
    /// <c>Logging:Modules:&lt;code&gt;=Debug</c> (plan/06 §4): one module's namespace at another level, read from the
    /// configuration and followed when it reloads — a switch each, so an administrator who edits <c>appsettings.json</c>
    /// on the server turns a module's Debug lines on without a restart. Documented since part 06 and read by nothing
    /// until 2026-10-02.
    /// </summary>
    internal static void ApplyModuleLevels(LoggerConfiguration configuration, IConfiguration? root)
    {
        if (root is null)
        {
            return;
        }

        Dictionary<string, LoggingLevelSwitch> switches = new(StringComparer.Ordinal);
        foreach (string code in ModuleNamespaces.Keys)
        {
            LoggingLevelSwitch levelSwitch = new(LevelOf(root, code) ?? LogEventLevel.Information);
            switches[code] = levelSwitch;
            configuration.MinimumLevel.Override(ModuleNamespaces[code], levelSwitch);
        }

        ChangeToken.OnChange(root.GetReloadToken, () =>
        {
            foreach ((string code, LoggingLevelSwitch levelSwitch) in switches)
            {
                levelSwitch.MinimumLevel = LevelOf(root, code) ?? LogEventLevel.Information;
            }
        });
    }

    /// <summary>The namespace each code switches; a code not here is not a module of this build.</summary>
    internal static IReadOnlyDictionary<string, string> ModuleNamespaces { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["core"] = "IBK.Bots.Core",
        ["telegram"] = "IBK.Bots.Telegram",
        ["miniapp"] = "IBK.Bots.MiniApp",
        ["ai"] = "IBK.Bots.Ai",
        ["expenses"] = "IBK.Bots.Expenses",
        ["staffing"] = "IBK.Bots.Staffing",
        ["materials"] = "IBK.Bots.Materials",
        ["office"] = "IBK.Bots.Office",
        ["admin"] = "IBK.Bots.Admin",
    };

    /// <summary>The level configured for one module, or <see langword="null"/> when none (or a word Serilog does not know).</summary>
    internal static LogEventLevel? LevelOf(IConfiguration root, string code) =>
        Enum.TryParse(root[$"{ModulesSection}:{code}"], ignoreCase: true, out LogEventLevel level) ? level : null;

    /// <summary>Whether the Production console shows this event: an error, or a line of the Host's own (no source context).</summary>
    internal static bool IsForTheConsole(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        return logEvent.Level >= LogEventLevel.Error || !logEvent.Properties.ContainsKey(Serilog.Core.Constants.SourceContextPropertyName);
    }
}
