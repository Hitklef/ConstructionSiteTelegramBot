using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Incidents;
using IBK.Bots.Core.Logging;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Events;

namespace IBK.Bots.Core.Tests.Logging;

/// <summary>
/// A log line that names no event of the catalogue still reaches the monitoring group (ARCHITECTURE §5), and it is
/// said at its own level. Until part 21's deployment each one borrowed core.unhandled_failure whole — red, "needs a
/// human" — so on the first evening a routine polling restart arrived as a red line beside its proper yellow one.
/// </summary>
public sealed class MonitoringSinkTests
{
    [Theory]
    [InlineData(LogEventLevel.Warning, ErrorLevel.Notice, false)]
    [InlineData(LogEventLevel.Error, ErrorLevel.Error, true)]
    [InlineData(LogEventLevel.Fatal, ErrorLevel.Critical, true)]
    public async Task AnUncataloguedLineIsSaidAtItsOwnLevelAsync(LogEventLevel level, ErrorLevel expected, bool needsHuman)
    {
        MasterDataHarness.RecordingMonitoringGroup group = new();
        await using ServiceProvider services = new ServiceCollection()
            .AddSingleton<IEventCatalog>(EventCatalog.CreateDefault())
            .AddSingleton<IMonitoringGroup>(group)
            .BuildServiceProvider();
        using (Serilog.Core.Logger logger = new LoggerConfiguration().WriteTo.Sink(new MonitoringGroupSink(services)).CreateLogger())
        {
            logger.Write(level, "{Bot}: something the catalogue has no code for", "main");
        }

        MonitoringMessage message = await FirstMessageAsync(group);
        Assert.Equal(expected, message.Definition.Level);
        Assert.Equal(needsHuman, message.Definition.NeedsHuman);
        Assert.Contains("something the catalogue has no code for", message.Text, StringComparison.Ordinal);
    }

    /// <summary>Below a warning nothing reaches the group at all.</summary>
    [Fact]
    public async Task AnInformationLineStaysOutOfTheGroupAsync()
    {
        MasterDataHarness.RecordingMonitoringGroup group = new();
        await using ServiceProvider services = new ServiceCollection()
            .AddSingleton<IEventCatalog>(EventCatalog.CreateDefault())
            .AddSingleton<IMonitoringGroup>(group)
            .BuildServiceProvider();
        using (Serilog.Core.Logger logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(new MonitoringGroupSink(services)).CreateLogger())
        {
            logger.Information("{Bot}: polling stopped; restarting in {DelaySeconds} s", "main", 1);
        }

        await Task.Delay(TimeSpan.FromMilliseconds(200));
        Assert.Empty(group.Messages);
    }

    /// <summary>The sink posts on a task of its own; the message arrives shortly after the line was written.</summary>
    private static async Task<MonitoringMessage> FirstMessageAsync(MasterDataHarness.RecordingMonitoringGroup group)
    {
        for (int attempt = 0; attempt < 100 && group.Messages.Count == 0; attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        return Assert.Single(group.Messages);
    }
}
