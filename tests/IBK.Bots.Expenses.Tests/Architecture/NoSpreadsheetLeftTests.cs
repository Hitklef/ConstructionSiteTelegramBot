using System.Xml.Linq;
using IBK.Bots.Testing;

namespace IBK.Bots.Expenses.Tests.Architecture;

/// <summary>
/// plan/13 §7 (7): the module is on the platform and nowhere else — no Google Sheets client, no spreadsheet mapping,
/// no lifted wizard, no configuration section of its own.
/// </summary>
public sealed class NoSpreadsheetLeftTests
{
    private static readonly string[] Forbidden = ["Google.Apis", "Sheets", "Spreadsheet", "GoogleSheets", "TableWriter", "ExpensesLegacy", "Modules:Expenses", "Modules__Expenses"];

    [Fact]
    public void TheModuleProjectsReferenceNoGooglePackage()
    {
        string modules = Path.Combine(RepositoryRoot.Find(), "src", "Modules");
        List<string> offenders = [];

        foreach (string project in Directory.EnumerateFiles(modules, "IBK.Bots.Expenses.*.csproj", SearchOption.AllDirectories))
        {
            offenders.AddRange(XDocument.Load(project).Descendants("PackageReference")
                .Select(static reference => (string?)reference.Attribute("Include") ?? string.Empty)
                .Where(static package => package.StartsWith("Google.", StringComparison.Ordinal))
                .Select(package => $"{Path.GetFileName(project)} references {package}"));
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void TheModuleSourcesMentionNoSpreadsheet()
    {
        string modules = Path.Combine(RepositoryRoot.Find(), "src", "Modules");
        List<string> offenders = [];

        foreach (string file in Directory.EnumerateFiles(modules, "*.cs", SearchOption.AllDirectories)
            .Where(static file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && file.Contains("IBK.Bots.Expenses.", StringComparison.Ordinal)))
        {
            string text = File.ReadAllText(file);
            offenders.AddRange(Forbidden.Where(word => text.Contains(word, StringComparison.Ordinal)).Select(word => $"{Path.GetRelativePath(modules, file)} mentions {word}"));
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void TheTemplatesCarryNoExpensesSection()
    {
        string root = RepositoryRoot.Find();
        string[] templates =
        [
            Path.Combine(root, ".env.example"),
            Path.Combine(root, "deploy", "docker-compose.yml"),
            Path.Combine(root, "src", "Platform", "IBK.Bots.Host", "appsettings.json"),
            Path.Combine(root, "src", "Platform", "IBK.Bots.Host", "appsettings.Production.json"),
            Path.Combine(root, "src", "Platform", "IBK.Bots.Host", "appsettings.Local.example.json"),
        ];

        // A comment may say the keys are gone; a key may not be set.
        IEnumerable<string> offenders = templates
            .SelectMany(template => File.ReadLines(template).Select((line, index) => (template, line, index)))
            .Where(static entry => entry.line.Contains("Modules__Expenses__", StringComparison.Ordinal) && entry.line.Contains('=', StringComparison.Ordinal) && !entry.line.TrimStart().StartsWith('#'))
            .Select(static entry => $"{Path.GetFileName(entry.template)}:{entry.index + 1}: {entry.line.Trim()}");

        Assert.Empty(offenders);
        Assert.All(templates.Where(static template => template.EndsWith(".json", StringComparison.Ordinal)), template =>
            Assert.DoesNotContain("\"GoogleSheets\"", File.ReadAllText(template), StringComparison.Ordinal));
    }
}
