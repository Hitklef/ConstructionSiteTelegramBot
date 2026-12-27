using System.Net;
using System.Net.Http.Json;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Xunit.Abstractions;

namespace IBK.Bots.Host.Tests;

public sealed class HealthEndpointsTests(HostFixture host, ITestOutputHelper output) : IClassFixture<HostFixture>
{
    [DatabaseFact]
    public async Task HealthzAnswersOkWhileTheProcessIsAliveAsync()
    {
        using HttpResponseMessage response = await host.Client.GetAsync(new Uri("/healthz", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, string>? body = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        Assert.NotNull(body);
        Assert.Equal("ok", body["status"]);
    }

    [DatabaseFact]
    public void HostStartsWithinTheColdStartTarget()
    {
        // R10: cold start to ready ≤ 5 s (migrations included, plan/04 §7); plan/01 §7: /healthz within 2 s of `dotnet run`.
        output.WriteLine($"Host start until first /healthz 200: {host.StartupDuration.TotalMilliseconds:F0} ms");

        Assert.InRange(host.StartupDuration, TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }
}
