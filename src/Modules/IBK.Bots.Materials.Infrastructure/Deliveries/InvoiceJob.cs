using IBK.Bots.Core.Abstractions;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Materials.Infrastructure.Deliveries;

/// <summary>
/// <c>materials.recognize_invoice</c> (plan/10 §4, plan/16 §4): one delivery note through vision, the model and the
/// matcher, behind the platform's heavy-operation gate — the same gate the expenses module queues against, so two
/// modules reading photographs at once never become four. A failure that may pass is thrown and the scheduler's
/// 1 → 5 → 30 minute policy is the retry; a document that simply cannot be read is closed by the service itself,
/// because trying again changes nothing about a photograph of a thumb.
/// </summary>
internal sealed partial class InvoiceJob(DeliveryService deliveries, IHeavyOpGate gate, ILogger<InvoiceJob> logger) : IJobHandler
{
    /// <summary>How long a job waits between two attempts to take a slot of the gate.</summary>
    public static readonly TimeSpan GateRetryDelay = TimeSpan.FromSeconds(2);

    public string Kind => MaterialsJobs.RecognizeInvoice;

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (DeliveryService.ReadPayload(context.Payload) is not { } deliveryId)
        {
            LogBadPayload(logger, context.JobId);
            return;
        }

        using IDisposable slot = await SlotAsync(cancellationToken);
        await deliveries.ProcessAsync(deliveryId, context.Attempt, cancellationToken);
    }

    /// <summary>The platform's own background work takes a slot like everybody else and has no per-person cap.</summary>
    private async Task<IDisposable> SlotAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            if (await gate.TryAcquireAsync(ModuleCodes.Materials, HeavyOpCallers.Platform, cancellationToken) is { } slot)
            {
                return slot;
            }

            await Task.Delay(GateRetryDelay, cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {JobId} of materials.recognize_invoice carries no delivery id; nothing to do")]
    private static partial void LogBadPayload(ILogger logger, long jobId);
}
