using IBK.Bots.Ai.Vision;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Dispatch;
using Microsoft.Extensions.Logging.Abstractions;

namespace IBK.Bots.Ai.Tests.Vision;

/// <summary>
/// A04 (plan/11 §7): two vision jobs of one module run at once, the third waits for a slot — the gate's rule, proven
/// on the job handler with a pipeline that stops until the test says go.
/// </summary>
public sealed class VisionJobHandlerTests
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    [Fact]
    public async Task TwoJobsRunAtOnceAndTheThirdWaitsForASlotAsync()
    {
        using BlockingVision vision = new();
        RecordingHandler consumer = new();
        HeavyOpGate gate = new(new FixedSettings(maxHeavyOps: 2, pendingPerUser: 3));
        VisionJobHandler handler = new(vision, gate, [consumer], NullLogger<VisionJobHandler>.Instance);

        Task[] jobs =
        [
            handler.RunAsync(Context(1, telegramUserId: 100), CancellationToken.None),
            handler.RunAsync(Context(2, telegramUserId: 101), CancellationToken.None),
            handler.RunAsync(Context(3, telegramUserId: 102), CancellationToken.None),
        ];

        await vision.WaitForAsync(started: 2);
        await Task.Delay(300);
        Assert.Equal(2, vision.Started);
        Assert.Equal(2, gate.InFlight);

        vision.Release(1);
        await vision.WaitForAsync(started: 3);
        Assert.Equal(3, vision.Started);
        Assert.True(gate.InFlight <= 2);

        vision.Release(2);
        await Task.WhenAll(jobs);

        Assert.Equal(0, gate.InFlight);
        Assert.Equal(3, consumer.Handled.Count);
        Assert.Equal(3, vision.Disposed); // every result is disposed once the handler is done with it
    }

    [Fact]
    public async Task APersonWithTooManyInFlightWaitsRatherThanFailsAsync()
    {
        using BlockingVision vision = new();
        RecordingHandler consumer = new();
        HeavyOpGate gate = new(new FixedSettings(maxHeavyOps: 5, pendingPerUser: 1));
        VisionJobHandler handler = new(vision, gate, [consumer], NullLogger<VisionJobHandler>.Instance);

        Task first = handler.RunAsync(Context(1, telegramUserId: 7), CancellationToken.None);
        await vision.WaitForAsync(started: 1);
        Task second = handler.RunAsync(Context(2, telegramUserId: 7), CancellationToken.None);
        await Task.Delay(VisionJobHandler.RetryDelay + TimeSpan.FromMilliseconds(500));

        Assert.Equal(1, vision.Started); // the second is waiting its turn, not refused
        Assert.False(second.IsCompleted);

        vision.Release(1);
        await first;
        await vision.WaitForAsync(started: 2);
        vision.Release(1);
        await second;

        Assert.Equal(2, consumer.Handled.Count);
    }

    [Fact]
    public async Task AJobNamingAHandlerNobodyRegisteredFailsLoudlyAsync()
    {
        using BlockingVision vision = new();
        VisionJobHandler handler = new(vision, new HeavyOpGate(new FixedSettings(2, 3)), [], NullLogger<VisionJobHandler>.Instance);

        InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => handler.RunAsync(Context(9, 1), CancellationToken.None));

        Assert.Contains("test.results", refusal.Message, StringComparison.Ordinal);
    }

    private static JobContext Context(long jobId, long telegramUserId) =>
        new(
            jobId,
            System.Text.Json.JsonSerializer.Serialize(
                new VisionJob("test.results", DocumentProfiles.Receipt, ["/data/photos/receipt.jpg"], ModuleCodes.Expenses, telegramUserId, Payload: "submission-1"),
                Json),
            Guid.CreateVersion7());

    /// <summary>A pipeline that stops inside <c>AnalyseAsync</c> until the test releases it, counting how many got in.</summary>
    private sealed class BlockingVision : IVision, IDisposable
    {
        private readonly SemaphoreSlim _release = new(0);
        private int _started;
        private int _disposed;

        public int Started => Volatile.Read(ref _started);

        public int Disposed => Volatile.Read(ref _disposed);

        public async Task<VisionResult> AnalyseAsync(VisionRequest request, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _started);
            await _release.WaitAsync(cancellationToken);
            return new VisionResult(request.Profile, [], [], null, null, null, () => Interlocked.Increment(ref _disposed));
        }

        public Task<long> EnqueueAsync(VisionJob job, CancellationToken cancellationToken = default) => Task.FromResult(1L);

        public void Release(int count) => _release.Release(count);

        public void Dispose() => _release.Dispose();

        public async Task WaitForAsync(int started)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (Started < started)
            {
                Assert.True(DateTime.UtcNow < deadline, $"only {Started} of {started} runs started");
                await Task.Delay(20);
            }
        }
    }

    private sealed class RecordingHandler : IVisionResultHandler
    {
        public string Code => "test.results";

        public List<VisionJob> Handled { get; } = [];

        public Task HandleAsync(VisionJob job, VisionResult result, CancellationToken cancellationToken)
        {
            lock (Handled)
            {
                Handled.Add(job);
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>The two settings the gate reads, fixed for the test.</summary>
    private sealed class FixedSettings(int maxHeavyOps, int pendingPerUser) : ISettings
    {
        public T Resolve<T>(string key, long? userId = null, long? objectId = null) =>
            (T)(object)(key == HeavyOpGate.ModuleKey ? maxHeavyOps : key == HeavyOpGate.PerUserKey ? pendingPerUser : 0);

        public string? ResolveRaw(string key, long? userId = null, long? objectId = null) => Resolve<int>(key).ToString(System.Globalization.CultureInfo.InvariantCulture);

        public IReadOnlyList<SettingDescriptor> All() => [];

        public SettingDescriptor? Describe(string key) => null;
    }
}
