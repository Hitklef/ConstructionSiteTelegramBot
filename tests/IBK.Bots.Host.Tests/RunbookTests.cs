using IBK.Bots.Testing;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// The runbook's two restores, held to what was proved. The nightly copy's restore said "as the superuser" while the
/// drill restored as the owner, and nobody compared the two until part 21 rehearsed the runbook on a database made the
/// way the server makes one: restored as postgres, every table belongs to the superuser and the Host does not start
/// again. BackupServiceTests proves the owner's restore over a live database; these keep the runbook saying it, and
/// keep the restore of the copy taken before an update pointed at the copy the update actually takes.
/// </summary>
public sealed class RunbookTests
{
    [Fact]
    public void TheNightlyCopyIsRestoredAsTheOwner()
    {
        string restore = Command(Read("deploy", "runbook.md"), "pg_restore --clean --if-exists --no-owner");

        Assert.Contains("-U ibk_owner", restore, StringComparison.Ordinal);
        Assert.DoesNotContain("-U postgres", restore, StringComparison.Ordinal);
    }

    /// <summary>The update of §5 dumps the whole database as the superuser into .deploy/backups/production/; §5.1 restores it whole from there.</summary>
    [Fact]
    public void TheCopyTakenBeforeAnUpdateIsRestoredWholeFromWhereTheUpdateKeepsIt()
    {
        string runbook = Read("deploy", "runbook.md");
        string dump = Command(runbook, "pg_dump -U \"$POSTGRES_USER\" --format=custom \"$POSTGRES_DB\"");
        string restore = Command(runbook, "pg_restore -U \"$POSTGRES_USER\"");

        Assert.EndsWith("> \"$dump.part\"", dump, StringComparison.Ordinal);
        Assert.Contains("mv \"$dump.part\" \"$dump\"", runbook, StringComparison.Ordinal);
        Assert.StartsWith("dump=.deploy/backups/production/", Command(runbook, "dump=."), StringComparison.Ordinal);
        Assert.Contains("--clean --if-exists --create -d postgres", restore, StringComparison.Ordinal);
        Assert.Contains("< .deploy/backups/production/", restore, StringComparison.Ordinal);
    }

    private static string Read(params string[] path) => File.ReadAllText(Path.Combine([RepositoryRoot.Find(), .. path]));

    /// <summary>The one shell command in <paramref name="text"/> that contains <paramref name="marker"/>, its continuation lines joined.</summary>
    private static string Command(string text, string marker)
    {
        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        int start = Assert.Single(Enumerable.Range(0, lines.Length), index => lines[index].Contains(marker, StringComparison.Ordinal));
        List<string> command = [lines[start]];
        for (int index = start; lines[index].EndsWith('\\') && index + 1 < lines.Length; index++)
        {
            command.Add(lines[index + 1]);
        }

        return string.Join(' ', command.Select(static line => line.TrimEnd('\\').Trim()));
    }
}
