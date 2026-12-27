using System.Net;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// The runbook's first step is <c>cp deploy/.env.local.example deploy/.env</c> and <c>docker compose up</c>, with the
/// promise that the stack starts on a clean machine without a secret. Part 21's readiness pass found the promise
/// broken by the example itself: it seeded the first administrator with a phone and no Telegram id, and the Host
/// refuses that half (<c>Seed:FirstAdmin:TelegramUserId is empty</c>). This starts the real Host from the file as
/// shipped, so the first command of the runbook is proved rather than described.
/// </summary>
public sealed class EnvTemplateTests
{
    [DatabaseFact]
    public async Task TheLocalExampleStartsTheHostAsShippedAsync()
    {
        HostFixture host = new();
        foreach ((string key, string value) in ReadTemplate())
        {
            host.Configuration[key.Replace("__", ":", StringComparison.Ordinal)] = value;
        }

        // The compose-level keys (POSTGRES_*, DOMAIN, IBK_IMAGE) are not configuration and do no harm; the database
        // keys come from the fixture's own database, as compose builds them from the passwords.
        await using (host)
        {
            await host.InitializeAsync();
            using HttpResponseMessage ready = await host.Client.GetAsync(new Uri("/readyz", UriKind.Relative));
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        }
    }

    /// <summary>Runbook §1.1: the three lines of the first administrator go together — a phone without the id is refused with the key named.</summary>
    [DatabaseFact]
    public async Task TheFirstAdministratorIsSeededByThreeLinesOrRefusedAsync()
    {
        HostFixture half = new();
        half.Configuration["Seed:FirstAdmin:FullName"] = "Власник";
        half.Configuration["Seed:FirstAdmin:Phone"] = "+380501234567";
        await using (half)
        {
            OptionsValidationException refused = await Assert.ThrowsAsync<OptionsValidationException>(half.InitializeAsync);
            Assert.Contains("Seed:FirstAdmin:TelegramUserId", refused.Message, StringComparison.Ordinal);
        }

        HostFixture whole = new();
        whole.Configuration["Seed:FirstAdmin:FullName"] = "Власник";
        whole.Configuration["Seed:FirstAdmin:Phone"] = "+380501234567";
        whole.Configuration["Seed:FirstAdmin:TelegramUserId"] = "123456789";
        await using (whole)
        {
            await whole.InitializeAsync();
            using HttpResponseMessage ready = await whole.Client.GetAsync(new Uri("/readyz", UriKind.Relative));
            Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        }
    }

    /// <summary>The uncommented KEY=VALUE lines of deploy/.env.local.example, as compose would read them.</summary>
    private static IEnumerable<(string Key, string Value)> ReadTemplate()
    {
        string path = Path.Combine(RepositoryRoot.Find(), "deploy", ".env.local.example");
        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            int separator = line.IndexOf('=', StringComparison.Ordinal);
            if (line.Length == 0 || line.StartsWith('#') || separator <= 0)
            {
                continue;
            }

            yield return (line[..separator].Trim(), line[(separator + 1)..].Trim());
        }
    }
}
