using IBK.Bots.Core.Abstractions;
using Microsoft.AspNetCore.Http.HttpResults;

namespace IBK.Bots.Host.Endpoints;

/// <summary>Process-state endpoints (ARCHITECTURE §11). Never exposed publicly before part 20.</summary>
internal static class HealthEndpoints
{
    public const string HealthPath = "/healthz";
    public const string ReadyPath = "/readyz";

    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // /healthz: the process is alive and Kestrel answers — nothing else is checked here.
        endpoints.MapGet(HealthPath, static Ok<HealthStatus> () => TypedResults.Ok(HealthStatus.Ok));

        // /readyz: 200 only while the readiness gate is open (after the start sequence, until shutdown begins)
        // and every readiness probe is healthy (migrations done, the database answers — part 04; bots polling — part 07).
        endpoints.MapGet(ReadyPath, static async Task<Results<Ok<ReadinessStatus>, JsonHttpResult<ReadinessStatus>>> (
            IReadinessGate gate,
            IEnumerable<IReadinessProbe> probes,
            CancellationToken cancellationToken) =>
        {
            string? reason = gate.IsReady ? await FirstFailureAsync(probes, cancellationToken) : gate.NotReadyReason ?? "not ready";
            return reason is null
                ? TypedResults.Ok(ReadinessStatus.Ready)
                : TypedResults.Json(ReadinessStatus.NotReady(reason), statusCode: StatusCodes.Status503ServiceUnavailable);
        });

        return endpoints;
    }

    /// <summary>The first probe that reports a problem, as "&lt;name&gt;: &lt;reason&gt;"; <see langword="null"/> when all are healthy.</summary>
    private static async Task<string?> FirstFailureAsync(IEnumerable<IReadinessProbe> probes, CancellationToken cancellationToken)
    {
        foreach (IReadinessProbe probe in probes)
        {
            if (await probe.CheckAsync(cancellationToken) is { } failure)
            {
                return $"{probe.Name}: {failure}";
            }
        }

        return null;
    }
}

/// <summary>Body of <c>/healthz</c>.</summary>
/// <param name="Status">"ok" while the process is alive.</param>
internal sealed record HealthStatus(string Status)
{
    public static HealthStatus Ok { get; } = new("ok");
}

/// <summary>Body of <c>/readyz</c>.</summary>
/// <param name="Status">"ready" or "not_ready".</param>
/// <param name="Reason">Why the process is not ready; absent when ready.</param>
internal sealed record ReadinessStatus(string Status, string? Reason)
{
    public static ReadinessStatus Ready { get; } = new("ready", null);

    public static ReadinessStatus NotReady(string? reason) => new("not_ready", reason ?? "unknown");
}
