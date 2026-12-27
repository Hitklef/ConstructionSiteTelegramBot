using System.Text.RegularExpressions;
using IBK.Bots.Testing;

namespace IBK.Bots.Security.Tests.Build;

/// <summary>
/// SECURITY §2 "SQL injection is structurally impossible": the build-time check in <c>Directory.Build.targets</c> and
/// what it looks for, proven here on the same regular expression — the whole solution has no hit, the shapes it must
/// catch are caught, the parameterised shapes are not — plus the fact that the check is wired into every compile.
/// </summary>
public sealed class RawSqlCheckTests
{
    private static readonly Regex Pattern = new(ReadPattern(), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

    /// <summary>The API names are split with <c>|</c> so that the build's own check does not flag its examples.</summary>
    [Theory]
    [InlineData("""context.Database.ExecuteSql|Raw($"DELETE FROM x WHERE id = {id}");""")]
    [InlineData("""context.Set<Row>().FromSql|Raw("SELECT * FROM t WHERE code = '" + code + "'");""")]
    [InlineData("""await db.Database.ExecuteSql|RawAsync(sql + " WHERE " + filter);""")]
    [InlineData("""db.Database.SqlQuery|Raw<int>($@"SELECT {column} FROM t");""")]
    [InlineData("""set.FromSql|Raw<Row>($"SELECT {a}")""")]
    public void AStringBuiltIntoARawSqlCallIsCaught(string code) => Assert.Matches(Pattern, code.Replace("|", string.Empty, StringComparison.Ordinal));

    [Theory]
    [InlineData("""context.Set<Row>().FromSqlInterpolated($"SELECT * FROM t WHERE id = {id}");""")]
    [InlineData("""context.Database.ExecuteSqlInterpolated($"DELETE FROM t WHERE id = {id}");""")]
    [InlineData("""context.Database.SqlQuery<int>($"SELECT count(*) FROM t WHERE code = {code}");""")]
    [InlineData("""context.Set<Row>().FromSqlRaw("SELECT * FROM t WHERE id = {0}", id);""")]
    [InlineData("""context.Database.ExecuteSqlRaw(Sql.Purge);""")]
    [InlineData("""command.CommandText = $"DELETE FROM {Table} WHERE id = @id";""")]
    public void ParameterisedAndConstantShapesAreLeftAlone(string code) => Assert.DoesNotMatch(Pattern, code);

    [Fact]
    public void NoSourceFileInTheSolutionBuildsRawSqlFromAString()
    {
        string root = RepositoryRoot.Find();
        List<string> hits = [];
        foreach (string directory in new[] { Path.Combine(root, "src"), Path.Combine(root, "tests") })
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                {
                    continue;
                }

                if (Pattern.IsMatch(File.ReadAllText(file)))
                {
                    hits.Add(Path.GetRelativePath(root, file));
                }
            }
        }

        Assert.Empty(hits);
    }

    [Fact]
    public void TheCheckRunsBeforeEveryCompileAndTheAllowListIsEmpty()
    {
        string root = RepositoryRoot.Find();
        string targets = File.ReadAllText(Path.Combine(root, "Directory.Build.targets"));
        Assert.Contains("""Name="RawSqlCheck" BeforeTargets="CoreCompile" """.Trim(), targets, StringComparison.Ordinal);
        Assert.Contains("IBK0001", targets, StringComparison.Ordinal);

        string[] allowed = [.. File.ReadAllLines(Path.Combine(root, "build", "raw-sql-allowlist.txt")).Where(static line => line.Trim().Length > 0 && !line.TrimStart().StartsWith('#'))];
        Assert.Empty(allowed);
    }

    /// <summary>The pattern as the build uses it, read from the targets file so the two can never drift apart.</summary>
    private static string ReadPattern()
    {
        string targets = File.ReadAllText(Path.Combine(RepositoryRoot.Find(), "Directory.Build.targets"));
        Match match = Regex.Match(targets, "<RawSqlPattern>(.*)</RawSqlPattern>", RegexOptions.Singleline, TimeSpan.FromSeconds(5));
        Assert.True(match.Success, "Directory.Build.targets has no RawSqlPattern");
        return System.Net.WebUtility.HtmlDecode(match.Groups[1].Value);
    }
}
