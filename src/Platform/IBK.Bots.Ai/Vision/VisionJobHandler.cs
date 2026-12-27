using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Ai.Vision;

/// <summary>The job kinds of the AI module (plan/10 §4 lists them next to Core's).</summary>
public static class VisionJobs
{
    /// <summary>The pipeline over one document, behind the module's heavy-operation gate, handed to the module's handler.</summary>
    public const string Kind = "ai.vision";
}

/// <summary>
/// The job <c>ai.vision</c> (plan/11 §4). Between the claim and the module's handler it does one thing the module must
/// never do itself: it waits for a slot of the module's heavy-operation gate, so that two photos of one module run at
/// once and the third waits — and so that a person who already has three in flight is not served a fourth at
/// everybody else's expense. The result is disposed when the handler returns, work folder and all.
/// </summary>
internal sealed partial class VisionJobHandler(
    IVision vision,
    IHeavyOpGate gate,
    IEnumerable<IVisionResultHandler> handlers,
    ILogger<VisionJobHandler> logger) : IJobHandler
{
    /// <summary>How long a job waits between two attempts to take a slot its person is not yet allowed to have.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    private readonly Dictionary<string, IVisionResultHandler> _handlers = handlers.ToDictionary(static handler => handler.Code, StringComparer.Ordinal);

    public string Kind => VisionJobs.Kind;

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        VisionJob job = VisionPipeline.ReadJob(context.Payload)
            ?? throw new InvalidOperationException($"Vision job #{context.JobId} has no payload.");
        IVisionResultHandler handler = _handlers.GetValueOrDefault(job.Handler)
            ?? throw new InvalidOperationException($"Vision job #{context.JobId} names the handler \"{job.Handler}\", which nothing registered.");

        using IDisposable slot = await AcquireAsync(job, cancellationToken);
        using VisionResult result = await vision.AnalyseAsync(new VisionRequest(job.Profile, job.ImagePaths, job.ModuleCode), cancellationToken);
        LogHandingOver(logger, context.JobId, job.Handler, result.Summary);
        await handler.HandleAsync(job, result, cancellationToken);
    }

    /// <summary>
    /// A slot, however long it takes. The gate refuses outright when the person has too many in flight; for a job
    /// that is not a "no", it is "not yet" — the photo was accepted, so it waits its turn instead of failing.
    /// </summary>
    private async Task<IDisposable> AcquireAsync(VisionJob job, CancellationToken cancellationToken)
    {
        while (true)
        {
            if (await gate.TryAcquireAsync(job.ModuleCode, job.TelegramUserId, cancellationToken) is { } slot)
            {
                return slot;
            }

            await Task.Delay(RetryDelay, cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Vision job #{JobId} read its document ({Summary}); handing over to {Handler}")]
    private static partial void LogHandingOver(ILogger logger, long jobId, string handler, string summary);
}
