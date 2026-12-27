using System.Text.RegularExpressions;
using IBK.Bots.Testing;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// The compose files are the first thing that runs on the server and the last thing anybody tests, which is how both
/// of the faults below reached part 21: the app service declared <c>mem_limit</c> and <c>pids_limit</c> twice, which
/// newer Docker Compose refuses to parse at all, and <c>DOMAIN</c> was declared <c>${DOMAIN:?…}</c> on a service
/// behind a profile — and compose interpolates the whole file before it looks at profiles, so a plain
/// <c>docker compose up -d</c> failed on a container it was not going to start.
/// <para>
/// There is no YAML parser in this solution's offline feed, so this is a lint and not a parse. It is written against
/// the two mistakes that actually happened rather than against YAML in general, which is the honest scope: the real
/// parser is Docker's.
/// </para>
/// </summary>
public sealed class DeploymentComposeTests
{
    public static TheoryData<string> ComposeFiles =>
        [
            Path.Combine("deploy", "docker-compose.yml"),
            Path.Combine("deploy", "docker-compose.override.yml"),
            Path.Combine("deploy", "docker-compose.build.yml"),
        ];

    [Theory]
    [MemberData(nameof(ComposeFiles))]
    public void NoServiceDeclaresTheSameKeyTwice(string relativePath)
    {
        string[] lines = File.ReadAllLines(Path.Combine(RepositoryRoot.Find(), relativePath));

        List<string> duplicates = [];
        string service = "(top level)";
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string line in lines)
        {
            if (Indent(line) is not { } indent || line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            // Two spaces is a service name under `services:`; four is one of its keys. Anything deeper belongs to a
            // key's own structure and is not what this is looking for.
            if (indent == 2 && line.TrimEnd().EndsWith(':'))
            {
                service = line.Trim().TrimEnd(':');
                seen.Clear();
                continue;
            }

            if (indent == 4 && KeyOf(line) is { } key && !seen.Add(key))
            {
                duplicates.Add($"{relativePath}: service '{service}' declares '{key}' twice");
            }
        }

        Assert.Empty(duplicates);
    }

    /// <summary>
    /// A required-variable guard on a profiled service stops the whole file. The profile is the guard: with no
    /// domain the service is never selected, and the runbook says to set one before <c>--profile web</c>.
    /// </summary>
    [Fact]
    public void ThePublicServiceDoesNotDemandAVariableTheRestOfTheStackDoesNotNeed()
    {
        string text = File.ReadAllText(Path.Combine(RepositoryRoot.Find(), "deploy", "docker-compose.yml"));

        Assert.Contains("${DOMAIN:-}", text, StringComparison.Ordinal);
        Assert.DoesNotContain("${DOMAIN:?", text, StringComparison.Ordinal);
        Assert.DoesNotContain("${ACME_EMAIL:?", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// An update copies the stack's files from the checkout (runbook §5), and the compose file bind-mounts some of them
    /// from beside itself (./Caddyfile, ./db/init): a mounted file the runbook forgets is a server that keeps an old
    /// copy, or a new one that cannot start — and a copied file that is gone stops every update. secrets/ is the
    /// exception by design: it never leaves the server.
    /// </summary>
    [Fact]
    public void TheUpdateCopiesEveryFileTheComposeFileMounts()
    {
        string deploy = Path.Combine(RepositoryRoot.Find(), "deploy");
        string compose = File.ReadAllText(Path.Combine(deploy, "docker-compose.yml"));
        string runbook = File.ReadAllText(Path.Combine(deploy, "runbook.md"));

        // What is mounted, by its first name beside the compose file: ./db/init is copied as db.
        IEnumerable<string> mounted = Regex.Matches(compose, @"^\s*-\s*\./([^:/]+)", RegexOptions.Multiline)
            .Select(static mount => mount.Groups[1].Value)
            .Where(static source => source != "secrets")
            .Distinct(StringComparer.Ordinal);
        List<string> expected = ["docker-compose.yml", "docker-compose.build.yml", .. mounted];

        // The update runs in /opt/ibk-bots, so its copies name the checkout as src/deploy/… and end in that folder: "."
        (string Source, bool Recursive)[] copied =
        [
            .. Regex.Matches(runbook, @"^ *cp( -r)?((?: src/deploy/\S+)+) \.\r?$", RegexOptions.Multiline)
                .SelectMany(static copy => copy.Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(source => (source["src/deploy/".Length..], copy.Groups[1].Success))),
        ];

        Assert.Equal(expected.Order(StringComparer.Ordinal), copied.Select(static file => file.Source).Order(StringComparer.Ordinal));
        Assert.All(copied, file =>
        {
            string path = Path.Combine(deploy, file.Source);
            Assert.True(Path.Exists(path), $"deploy/{file.Source} is copied but missing");
            Assert.True(file.Recursive || !Directory.Exists(path), $"deploy/{file.Source} is a folder: cp needs -r");
        });
    }

    /// <summary>
    /// Both health checks probe quickly while their service starts. At the ten-second interval alone the database's
    /// first probe came ten seconds after a start that takes one, and the app waits for "healthy" (part 21).
    /// </summary>
    [Fact]
    public void TheHealthChecksProbeQuicklyWhileTheirServiceStarts()
    {
        string compose = File.ReadAllText(Path.Combine(RepositoryRoot.Find(), "deploy", "docker-compose.yml"));

        Assert.Equal(2, Regex.Count(compose, @"^\s+start_interval: \d+s$", RegexOptions.Multiline));
    }

    /// <summary>
    /// The one rule between <c>git add -A</c> on the server and a bot token in a public repository. <c>deploy/.env</c>
    /// holds the token, three database passwords, the backup key and the Claude token; <c>secrets/</c> holds the
    /// Google service-account private key. Both were unignored until part 21 noticed.
    /// </summary>
    [Fact]
    public void TheRealSecretsAreIgnoredAndTheTemplatesAreNot()
    {
        string ignore = File.ReadAllText(Path.Combine(RepositoryRoot.Find(), ".gitignore"));

        Assert.Contains("\n**/.env\n", ignore, StringComparison.Ordinal);
        Assert.Contains("secrets/", ignore, StringComparison.Ordinal);

        // And the templates survive the rule, or a fresh clone has nothing to copy from.
        Assert.Contains("!**/.env.example", ignore, StringComparison.Ordinal);
        Assert.Contains("!**/.env.*.example", ignore, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(RepositoryRoot.Find(), ".env.example")));
        Assert.True(File.Exists(Path.Combine(RepositoryRoot.Find(), "deploy", ".env.local.example")));
    }

    /// <summary>
    /// The Visual Studio template's <c>Backup*/</c> rule is unanchored, so it matches a directory of that name at any
    /// depth — and it silently swallowed <c>src/Platform/IBK.Bots.Core/Backups/</c> and its tests when part 21 added
    /// them. Nothing failed: the files simply were not in the commit. Anchoring it to the root keeps what it was for
    /// (Visual Studio writes those beside the solution) and stops it eating source directories.
    /// </summary>
    [Fact]
    public void TheUpgradeBackupRuleDoesNotSwallowSourceDirectories()
    {
        string ignore = File.ReadAllText(Path.Combine(RepositoryRoot.Find(), ".gitignore"));

        Assert.Contains("/Backup*/", ignore, StringComparison.Ordinal);
        Assert.DoesNotContain("\nBackup*/", ignore, StringComparison.Ordinal);

        // The directories it used to hide are real, and their absence is what this is guarding against.
        Assert.True(Directory.Exists(Path.Combine(RepositoryRoot.Find(), "src", "Platform", "IBK.Bots.Core", "Backups")));
        Assert.True(Directory.Exists(Path.Combine(RepositoryRoot.Find(), "tests", "IBK.Bots.Core.Tests", "Backups")));
    }

    private static int? Indent(string line)
    {
        if (line.Trim().Length == 0)
        {
            return null;
        }

        int at = 0;
        while (at < line.Length && line[at] == ' ')
        {
            at++;
        }

        return at;
    }

    private static string? KeyOf(string line)
    {
        string trimmed = line.Trim();
        if (trimmed.StartsWith('-') || trimmed.StartsWith('#'))
        {
            return null;
        }

        int colon = trimmed.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? trimmed[..colon] : null;
    }
}
