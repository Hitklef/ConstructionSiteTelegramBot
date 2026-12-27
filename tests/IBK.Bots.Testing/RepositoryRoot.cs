namespace IBK.Bots.Testing;

/// <summary>Locates the repository root (the directory holding the solution file) from a test's base directory.</summary>
public static class RepositoryRoot
{
    public const string SolutionFileName = "construction-site-bot.slnx";

    public static string Find()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionFileName)))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException($"{SolutionFileName} not found above {AppContext.BaseDirectory}.");
    }
}
