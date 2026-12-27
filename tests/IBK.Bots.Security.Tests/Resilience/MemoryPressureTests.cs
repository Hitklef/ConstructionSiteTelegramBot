using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Data.Entities;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Npgsql;

namespace IBK.Bots.Security.Tests.Resilience;

/// <summary>
/// Memory pressure (SECURITY §4, plan/24 §7). A real out-of-memory in a container is the kernel's decision, not the
/// process's, so what the platform can promise is in two halves: the process handles an <see cref="OutOfMemoryException"/>
/// a handler throws like any other failure — the job is recorded as an error and retried, the worker goes on to the next
/// one, nothing else stops — and the container carries a hard memory limit with the runtime's heap limit set below
/// it, so that the runtime throws before the kernel kills (deploy/docker-compose.yml).
/// </summary>
public sealed class MemoryPressureTests
{
    [DatabaseFact]
    public async Task AJobRunningOutOfMemoryIsRecordedAsAnErrorAndTheWorkerGoesOnAsync()
    {
        // InsufficientMemoryException is the OutOfMemoryException the runtime lets code throw (CA2201); the scheduler sees the base type.
        TestJob starving = new("test.starving", (_, _) => throw new InsufficientMemoryException("Insufficient memory to continue the execution of the program."));
        TestJob counting = new(TestJob.Counting);
        ControllableClock clock = new(new DateTimeOffset(2026, 9, 18, 10, 0, 0, TimeSpan.Zero));
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AJobRunningOutOfMemoryIsRecordedAsAnErrorAndTheWorkerGoesOnAsync), clock: clock, jobs: [starving, counting]);

        long starvingId = await harness.Jobs.EnqueueAsync(new NewJob("test.starving"));
        await harness.Jobs.EnqueueAsync(new NewJob(TestJob.Counting));

        int ran = await harness.Scheduler.RunDueAsync(CancellationToken.None);

        // Both were claimed and run; the one that starved is a recorded failure with a retry, the other one is done.
        Assert.Equal(2, ran);
        Assert.Equal(1, starving.Runs);
        Assert.Equal(1, counting.Runs);
        Assert.Equal(1, await harness.JobStore.CountAsync(JobStatuses.Done, CancellationToken.None));
        (string status, string? lastError) = await JobAsync(harness, starvingId);
        Assert.Equal(JobStatuses.Scheduled, status);
        Assert.Contains("Insufficient memory", lastError, StringComparison.Ordinal);
        Assert.Equal(1, await RunsAsync(harness, starvingId, JobStatuses.Error));

        // The worker is intact: the next pass runs the next job.
        await harness.Jobs.EnqueueAsync(new NewJob(TestJob.Counting, DedupeKey: "second"));
        Assert.Equal(1, await harness.Scheduler.RunDueAsync(CancellationToken.None));
        Assert.Equal(2, counting.Runs);

        // And the starved job comes back on its backoff, like any other failure.
        clock.Advance(JobRetries.Backoff(1) + TimeSpan.FromSeconds(1));
        Assert.Equal(1, await harness.Scheduler.RunDueAsync(CancellationToken.None));
        Assert.Equal(2, starving.Runs);
    }

    [Fact]
    public void TheContainerHasAMemoryLimitAndTheRuntimeAHeapLimitBelowIt()
    {
        string compose = File.ReadAllText(Path.Combine(RepositoryRoot.Find(), "deploy", "docker-compose.yml"));

        Assert.Contains("mem_limit: 1536m", compose, StringComparison.Ordinal);
        Assert.Contains("memswap_limit: 1536m", compose, StringComparison.Ordinal);
        Assert.Contains("pids_limit: 512", compose, StringComparison.Ordinal);
        Assert.Contains("DOTNET_GCHeapHardLimitPercent: \"75\"", compose, StringComparison.Ordinal);
    }

    private static async Task<(string Status, string? LastError)> JobAsync(MasterDataHarness harness, long id)
    {
        await using NpgsqlConnection connection = await harness.OpenOwnerAsync();
        await using NpgsqlCommand command = new("SELECT status, last_error FROM core.scheduled_jobs WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), $"job {id} is not in the queue");
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1));
    }

    private static async Task<int> RunsAsync(MasterDataHarness harness, long jobId, string outcome)
    {
        await using NpgsqlConnection connection = await harness.OpenOwnerAsync();
        await using NpgsqlCommand command = new("SELECT count(*) FROM core.job_runs WHERE job_id = @job AND outcome = @outcome", connection);
        command.Parameters.AddWithValue("job", jobId);
        command.Parameters.AddWithValue("outcome", outcome);
        return (int)(long)(await command.ExecuteScalarAsync())!;
    }
}
