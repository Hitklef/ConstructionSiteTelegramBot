using IBK.Bots.Core.Abstractions.Incidents;

namespace IBK.Bots.Host.Endpoints;

/// <summary>
/// <c>/metrics</c> (plan/06 §4): what people waited for today, from the in-memory rings of
/// <see cref="IOperationTimer"/>. Internal only — like <c>/healthz</c> and <c>/readyz</c> it is never published
/// before part 20, and it carries no personal data: operation names, counts and milliseconds.
/// </summary>
internal static class MetricsEndpoint
{
    public const string Path = "/metrics";

    public static IEndpointRouteBuilder MapMetricsEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Path, static (IOperationTimer timer) => TypedResults.Ok(new MetricsReport(
            DateTimeOffset.UtcNow,
            [.. timer.Snapshot().Select(static operation => new OperationMetric(
                operation.Operation,
                operation.Count,
                operation.AverageMs,
                operation.P95Ms,
                operation.MaxMs))])));

        return endpoints;
    }
}

/// <summary>Body of <c>/metrics</c>.</summary>
/// <param name="At">When the snapshot was taken.</param>
/// <param name="Operations">One entry per measured operation, slowest p95 first.</param>
internal sealed record MetricsReport(DateTimeOffset At, IReadOnlyList<OperationMetric> Operations);

/// <param name="Operation">Dotted operation name.</param>
/// <param name="Count">How many measurements the ring holds.</param>
/// <param name="AverageMs">Mean duration.</param>
/// <param name="P95Ms">95th percentile.</param>
/// <param name="MaxMs">Worst measurement in the ring.</param>
internal sealed record OperationMetric(string Operation, int Count, double AverageMs, double P95Ms, double MaxMs);
