using System.Globalization;
using System.Xml.Linq;
using IBK.Bots.Core.Logging;
using IBK.Bots.Host.Logging;
using IBK.Bots.Testing;
using Microsoft.Extensions.Configuration;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Parsing;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// plan/06 §7 (A06): nothing writes a log file any more. The log lives in <c>core.app_log</c>, where it can be
/// searched, kept for half a year and dropped a day at a time — a file on a container's disk is a log nobody reads
/// and nobody rotates.
/// </summary>
public sealed class LoggingCompositionTests
{
    [Fact]
    public void NoProjectReferencesAFileSink()
    {
        string root = RepositoryRoot.Find();
        List<string> offenders = [];

        foreach (string projectFile in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories))
        {
            bool referencesFileSink = XDocument.Load(projectFile)
                .Descendants("PackageReference")
                .Select(reference => (string?)reference.Attribute("Include"))
                .Any(name => name is not null && name.Contains("Sinks.File", StringComparison.OrdinalIgnoreCase));
            if (referencesFileSink)
            {
                offenders.Add(Path.GetFileName(projectFile));
            }
        }

        Assert.Empty(offenders);
    }

    /// <summary>The central version list is the other place a file sink could come back in.</summary>
    [Fact]
    public void TheVersionListDoesNotCarryAFileSink()
    {
        string versions = File.ReadAllText(Path.Combine(RepositoryRoot.Find(), "Directory.Packages.props"));

        Assert.DoesNotContain("Sinks.File", versions, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>No source file configures a file path for logs any more (the lifted module's setup is gone).</summary>
    [Fact]
    public void NoSourceFileWritesLogsToDisk()
    {
        string root = RepositoryRoot.Find();
        List<string> offenders = [];

        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(file);
            if (text.Contains("WriteTo.File", StringComparison.Ordinal) || text.Contains("RollingInterval", StringComparison.Ordinal))
            {
                offenders.Add(Path.GetRelativePath(root, file));
            }
        }

        Assert.Empty(offenders);
    }

    /// <summary>The committed configuration no longer offers a <c>Logging:File</c> section to fill in.</summary>
    [Fact]
    public void TheCommittedSettingsHaveNoFileLoggingSection()
    {
        string root = RepositoryRoot.Find();

        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "src", "Platform", "IBK.Bots.Host"), "appsettings*.json"))
        {
            string text = File.ReadAllText(file);
            Assert.DoesNotContain("\"RetainedDays\"", text, StringComparison.Ordinal);
        }
    }

    /// <summary>SECURITY §4 (part 24): what the container runtime collects from the console is scrubbed like the database.</summary>
    [Fact]
    public void TheConsoleLineCarriesNoSecret()
    {
        const string token = "1234567890:AAH-abcdefghijklmnopqrstuvwxyz012345";
        LogEvent logEvent = new(
            DateTimeOffset.UtcNow,
            LogEventLevel.Error,
            new InvalidOperationException("getMe failed for " + token),
            new MessageTemplateParser().Parse("Telegram refused token {Token}"),
            [new LogEventProperty("Token", new ScalarValue(token))]);
        using StringWriter output = new(CultureInfo.InvariantCulture);

        HostLogging.TextFormatter().Format(logEvent, output);

        string line = output.ToString();
        Assert.DoesNotContain(token, line, StringComparison.Ordinal);
        Assert.Contains("Telegram refused token 1234" + SecretMasker.Mask, line, StringComparison.Ordinal);
        Assert.Contains("getMe failed for 1234" + SecretMasker.Mask, line, StringComparison.Ordinal);
    }

    /// <summary>
    /// The Production console (part 21's deployment): every error, and the Host's own lines — the start report and
    /// the commands' results, written through the static logger and so without a source context — and nothing else
    /// of the platform, which is in <c>core.app_log</c>.
    /// </summary>
    [Theory]
    [InlineData(LogEventLevel.Information, null, true)]
    [InlineData(LogEventLevel.Warning, null, true)]
    [InlineData(LogEventLevel.Information, "IBK.Bots.Core.Dispatch.PollingSupervisor", false)]
    [InlineData(LogEventLevel.Warning, "IBK.Bots.Core.Dispatch.PollingSupervisor", false)]
    [InlineData(LogEventLevel.Error, "IBK.Bots.Core.Dispatch.PollingSupervisor", true)]
    [InlineData(LogEventLevel.Fatal, null, true)]
    public void TheProductionConsoleCarriesErrorsAndTheHostsOwnLines(LogEventLevel level, string? sourceContext, bool shown)
    {
        List<LogEventProperty> properties = sourceContext is null ? [] : [new LogEventProperty("SourceContext", new ScalarValue(sourceContext))];
        LogEvent logEvent = new(DateTimeOffset.UtcNow, level, null, new MessageTemplateParser().Parse("a line"), properties);

        Assert.Equal(shown, HostLogging.IsForTheConsole(logEvent));
    }

    /// <summary>
    /// <c>Logging:Modules:&lt;code&gt;</c> (plan/06 §4) switches one module's namespace: Debug for expenses is Debug
    /// for <c>IBK.Bots.Expenses.*</c> and for nothing else, and an edit of the configuration is followed without a
    /// restart. Documented since part 06 and read by nothing until 2026-10-02.
    /// </summary>
    [Fact]
    public void AModulesLevelComesFromTheConfigurationAndFollowsItsReloads()
    {
        IConfigurationRoot root = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal) { ["Logging:Modules:expenses"] = "Debug" })
            .Build();
        List<LogEvent> seen = [];
        LoggerConfiguration configuration = new LoggerConfiguration().MinimumLevel.Information().WriteTo.Sink(new ListSink(seen));
        HostLogging.ApplyModuleLevels(configuration, root);
        using Logger logger = configuration.CreateLogger();

        logger.ForContext(Constants.SourceContextPropertyName, "IBK.Bots.Expenses.Flows.RecordFlow").Debug("expenses debug");
        logger.ForContext(Constants.SourceContextPropertyName, "IBK.Bots.Staffing.Flows.ReportFlow").Debug("staffing debug");
        logger.ForContext(Constants.SourceContextPropertyName, "IBK.Bots.Staffing.Flows.ReportFlow").Information("staffing info");
        Assert.Equal(["expenses debug", "staffing info"], seen.Select(static logEvent => logEvent.MessageTemplate.Text).ToArray());

        // The administrator edits the file on the server: staffing goes to Debug, expenses back to the default.
        root["Logging:Modules:staffing"] = "Debug";
        root["Logging:Modules:expenses"] = null;
        root.Reload();

        logger.ForContext(Constants.SourceContextPropertyName, "IBK.Bots.Expenses.Flows.RecordFlow").Debug("expenses debug again");
        logger.ForContext(Constants.SourceContextPropertyName, "IBK.Bots.Staffing.Flows.ReportFlow").Debug("staffing debug now");
        Assert.Equal("staffing debug now", seen[^1].MessageTemplate.Text);
        Assert.DoesNotContain(seen, static logEvent => logEvent.MessageTemplate.Text == "expenses debug again");

        // A word Serilog does not know is the default, not an exception at start.
        root["Logging:Modules:materials"] = "loud";
        Assert.Null(HostLogging.LevelOf(root, "materials"));
    }

    private sealed class ListSink(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent) => events.Add(logEvent);
    }
}
