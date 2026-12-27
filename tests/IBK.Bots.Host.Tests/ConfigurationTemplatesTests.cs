using System.Text.Json;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Configuration;
using IBK.Bots.Core.Modules;
using IBK.Bots.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// plan/03 §8: configuration drift between the templates and the options classes is caught here — every secret key
/// (the platform's <see cref="SecretAttribute"/> keys; the lifted module's went with it in part 13) appears in
/// <c>.env.example</c> as <c>Section__Key</c> and in <c>appsettings.Local.example.json</c> as a JSON path.
/// </summary>
public sealed class ConfigurationTemplatesTests
{
    private static IEnumerable<string> SecretKeys =>
        ConfigurationSecrets.PlatformKeys
            .Select(key => key.Replace(ConfigurationSecrets.InstancePlaceholder, "main", StringComparison.Ordinal));

    [Fact]
    public void EverySecretKeyAppearsInTheEnvTemplate()
    {
        string env = File.ReadAllText(Path.Combine(RepositoryRoot.Find(), ".env.example"));

        IEnumerable<string> missing = SecretKeys.Select(ConfigurationSections.ToEnvironmentVariable).Where(variable => !env.Contains(variable, StringComparison.Ordinal));
        Assert.Empty(missing);
    }

    [Fact]
    public void EverySecretKeyAppearsInTheLocalSettingsTemplate()
    {
        string path = Path.Combine(RepositoryRoot.Find(), "src", "Platform", "IBK.Bots.Host", "appsettings.Local.example.json");
        using JsonDocument template = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

        IEnumerable<string> missing = SecretKeys.Where(key => !HasPath(template.RootElement, key.Split(':')));
        Assert.Empty(missing);
    }

    [Fact]
    public void PlatformSecretKeysAreTheDocumentedOnes()
    {
        Assert.Equal(
            [
                "Database:Migrations",
                "Database:App",
                "Database:ReportsReadOnly",
                "Backup:Key",
                "Ai:OAuthToken",
                "Drive:RootFolderId",
                "Seed:FirstAdmin:Phone",
                "Bots:Instances:<name>:Token",
            ],
            ConfigurationSecrets.PlatformKeys);
    }

    /// <summary>
    /// A module the Host builds in but no bot lists is invisible: its menu button never appears and its flows cannot
    /// be reached. Part 18 shipped that way — the admin module was registered, migrated and serving Mini App pages
    /// while `Bots:Instances:main:Modules` never named it, so ⚙️ Адмін existed for nobody. The module tests could not
    /// catch it, because a harness registers modules directly rather than through a bot's configured list.
    /// </summary>
    [Fact]
    public async Task EveryModuleTheHostBuildsInIsServedByABotAsync()
    {
        await using WebApplication app = HostApplication.Build(new HostApplicationOptions(["--urls", "http://127.0.0.1:0"]));

        IReadOnlyList<string> registered =
            [.. app.Services.GetServices<IBotModule>().Select(static module => module.Code).Where(static code => code != ModuleCodes.Core)];
        Assert.NotEmpty(registered);

        // Read from configuration rather than through IBotInstanceCatalog: resolving an instance validates it, and a
        // test environment has no bot token. What is under test is the shipped appsettings.json, not a live instance.
        IReadOnlyList<string> served =
        [
            .. app.Configuration.GetSection(ConfigurationSections.Bots + ":Instances").GetChildren()
                .SelectMany(instance => instance.GetSection("Modules").GetChildren().Select(static entry => entry.Value).Where(static value => value is not null).Select(static value => value!))
                .Distinct(StringComparer.Ordinal),
        ];

        Assert.All(registered, code => Assert.Contains(code, served, StringComparer.Ordinal));

        // And the reverse, which the startup summary warns about: a name in the configuration with nothing behind it.
        Assert.All(served, code => Assert.Contains(code, registered, StringComparer.Ordinal));
    }

    private static bool HasPath(JsonElement element, ReadOnlySpan<string> path)
    {
        if (path.Length == 0)
        {
            return true;
        }

        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(path[0], out JsonElement child) && HasPath(child, path[1..]);
    }
}
