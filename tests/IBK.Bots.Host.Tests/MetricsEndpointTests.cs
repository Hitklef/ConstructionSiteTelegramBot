using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// <c>/metrics</c> (plan/06 §4): what people waited for, from the in-memory rings. Internal, no personal data, and
/// it answers even before anything has been measured.
/// </summary>
public sealed class MetricsEndpointTests(HostFixture host) : IClassFixture<HostFixture>
{
    [DatabaseFact]
    public async Task MetricsReportsWhatWasMeasuredAsync()
    {
        host.Services.GetRequiredService<IOperationTimer>().Record("test.operation", TimeSpan.FromMilliseconds(250));

        using HttpResponseMessage response = await host.Client.GetAsync(new Uri("/metrics", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        JsonElement operations = body.GetProperty("operations");
        Assert.Contains(
            operations.EnumerateArray(),
            operation => operation.GetProperty("operation").GetString() == "test.operation"
                && operation.GetProperty("p95Ms").GetDouble() >= 200);
    }

    [DatabaseFact]
    public async Task MetricsAnswersBeforeAnythingHasBeenMeasuredAsync()
    {
        using HttpResponseMessage response = await host.Client.GetAsync(new Uri("/metrics", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.TryGetProperty("at", out _));
        Assert.True(body.TryGetProperty("operations", out _));
    }
}
