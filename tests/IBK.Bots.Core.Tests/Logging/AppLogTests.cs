using System.Diagnostics;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Data;
using IBK.Bots.Core.Data.Logging;
using IBK.Bots.Core.Data.Migrations;
using IBK.Bots.Core.Incidents;
using IBK.Bots.Core.Logging;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace IBK.Bots.Core.Tests.Logging;

/// <summary>
/// The log table and its sink against a real PostgreSQL (plan/06 §7): a burst is stored quickly and without touching
/// the caller's latency (A01), a database that goes away costs a gap and not an exception (A02), and the partitions
/// are created ahead and dropped by age (A05).
/// </summary>
public sealed class AppLogTests
{
    /// <summary>A01: the acceptance criterion — ten thousand events stored within three seconds.</summary>
    private static readonly TimeSpan BurstBudget = TimeSpan.FromSeconds(3);

    [DatabaseFact]
    public async Task ABurstOfTenThousandEventsIsStoredWithinTheBudgetAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(ABurstOfTenThousandEventsIsStoredWithinTheBudgetAsync));
        await using PostgresBatchSink sink = new(harness.Services);
        using Logger logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();

        // What the handler pays: only the hand-over into the channel.
        Stopwatch handing = Stopwatch.StartNew();
        for (int i = 0; i < PostgresBatchSink.Capacity; i++)
        {
            logger.Information("burst {Index} {module_code}", i, "core");
        }

        handing.Stop();

        Stopwatch storing = Stopwatch.StartNew();
        Assert.True(await sink.WaitForIdleAsync(TimeSpan.FromSeconds(30)), "the sink never caught up");
        storing.Stop();

        Assert.True(handing.Elapsed < TimeSpan.FromSeconds(1), $"handing over {PostgresBatchSink.Capacity} events took {handing.ElapsedMilliseconds} ms");
        Assert.True(storing.Elapsed < BurstBudget, $"storing them took {storing.ElapsedMilliseconds} ms, the budget is {BurstBudget.TotalSeconds:F0} s");
        Assert.Equal(0, sink.Dropped);
        Assert.Equal(PostgresBatchSink.Capacity, await CountAsync(harness));
    }

    /// <summary>A02: while the database is unreachable the events wait; nothing is thrown at whoever logged.</summary>
    [DatabaseFact]
    public async Task EventsSurviveAnOutageAndAreWrittenWhenItEndsAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(EventsSurviveAnOutageAndAreWrittenWhenItEndsAsync));
        // The outage is simulated where it hurts: the writer refuses, exactly as a closed connection would.
        FailingWriter failing = new(harness.Logs);
        await using PostgresBatchSink sink = new(new WriterOverride(harness.Services, failing));
        using Logger logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();

        for (int i = 0; i < 50; i++)
        {
            logger.Warning("while the database is down {Index}", i);
        }

        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.True(sink.InOutage, "the sink did not notice the outage");
        Assert.Equal(0, await CountAsync(harness));

        failing.Healthy = true;
        Assert.True(await sink.WaitForIdleAsync(TimeSpan.FromSeconds(30)), "the sink never recovered");
        Assert.Equal(50, await CountAsync(harness));
    }

    /// <summary>A05: a week of partitions exists in advance, and the retention job drops a day that aged out.</summary>
    [DatabaseFact]
    public async Task PartitionsAreKeptAheadAndDroppedByAgeAsync()
    {
        ControllableClock clock = new();
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(PartitionsAreKeptAheadAndDroppedByAgeAsync), clock: clock);

        // The job runs first, as it does at every start: the test database may have been made days ago, and what
        // the job promises is a week ahead of today, not of the day the schema was created.
        await harness.Logs.EnsurePartitionsAsync(PartitionMaintenanceJob.DaysAhead, CancellationToken.None);
        IReadOnlyList<string> partitions = await harness.Logs.PartitionsAsync(CancellationToken.None);
        Assert.True(partitions.Count >= PartitionMaintenanceJob.DaysAhead + 1, string.Join(", ", partitions));
        Assert.Contains(Name(DateTime.UtcNow), partitions);
        Assert.Contains(Name(DateTime.UtcNow.AddDays(PartitionMaintenanceJob.DaysAhead)), partitions);

        // A day from before the retention window, created by hand as the maintenance job would have created it then.
        await using (NpgsqlConnection owner = await harness.OpenOwnerAsync())
        {
            await using NpgsqlCommand command = new(
                $"SELECT {CoreDbContext.SchemaName}.{AppLogSchema.EnsurePartitionsFunction}(0, @day)", owner);
            command.Parameters.AddWithValue("day", new DateOnly(2020, 1, 1));
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }

        Assert.Contains("app_log_20200101", await harness.Logs.PartitionsAsync(CancellationToken.None));

        LogRetentionJob retention = new(
            harness.Logs,
            harness.Settings,
            clock,
            harness.Services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<LogRetentionJob>>());
        await retention.RunAsync(JobContext.None, CancellationToken.None);

        IReadOnlyList<string> after = await harness.Logs.PartitionsAsync(CancellationToken.None);
        Assert.DoesNotContain("app_log_20200101", after);
        Assert.Contains(Name(DateTime.UtcNow), after);
    }

    /// <summary>
    /// A day whose rows already sit in the default partition — the process was down for longer than the week of
    /// partitions it keeps ahead, then wrote — still gets its partition, and the rows move into it. Until 2026-10-02
    /// the <c>CREATE TABLE ... PARTITION OF</c> failed on those rows (23514), the job failed at every start from then
    /// on, and every later line stayed in the default partition where retention never drops anything.
    /// </summary>
    [DatabaseFact]
    public async Task RowsThatLandedInTheDefaultPartitionMoveIntoTheirDayAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(RowsThatLandedInTheDefaultPartitionMoveIntoTheirDayAsync));
        DateOnly day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(40);
        await using NpgsqlConnection owner = await harness.OpenOwnerAsync();

        await using (NpgsqlCommand insert = new(
            $"INSERT INTO {CoreDbContext.SchemaName}.app_log (at, level, message) VALUES (@at, 2, 'written while no partition existed')", owner))
        {
            insert.Parameters.AddWithValue("at", new DateTimeOffset(day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero));
            await insert.ExecuteNonQueryAsync(CancellationToken.None);
        }

        Assert.Equal("app_log_default", await PartitionOfAsync(owner, day));

        await using (NpgsqlCommand ensure = new(
            $"SELECT {CoreDbContext.SchemaName}.{AppLogSchema.EnsurePartitionsFunction}(0, @day)", owner))
        {
            ensure.Parameters.AddWithValue("day", day);
            Assert.Equal(1, await ensure.ExecuteScalarAsync(CancellationToken.None));
        }

        Assert.Equal(Name(day.ToDateTime(TimeOnly.MinValue)), await PartitionOfAsync(owner, day));
        Assert.Contains(Name(day.ToDateTime(TimeOnly.MinValue)), await harness.Logs.PartitionsAsync(CancellationToken.None));
    }

    /// <summary>Which partition holds the rows of a day.</summary>
    private static async Task<string?> PartitionOfAsync(NpgsqlConnection owner, DateOnly day)
    {
        await using NpgsqlCommand command = new(
            $"SELECT tableoid::regclass::text FROM {CoreDbContext.SchemaName}.app_log WHERE at >= @from AND at < @to LIMIT 1", owner);
        command.Parameters.AddWithValue("from", new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        command.Parameters.AddWithValue("to", new DateTimeOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        return (await command.ExecuteScalarAsync(CancellationToken.None))?.ToString()?.Replace($"{CoreDbContext.SchemaName}.", string.Empty, StringComparison.Ordinal);
    }

    /// <summary>The columns the platform promotes are stored as columns, and everything else lands in the JSON.</summary>
    [DatabaseFact]
    public async Task ThePromotedPropertiesBecomeColumnsAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(ThePromotedPropertiesBecomeColumnsAsync));
        await using PostgresBatchSink sink = new(harness.Services);
        using Logger logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();

        Guid correlation = Guid.CreateVersion7();
        logger.Error(
            new InvalidOperationException("boom"),
            "something failed {module_code} {event_code} {correlation_id} {user_id} {object_id} {duration_ms} {Extra}",
            "expenses",
            "expenses.failed",
            correlation,
            42L,
            7L,
            123,
            "kept in json");

        Assert.True(await sink.WaitForIdleAsync(TimeSpan.FromSeconds(30)));

        IReadOnlyList<AppLogRow> rows = await harness.Logs.FindByCorrelationAsync(correlation, 10, CancellationToken.None);
        AppLogRow row = Assert.Single(rows);
        Assert.Equal("expenses", row.ModuleCode);
        Assert.Equal("expenses.failed", row.EventCode);
        Assert.Equal(42, row.UserId);
        Assert.Equal(7, row.ObjectId);
        Assert.Equal(123, row.DurationMs);
        Assert.Equal((int)LogEventLevel.Error, row.Level);
        Assert.Contains("boom", row.Exception!, StringComparison.Ordinal);
        Assert.Contains("kept in json", row.Properties!, StringComparison.Ordinal);
    }

    /// <summary>A log line is a sentence: anything longer is cut before it reaches a column.</summary>
    [DatabaseFact]
    public async Task AnEnormousMessageIsCutInsteadOfRefusedAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(AnEnormousMessageIsCutInsteadOfRefusedAsync));
        await using PostgresBatchSink sink = new(harness.Services);
        using Logger logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();

        logger.Information("{Long}", new string('x', AppLogRow.MessageLength * 3));

        Assert.True(await sink.WaitForIdleAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal(1, await CountAsync(harness));
    }

    private static string Name(DateTime day) => "app_log_" + day.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<int> CountAsync(MasterDataHarness harness) =>
        await harness.Logs.CountAsync(DateTimeOffset.UtcNow.AddHours(-1), 0, CancellationToken.None);

    /// <summary>A writer that can be told to fail, so an outage needs no real database to be taken away.</summary>
    private sealed class FailingWriter(IAppLogWriter inner) : IAppLogWriter
    {
        public bool Healthy { get; set; }

        public Task<int> WriteAsync(IReadOnlyList<AppLogRow> rows, CancellationToken cancellationToken) =>
            Healthy
                ? inner.WriteAsync(rows, cancellationToken)
                : throw new NpgsqlException("the database is not listening");
    }

    /// <summary>Hands the sink a different writer while leaving the rest of the container alone.</summary>
    private sealed class WriterOverride(IServiceProvider inner, IAppLogWriter writer) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(IAppLogWriter) ? writer : inner.GetService(serviceType);
    }
}
