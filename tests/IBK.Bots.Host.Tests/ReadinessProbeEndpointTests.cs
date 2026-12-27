using System.Net;
using System.Net.Http.Json;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// <c>/readyz</c> is the gate *and* every readiness probe (ARCHITECTURE §11): migrations done and the database answering
/// in part 04, the bots polling from part 07. A failing probe names itself in the reason.
/// </summary>
public sealed class ReadinessProbeEndpointTests(ReadinessProbeEndpointTests.ProbeHostFixture host) : IClassFixture<ReadinessProbeEndpointTests.ProbeHostFixture>
{
    [DatabaseFact]
    public async Task AFailingProbeKeepsReadyzAt503WithItsReasonAsync()
    {
        host.Probe.Failure = null;
        (HttpStatusCode ready, ReadinessBody body) = await ProbeAsync();
        Assert.Equal(HttpStatusCode.OK, ready);
        Assert.Equal("ready", body.Status);

        host.Probe.Failure = "the queue is not draining";
        (HttpStatusCode blocked, ReadinessBody reason) = await ProbeAsync();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, blocked);
        Assert.Equal("not_ready", reason.Status);
        Assert.Equal("test probe: the queue is not draining", reason.Reason);

        host.Probe.Failure = null;
    }

    private async Task<(HttpStatusCode Status, ReadinessBody Body)> ProbeAsync()
    {
        using HttpResponseMessage response = await host.Client.GetAsync(new Uri("/readyz", UriKind.Relative));
        ReadinessBody? body = await response.Content.ReadFromJsonAsync<ReadinessBody>();
        Assert.NotNull(body);
        return (response.StatusCode, body);
    }

    private sealed record ReadinessBody(string Status, string? Reason);

    public sealed class ProbeHostFixture : HostFixture
    {
        public ProbeHostFixture() =>
            ConfigureServices = services => services.TryAddEnumerable(ServiceDescriptor.Singleton<IReadinessProbe>(Probe));

        public ControllableProbe Probe { get; } = new();
    }

    /// <summary>A readiness probe a test switches on and off.</summary>
    public sealed class ControllableProbe : IReadinessProbe
    {
        public string Name => "test probe";

        public string? Failure { get; set; }

        public ValueTask<string?> CheckAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Failure);
    }
}
