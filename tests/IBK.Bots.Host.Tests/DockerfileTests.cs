using IBK.Bots.Testing;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// The Dockerfile is the one build nobody in this solution runs: the sandbox cannot pull the SDK image and CI's
/// result never reached a review. Part 21's readiness pass simulated its layers by hand and found that the image
/// had not built since the modules were added — the restore layer copied eight project files of twenty, NuGet
/// <em>skips</em> a referenced project whose file is missing without failing, and the publish that follows stops
/// on NETSDK1004 for every project it skipped; and without <c>.editorconfig</c> the analyzers fail the migrations,
/// which that file marks as generated. These tests read the Dockerfile the way the simulation did.
/// </summary>
public sealed class DockerfileTests
{
    /// <summary>Every project under src/ is copied before the restore runs, or the restore quietly leaves it out.</summary>
    [Fact]
    public void TheRestoreLayerCopiesEveryProjectFile()
    {
        string root = RepositoryRoot.Find();
        string dockerfile = File.ReadAllText(Path.Combine(root, "Dockerfile"));
        string beforeRestore = dockerfile[..dockerfile.IndexOf("RUN dotnet restore", StringComparison.Ordinal)];

        IEnumerable<string> projects = Directory
            .EnumerateFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal);

        foreach (string project in projects)
        {
            string directory = project[..project.LastIndexOf('/')];
            Assert.Contains($"COPY {project} {directory}/", beforeRestore, StringComparison.Ordinal);
        }
    }

    /// <summary>The files the build reads beside the sources: analyzer configuration, the shared build props/targets, the raw-SQL allow-list.</summary>
    [Fact]
    public void TheBuildLayerCopiesWhatTheBuildReads()
    {
        string root = RepositoryRoot.Find();
        string dockerfile = File.ReadAllText(Path.Combine(root, "Dockerfile"));
        string beforePublish = dockerfile[..dockerfile.IndexOf("RUN dotnet publish", StringComparison.Ordinal)];
        string ignore = File.ReadAllText(Path.Combine(root, ".dockerignore"));

        foreach (string file in new[] { ".editorconfig", "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", RepositoryRoot.SolutionFileName })
        {
            Assert.Contains(file, beforePublish, StringComparison.Ordinal);
            Assert.DoesNotContain(file, ignore, StringComparison.Ordinal);
        }

        Assert.Contains("COPY build/ build/", beforePublish, StringComparison.Ordinal);
        Assert.DoesNotContain("\nbuild/", ignore, StringComparison.Ordinal);

        // global.json pins the owner's SDK feature band; the image builds with the SDK its base image carries.
        Assert.DoesNotContain(
            beforePublish.Split('\n').Where(static line => line.StartsWith("COPY ", StringComparison.Ordinal)),
            static line => line.Contains("global.json", StringComparison.Ordinal));
    }

    /// <summary>
    /// The runtime stage takes the version, the commit and the build time as build arguments and keeps them where the
    /// Host reads them — Help shows them to every person and the first line of every start names them (part 21) — and
    /// says the same in the OCI labels <c>docker inspect</c> reads. Declared after the tool layer, so a new commit does
    /// not reinstall Tesseract and the CLI. The source label ties the GHCR package to the repository.
    /// </summary>
    [Fact]
    public void TheImageCarriesTheVersionAndTheCommitItWasBuiltFrom()
    {
        string dockerfile = File.ReadAllText(Path.Combine(RepositoryRoot.Find(), "Dockerfile"));
        string runtime = dockerfile[dockerfile.LastIndexOf("\nFROM ", StringComparison.Ordinal)..];
        List<string> instructions = Instructions(runtime);
        string environment = Assert.Single(instructions, static line => line.StartsWith("ENV IBK_", StringComparison.Ordinal));
        string labels = Assert.Single(instructions, static line => line.Contains("org.opencontainers.image.source", StringComparison.Ordinal));

        foreach (string stamp in new[] { "IBK_VERSION", "IBK_REVISION", "IBK_BUILT_AT" })
        {
            Assert.Contains(instructions, line => line.StartsWith($"ARG {stamp}=", StringComparison.Ordinal));
            Assert.Contains($" {stamp}=${{{stamp}}}", " " + environment[4..], StringComparison.Ordinal);
        }

        Assert.Contains("ARG IBK_VERSION=local", instructions);
        Assert.Contains("ARG IBK_REVISION=local", instructions);
        Assert.Contains("org.opencontainers.image.source=\"https://github.com/Hitklef/construction-site-bot\"", labels, StringComparison.Ordinal);
        Assert.Contains("org.opencontainers.image.version=\"${IBK_VERSION}\"", labels, StringComparison.Ordinal);
        Assert.Contains("org.opencontainers.image.revision=\"${IBK_REVISION}\"", labels, StringComparison.Ordinal);
        Assert.Contains("org.opencontainers.image.created=\"${IBK_BUILT_AT}\"", labels, StringComparison.Ordinal);
        Assert.True(
            runtime.IndexOf("ARG IBK_VERSION", StringComparison.Ordinal) > runtime.IndexOf("apt-get install", StringComparison.Ordinal),
            "the stamps are declared before the tool layer, so every commit rebuilds it");
    }

    /// <summary>The instructions of a stage as Docker reads them: continuation lines joined, comment lines left out.</summary>
    private static List<string> Instructions(string stage)
    {
        List<string> instructions = [];
        System.Text.StringBuilder current = new();
        foreach (string raw in stage.Split('\n'))
        {
            string line = raw.TrimEnd('\r').Trim();
            if (line.StartsWith('#') || (line.Length == 0 && current.Length == 0))
            {
                continue;
            }

            bool continues = line.EndsWith('\\');
            current.Append(continues ? line[..^1].TrimEnd() : line).Append(' ');
            if (!continues)
            {
                instructions.Add(current.ToString().Trim());
                current.Clear();
            }
        }

        return instructions;
    }
}
