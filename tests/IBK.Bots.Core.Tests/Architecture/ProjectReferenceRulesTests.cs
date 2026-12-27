using System.Xml.Linq;
using IBK.Bots.Testing;

namespace IBK.Bots.Core.Tests.Architecture;

/// <summary>
/// The dependency rules of ARCHITECTURE §1, checked on the project files themselves so that a forbidden
/// reference fails the gate before anyone writes code against it. Populated as projects appear.
/// </summary>
public sealed class ProjectReferenceRulesTests
{
    private const string Host = "IBK.Bots.Host";
    private const string Abstractions = "IBK.Bots.Core.Abstractions";
    private const string Core = "IBK.Bots.Core";
    private const string CoreData = "IBK.Bots.Core.Data";
    private const string Telegram = "IBK.Bots.Telegram";
    private const string Ai = "IBK.Bots.Ai";

    /// <summary>Platform projects and what each may reference; the Host may reference everything and is not listed.</summary>
    private static readonly Dictionary<string, string[]> PlatformRules = new(StringComparer.Ordinal)
    {
        [Abstractions] = [],
        [CoreData] = [Abstractions],
        [Telegram] = [Abstractions],
        ["IBK.Bots.Reporting"] = [Abstractions],
        [Core] = [Abstractions, CoreData, Telegram],
        [Ai] = [Abstractions, CoreData, Core],
        ["IBK.Bots.MiniApp"] = [Abstractions, Core],
    };

    [Fact]
    public void SourceProjectsReferenceOnlyWhatTheArchitectureAllows()
    {
        string root = RepositoryRoot.Find();
        List<string> violations = [];

        foreach (string projectFile in EnumerateProjects(Path.Combine(root, "src")))
        {
            string name = Path.GetFileNameWithoutExtension(projectFile);
            if (name == Host)
            {
                continue;
            }

            string[]? allowed = AllowedReferences(name);
            if (allowed is null)
            {
                violations.Add($"{name}: project is not in the ARCHITECTURE §1 table — add a rule for it.");
                continue;
            }

            violations.AddRange(ReferencedProjects(projectFile)
                .Where(reference => !allowed.Contains(reference, StringComparer.Ordinal))
                .Select(reference => $"{name} must not reference {reference}."));
        }

        Assert.Empty(violations);
    }

    /// <summary>
    /// plan/09 §7 A04, said out loud: a module never references another module. The rule is already in the table
    /// above, but the table is a table — this is the sentence somebody greps for when they wonder whether the office
    /// module may just reference the materials module "only to read its types". It may not; that is what
    /// <c>IModuleOperation</c> and <c>IApprovalHandler</c> exist for.
    /// </summary>
    [Fact]
    public void NoModuleReferencesAnotherModule()
    {
        string root = RepositoryRoot.Find();
        List<string> violations = [];

        foreach (string projectFile in EnumerateProjects(Path.Combine(root, "src", "Modules")))
        {
            string name = Path.GetFileNameWithoutExtension(projectFile);
            string module = ModuleOf(name)!;
            violations.AddRange(ReferencedProjects(projectFile)
                .Where(reference => ModuleOf(reference) is { } other && other != module)
                .Select(reference => $"{name} must not reference {reference}: a module talks to another module through Core."));
        }

        Assert.Empty(violations);
    }

    /// <summary><c>IBK.Bots.Expenses.Infrastructure</c> → <c>Expenses</c>; <see langword="null"/> when it is not a module project.</summary>
    private static string? ModuleOf(string project)
    {
        string[] parts = project.Split('.');
        return parts.Length == 4 && parts[0] == "IBK" && parts[1] == "Bots" && parts[3] is "Domain" or "Application" or "Infrastructure"
            ? parts[2]
            : null;
    }

    [Fact]
    public void EveryProjectIsPartOfTheSolution()
    {
        string root = RepositoryRoot.Find();
        XDocument solution = XDocument.Load(Path.Combine(root, RepositoryRoot.SolutionFileName));
        HashSet<string> inSolution = solution.Descendants("Project")
            .Select(p => Path.GetFullPath(Path.Combine(root, ((string)p.Attribute("Path")!).Replace('\\', Path.DirectorySeparatorChar))))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        IEnumerable<string> onDisk = EnumerateProjects(Path.Combine(root, "src"))
            .Concat(EnumerateProjects(Path.Combine(root, "tests")))
            .Select(Path.GetFullPath);

        Assert.Empty(onDisk.Where(p => !inSolution.Contains(p)).Select(Path.GetFileName));
    }

    /// <summary>ARCHITECTURE §1 dependency table; <see langword="null"/> = unknown project.</summary>
    private static string[]? AllowedReferences(string project)
    {
        if (PlatformRules.TryGetValue(project, out string[]? allowed))
        {
            return allowed;
        }

        // Modules: IBK.Bots.<Module>.{Domain|Application|Infrastructure}
        string[] parts = project.Split('.');
        if (parts.Length != 4 || parts[0] != "IBK" || parts[1] != "Bots")
        {
            return null;
        }

        string module = $"IBK.Bots.{parts[2]}";
        return parts[3] switch
        {
            "Domain" => [],
            "Application" => [$"{module}.Domain", Abstractions],
            "Infrastructure" => [$"{module}.Domain", $"{module}.Application", Core, CoreData, Ai, Abstractions],
            _ => null,
        };
    }

    private static IEnumerable<string> EnumerateProjects(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*.csproj", SearchOption.AllDirectories)
            : [];

    private static IEnumerable<string> ReferencedProjects(string projectFile) =>
        XDocument.Load(projectFile)
            .Descendants("ProjectReference")
            .Select(r => Path.GetFileNameWithoutExtension(((string)r.Attribute("Include")!).Replace('\\', Path.DirectorySeparatorChar)));
}
