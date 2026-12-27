using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Data.Entities;
using IBK.Bots.Core.Data.Jobs;
using IBK.Bots.Core.Jobs;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.Tests.Jobs;

/// <summary>
/// What the scheduler promises (plan/10 §4, A01-A04, A06). Every one of these is about the part a handler does not
/// have to think about: when it runs, what happens when it throws, and what two containers do to one queue.
/// </summary>
public sealed class SchedulerTests
{
    /// <summary>A01: a job due now runs on the next pass; a job due later does not run before it is due.</summary>
    [DatabaseFact]
    public async Task AJobRunsWhenItIsDueAndNotBeforeAsync()
    {
        ControllableClock clock = new(new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero));
        TestJob job = new(TestJob.Counting);
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AJobRunsWhenItIsDueAndNotBeforeAsync), clock: clock, jobs: [job]);

        await harness.Jobs.EnqueueAsync(new NewJob(TestJob.Counting, DueAt: clock.UtcNow.AddMinutes(10)));
        await harness.Scheduler.RunDueAsync(CancellationToken.None);
        Assert.Equal(0, job.Runs);

        clock.Advance(TimeSpan.FromMinutes(11));
        await harness.Scheduler.RunDueAsync(CancellationToken.None);
        Assert.Equal(1, job.Runs);

        // And it is finished, not left claimed: a done job is not claimed again on the next pass.
        await harness.Scheduler.RunDueAsync(CancellationToken.None);
        Assert.Equal(1, job.Runs);
        Assert.Equal(1, await harness.JobStore.CountAsync(JobStatuses.Done, CancellationToken.None));
    }

    /// <summary>A01: enqueuing something due now wakes the worker rather than letting it sleep out its tick.</summary>
    [DatabaseFact]
    public async Task EnqueuingSomethingDueNowWakesTheWorkerAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(EnqueuingSomethingDueNowWakesTheWorkerAsync), jobs: [new TestJob(TestJob.Counting)]);

        // Nothing has set it, so a wait of its own would run the full second.
        Task waiting = harness.Recurring.Signal.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        await harness.Jobs.EnqueueAsync(new NewJob(TestJob.Counting));

        await waiting.WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None);
        Assert.True(waiting.IsCompletedSuccessfully);
    }

    /// <summary>A01: the payload and the attempt number reach the handler; the correlation id survives the queue.</summary>
    [DatabaseFact]
    public async Task AJobIsGivenWhatItWasEnqueuedWithAsync()
    {
        TestJob job = new(TestJob.Counting);
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AJobIsGivenWhatItWasEnqueuedWithAsync), jobs: [job]);

        Guid correlation = Guid.NewGuid();
        await harness.Jobs.EnqueueAsync(new NewJob(TestJob.Counting, """{"objectId":7}""", CorrelationId: correlation));
        await harness.Scheduler.RunDueAsync(CancellationToken.None);

        JobContext context = Assert.Single(job.Contexts);
        Assert.Equal("""{"objectId": 7}""", context.Payload);
        Assert.Equal(correlation, context.CorrelationId);
        Assert.Equal(1, context.Attempt);
    }

    /// <summary>A02: 1, 5 then 30 minutes, five attempts, and then one incident and <c>error</c>.</summary>
    [DatabaseFact]
    public async Task AFailingJobIsRetriedThenGivenUpOnAsync()
    {
        ControllableClock clock = new(new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero));
        TestJob job = TestJob.ThatFails();
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AFailingJobIsRetriedThenGivenUpOnAsync), clock: clock, jobs: [job]);

        await harness.Jobs.EnqueueAsync(new NewJob(TestJob.Failing));

        // Attempt 1 fails: due again in a minute, and not a second earlier.
        await harness.Scheduler.RunDueAsync(CancellationToken.None);
        Assert.Equal(1, job.Runs);
        clock.Advance(TimeSpan.FromSeconds(50));
        await harness.Scheduler.RunDueAsync(CancellationToken.None);
        Assert.Equal(1, job.Runs);

        // 1 → 5 → 30 → 30: the backoff a person can predict without reading the code.
        foreach (TimeSpan wait in (TimeSpan[])[TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(30)])
        {
            clock.Advance(wait);
            await harness.Scheduler.RunDueAsync(CancellationToken.None);
        }

        Assert.Equal(JobRetries.MaximumAttempts, job.Runs);
        Assert.Equal(1, await harness.JobStore.CountAsync(JobStatuses.Error, CancellationToken.None));

        // One incident, not five: the retries are the platform's business and only the giving up is anybody else's.
        Assert.Equal(
            [CoreEvents.JobFailed],
            harness.Monitoring.Messages.Select(static message => message.Definition.Code).Where(static code => code == CoreEvents.JobFailed));

        // And every attempt is readable afterwards, which is what "it has been failing since Tuesday" needs.
        Assert.Equal(JobRetries.MaximumAttempts, await RunsAsync(harness));
    }

    /// <summary>A02: a worker killed mid-run leaves the row claimed; the stale sweep hands it back and it runs again.</summary>
    [DatabaseFact]
    public async Task AJobLeftClaimedByADeadWorkerComesBackAsync()
    {
        ControllableClock clock = new(new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero));
        TestJob job = new(TestJob.Counting);
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AJobLeftClaimedByADeadWorkerComesBackAsync), clock: clock, jobs: [job]);

        await harness.Jobs.EnqueueAsync(new NewJob(TestJob.Counting));

        // A worker that took it and never came back.
        IReadOnlyList<ClaimedJob> claimed = await harness.JobStore.ClaimAsync("worker-that-died", 10, clock.UtcNow, CancellationToken.None);
        Assert.Single(claimed);

        await harness.Scheduler.RunDueAsync(CancellationToken.None);
        Assert.Equal(0, job.Runs);

        clock.Advance(SchedulerWorker.StaleAfter + TimeSpan.FromMinutes(1));
        Assert.Equal(1, await harness.JobStore.ReleaseStaleAsync(clock.UtcNow - SchedulerWorker.StaleAfter, clock.UtcNow, CancellationToken.None));
        await harness.Scheduler.RunDueAsync(CancellationToken.None);
        Assert.Equal(1, job.Runs);
    }

    /// <summary>A04: two workers on one database; the claim is the database's decision, so nothing runs twice.</summary>
    [DatabaseFact]
    public async Task TwoWorkersNeverRunOneJobAsync()
    {
        ControllableClock clock = new(new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero));
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(TwoWorkersNeverRunOneJobAsync), clock: clock, jobs: [new TestJob(TestJob.Counting)]);

        for (int i = 0; i < 20; i++)
        {
            await harness.Jobs.EnqueueAsync(new NewJob(TestJob.Counting, $$"""{"i":{{i}}}"""));
        }

        Task<IReadOnlyList<ClaimedJob>> first = harness.JobStore.ClaimAsync("worker-a", 20, clock.UtcNow, CancellationToken.None);
        Task<IReadOnlyList<ClaimedJob>> second = harness.JobStore.ClaimAsync("worker-b", 20, clock.UtcNow, CancellationToken.None);
        IReadOnlyList<ClaimedJob>[] claimed = await Task.WhenAll(first, second);

        long[] ids = [.. claimed.SelectMany(static batch => batch).Select(static job => job.Id)];
        Assert.Equal(20, ids.Length);
        Assert.Equal(20, ids.Distinct().Count());
    }

    /// <summary>A03: a schedule nobody can run stops the start, and the sentence names the kind.</summary>
    [DatabaseFact]
    public async Task AJobKindNobodyHandlesFailsTheStartAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(AJobKindNobodyHandlesFailsTheStartAsync));

        // Every kind the platform declares has one, which is the case that must keep working.
        harness.Recurring.Verify();

        await using MasterDataHarness broken = await MasterDataHarness.CreateAsync(
            nameof(AJobKindNobodyHandlesFailsTheStartAsync) + "-broken",
            bot: "main",
            modules: [new SchedulingModule()]);

        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => broken.Recurring.Verify());
        Assert.Contains(SchedulingModule.UnhandledKind, failure.Message, StringComparison.Ordinal);
    }

    /// <summary>A06: the purge drops finished one-off jobs past their retention, and never a recurring row.</summary>
    [DatabaseFact]
    public async Task ThePurgeDropsFinishedJobsAndNothingElseAsync()
    {
        ControllableClock clock = new(new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero));
        TestJob job = new(TestJob.Counting);
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(ThePurgeDropsFinishedJobsAndNothingElseAsync), clock: clock, jobs: [job]);

        await harness.Recurring.RegisterAsync(CancellationToken.None);
        int recurring = await harness.JobStore.CountAsync(JobStatuses.Scheduled, CancellationToken.None);
        Assert.Equal(JobKinds.Recurring.Count, recurring);

        await harness.Jobs.EnqueueAsync(new NewJob(TestJob.Counting));
        await harness.Scheduler.RunDueAsync(CancellationToken.None);
        Assert.Equal(1, await harness.JobStore.CountAsync(JobStatuses.Done, CancellationToken.None));

        // Not yet: thirty days is the default, and this one finished today.
        JobsPurgeJob purge = harness.Services.GetServices<IJobHandler>().OfType<JobsPurgeJob>().Single();
        await purge.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Equal(1, await harness.JobStore.CountAsync(JobStatuses.Done, CancellationToken.None));

        clock.Advance(TimeSpan.FromDays(JobsPurgeJob.DefaultRetentionDays + 1));
        await purge.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Equal(0, await harness.JobStore.CountAsync(JobStatuses.Done, CancellationToken.None));

        // The schedules are still there: a recurring row is the schedule, not a finished job.
        Assert.Equal(recurring, await harness.JobStore.CountAsync(JobStatuses.Scheduled, CancellationToken.None));
    }

    /// <summary>A recurring job re-schedules itself from its cron, and its attempts start again from zero.</summary>
    [DatabaseFact]
    public async Task ARecurringJobPutsItselfBackOnItsScheduleAsync()
    {
        ControllableClock clock = new(new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero));
        TestJob job = new(TestJob.Counting);
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(ARecurringJobPutsItselfBackOnItsScheduleAsync), clock: clock, jobs: [job]);

        await harness.JobStore.UpsertRecurringAsync(
            TestJob.Counting, ModuleCodes.Core, "*/5 * * * *", null, clock.UtcNow, clock.UtcNow, CancellationToken.None);

        await harness.Scheduler.RunDueAsync(CancellationToken.None);
        Assert.Equal(1, job.Runs);

        // It is scheduled again rather than done, and not due again until its cron says so.
        Assert.Equal(1, await harness.JobStore.CountAsync(JobStatuses.Scheduled, CancellationToken.None));
        Assert.Equal(0, await harness.JobStore.CountAsync(JobStatuses.Done, CancellationToken.None));
        await harness.Scheduler.RunDueAsync(CancellationToken.None);
        Assert.Equal(1, job.Runs);

        clock.Advance(TimeSpan.FromMinutes(6));
        await harness.Scheduler.RunDueAsync(CancellationToken.None);
        Assert.Equal(2, job.Runs);
    }

    /// <summary>
    /// Part 11: a claimed batch runs with bounded parallelism, so a vision job of a minute does not hold the reminder
    /// that is due on the minute. Two jobs that each wait for the test are both running before either is released.
    /// </summary>
    [DatabaseFact]
    public async Task DueJobsRunSideBySideUpToTheParallelismSettingAsync()
    {
        SemaphoreSlim release = new(0);
        int running = 0;
        TestJob slow = new(TestJob.Counting, async (_, ct) =>
        {
            Interlocked.Increment(ref running);
            await release.WaitAsync(ct);
        });
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(DueJobsRunSideBySideUpToTheParallelismSettingAsync), jobs: [slow]);
        await harness.Jobs.EnqueueAsync(new NewJob(TestJob.Counting, DedupeKey: "one"));
        await harness.Jobs.EnqueueAsync(new NewJob(TestJob.Counting, DedupeKey: "two"));

        Task<int> pass = harness.Scheduler.RunDueAsync(CancellationToken.None);
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (Volatile.Read(ref running) < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        Assert.Equal(2, Volatile.Read(ref running)); // both started before either finished
        release.Release(2);
        Assert.Equal(2, await pass);
        Assert.Equal(2, await harness.JobStore.CountAsync(JobStatuses.Done, CancellationToken.None));
    }

    /// <summary>
    /// A dedupe key holds while the job is open and is given up when it finishes: the second ask for an open job is
    /// the same row, the second ask for a finished one is a new row. Part 21's review found the key kept for good,
    /// which folded "invite this administrator again, now that they have bound" into the row that had already run
    /// without sending anything (plan/18 §4) — for as long as the purge kept it.
    /// </summary>
    [DatabaseFact]
    public async Task ADedupeKeyHoldsWhileTheJobIsOpenAndIsFreeOnceItHasFinishedAsync()
    {
        TestJob job = new(TestJob.Counting);
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(ADedupeKeyHoldsWhileTheJobIsOpenAndIsFreeOnceItHasFinishedAsync), jobs: [job]);

        long first = await harness.Jobs.EnqueueAsync(new NewJob(TestJob.Counting, DedupeKey: "same"));
        Assert.Equal(first, await harness.Jobs.EnqueueAsync(new NewJob(TestJob.Counting, DedupeKey: "same")));
        Assert.Equal(1, await harness.Scheduler.RunDueAsync(CancellationToken.None));
        Assert.Equal(1, job.Runs);

        long second = await harness.Jobs.EnqueueAsync(new NewJob(TestJob.Counting, DedupeKey: "same"));
        Assert.NotEqual(first, second);
        Assert.Equal(1, await harness.Scheduler.RunDueAsync(CancellationToken.None));
        Assert.Equal(2, job.Runs);
        Assert.Equal(2, await harness.JobStore.CountAsync(JobStatuses.Done, CancellationToken.None));
    }

    /// <summary>
    /// The one job that must not wait for its cron: a process started on a day the log partitions ran out has
    /// nowhere to write, and 03:05 is a long time to be broken. Only the first registration — a restart never drags
    /// a schedule forward.
    /// </summary>
    [DatabaseFact]
    public async Task AJobThatBreaksSomethingByBeingLateIsDueAtOnceAsync()
    {
        ControllableClock clock = new(new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero));
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AJobThatBreaksSomethingByBeingLateIsDueAtOnceAsync), clock: clock);

        await harness.Recurring.RegisterAsync(CancellationToken.None);

        Assert.True(JobKinds.Recurring.Single(static job => job.Kind == JobKinds.LogPartitions).RunAtStart);
        Assert.Equal(clock.UtcNow, await DueAtAsync(harness, JobKinds.LogPartitions));

        // Everything else waits for its schedule, which is what keeps a deployment from running the night's work.
        Assert.True(await DueAtAsync(harness, JobKinds.JobsPurge) > clock.UtcNow);

        // And the row keeps its own due time across a restart: nothing runs twice because somebody deployed.
        await harness.Scheduler.RunDueAsync(CancellationToken.None);
        DateTimeOffset after = await DueAtAsync(harness, JobKinds.LogPartitions);
        await harness.Recurring.RegisterAsync(CancellationToken.None);
        Assert.Equal(after, await DueAtAsync(harness, JobKinds.LogPartitions));
    }

    /// <summary>Its schedule survives a restart: the row is refreshed, not duplicated, however often the process starts.</summary>
    [DatabaseFact]
    public async Task ARestartRefreshesTheSchedulesRatherThanAddingThemAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(ARestartRefreshesTheSchedulesRatherThanAddingThemAsync));

        await harness.Recurring.RegisterAsync(CancellationToken.None);
        int after = await harness.JobStore.CountAsync(JobStatuses.Scheduled, CancellationToken.None);

        await harness.RestartAsync();
        await harness.Recurring.RegisterAsync(CancellationToken.None);
        Assert.Equal(after, await harness.JobStore.CountAsync(JobStatuses.Scheduled, CancellationToken.None));
    }

    private static async Task<DateTimeOffset> DueAtAsync(MasterDataHarness harness, string kind)
    {
        await using Npgsql.NpgsqlConnection connection = await harness.Services
            .GetRequiredService<Data.IDatabaseConnections>().Runtime.OpenConnectionAsync(CancellationToken.None);
        await using Npgsql.NpgsqlCommand command = new("SELECT due_at FROM core.scheduled_jobs WHERE kind = @kind", connection);
        command.Parameters.AddWithValue("kind", kind);

        // Npgsql hands a timestamptz back as a UTC DateTime here; the comparison is about the instant, not the shape.
        return new DateTimeOffset(DateTime.SpecifyKind((DateTime)(await command.ExecuteScalarAsync(CancellationToken.None))!, DateTimeKind.Utc));
    }

    private static async Task<int> RunsAsync(MasterDataHarness harness)
    {
        await using Npgsql.NpgsqlConnection connection = await harness.Services
            .GetRequiredService<Data.IDatabaseConnections>().Runtime.OpenConnectionAsync(CancellationToken.None);
        await using Npgsql.NpgsqlCommand command = new("SELECT count(*) FROM core.job_runs", connection);
        return (int)(long)(await command.ExecuteScalarAsync(CancellationToken.None))!;
    }
}
