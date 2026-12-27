using System.Net;
using System.Net.Http.Json;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Host.Tests;

public sealed class ReadinessEndpointTests(HostFixture host) : IClassFixture<HostFixture>
{
    [DatabaseFact]
    public async Task ReadyzFollowsTheReadinessGateAsync()
    {
        IReadinessGate gate = host.Services.GetRequiredService<IReadinessGate>();

        // The start sequence opens the gate once the migrations and the grants check are done (plan/04 §5).
        (HttpStatusCode status, ReadinessBody body) = await ProbeAsync();
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("ready", body.Status);
        Assert.Null(body.Reason);

        gate.MarkNotReady("maintenance");
        (status, body) = await ProbeAsync();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("not_ready", body.Status);
        Assert.Equal("maintenance", body.Reason);

        gate.MarkReady();
        (status, _) = await ProbeAsync();
        Assert.Equal(HttpStatusCode.OK, status);
    }

    private async Task<(HttpStatusCode Status, ReadinessBody Body)> ProbeAsync()
    {
        using HttpResponseMessage response = await host.Client.GetAsync(new Uri("/readyz", UriKind.Relative));
        ReadinessBody? body = await response.Content.ReadFromJsonAsync<ReadinessBody>();
        Assert.NotNull(body);
        return (response.StatusCode, body);
    }

    private sealed record ReadinessBody(string Status, string? Reason);
}
