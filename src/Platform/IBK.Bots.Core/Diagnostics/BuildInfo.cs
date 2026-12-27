using System.Diagnostics;
using System.Globalization;

namespace IBK.Bots.Core.Diagnostics;

/// <summary>
/// Which build is running (part 21): the version stamped on the image, <c>1.0.47</c>,
/// the commit, the moment the image was built, and the moment this process
/// started. The image carries the first three as <c>IBK_VERSION</c>, <c>IBK_REVISION</c> and <c>IBK_BUILT_AT</c>; a build
/// on a machine carries none of them and says <see cref="Local"/>. Help shows it to everybody, so a person can see
/// that a deployment arrived, and the Host's first log line says the same.
/// </summary>
public sealed record BuildInfo(string Version, string Revision, DateTimeOffset? BuiltAt, DateTimeOffset StartedAt)
{
    /// <summary>What a build without the stamps says in place of a version and a commit.</summary>
    public const string Local = "local";

    public const string VersionVariable = "IBK_VERSION";

    public const string RevisionVariable = "IBK_REVISION";

    public const string BuiltAtVariable = "IBK_BUILT_AT";

    /// <summary>The commit as people read it: its first seven characters.</summary>
    public string ShortRevision => Revision.Length > 7 && Revision != Local ? Revision[..7] : Revision;

    /// <summary>
    /// The stamps of the image this process runs from, and the moment the process started — the process's own start
    /// rather than the moment this is first asked for, which may be the first time somebody opens Help.
    /// </summary>
    public static BuildInfo FromEnvironment()
    {
        using Process self = Process.GetCurrentProcess();
        return From(Environment.GetEnvironmentVariable, new DateTimeOffset(self.StartTime.ToUniversalTime(), TimeSpan.Zero));
    }

    /// <summary>
    /// The stamps as <paramref name="variables"/> holds them: blank counts as absent, and a build time that does not read
    /// as one is left out rather than shown wrong.
    /// </summary>
    public static BuildInfo From(Func<string, string?> variables, DateTimeOffset startedAt)
    {
        ArgumentNullException.ThrowIfNull(variables);

        return new BuildInfo(
            Read(variables, VersionVariable) ?? Local,
            Read(variables, RevisionVariable) ?? Local,
            DateTimeOffset.TryParse(Read(variables, BuiltAtVariable), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset built)
                ? built.ToUniversalTime()
                : null,
            startedAt.ToUniversalTime());
    }

    private static string? Read(Func<string, string?> variables, string name) =>
        variables(name) is { } value && value.Trim() is { Length: > 0 } trimmed ? trimmed : null;
}
