using System.Diagnostics;
using System.Net;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Diagnostics;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Ui;

namespace IBK.Bots.Core.Tests.Diagnostics;

/// <summary>
/// Which build runs, and where every person reads it (part 21): the stamps on the image, and the line at the
/// bottom of Help — the owner's way to see that a deployment arrived without asking anybody for a log.
/// </summary>
public sealed class BuildInfoTests
{
    private const string Sha = "3f2a9c1d8e7b6a5f4e3d2c1b0a9f8e7d6c5b4a39";

    /// <summary>28.09.2026 10:14 in Kyiv, which is still on summer time (UTC+3) until the last Sunday of October.</summary>
    private static readonly DateTimeOffset Started = new(2026, 9, 28, 7, 14, 0, TimeSpan.Zero);

    private static readonly Dictionary<string, string?> Stamped = new(StringComparer.Ordinal)
    {
        [BuildInfo.VersionVariable] = "1.0.47",
        [BuildInfo.RevisionVariable] = Sha,
        [BuildInfo.BuiltAtVariable] = "2026-09-28T07:12:05Z",
    };

    [Fact]
    public void TheImagesStampsAreReadAsCiWroteThem()
    {
        BuildInfo build = BuildInfo.From(Stamped.GetValueOrDefault, Started);

        Assert.Equal("1.0.47", build.Version);
        Assert.Equal(Sha, build.Revision);
        Assert.Equal("3f2a9c1", build.ShortRevision);
        Assert.Equal(new DateTimeOffset(2026, 9, 28, 7, 12, 5, TimeSpan.Zero), build.BuiltAt);
        Assert.Equal(TimeSpan.Zero, build.BuiltAt!.Value.Offset);
        Assert.Equal(Started, build.StartedAt);
    }

    /// <summary>A build on a machine has no stamps; blank ones are the same, and a build time that is not one is left out.</summary>
    [Fact]
    public void ABuildWithoutStampsSaysLocal()
    {
        BuildInfo bare = BuildInfo.From(static _ => null, Started);
        Assert.Equal(BuildInfo.Local, bare.Version);
        Assert.Equal(BuildInfo.Local, bare.Revision);
        Assert.Equal(BuildInfo.Local, bare.ShortRevision);
        Assert.Null(bare.BuiltAt);

        // What the Dockerfile's defaults give an image built by hand: IBK_BUILT_AT is declared and empty.
        Dictionary<string, string?> blank = new(StringComparer.Ordinal)
        {
            [BuildInfo.VersionVariable] = "  ",
            [BuildInfo.RevisionVariable] = string.Empty,
            [BuildInfo.BuiltAtVariable] = "yesterday",
        };
        BuildInfo empty = BuildInfo.From(blank.GetValueOrDefault, Started);
        Assert.Equal(BuildInfo.Local, empty.Version);
        Assert.Equal(BuildInfo.Local, empty.Revision);
        Assert.Null(empty.BuiltAt);
    }

    /// <summary>
    /// "Running since" is when the process started, not when somebody first opened Help — the singleton is built on
    /// first use, which on a quiet day is hours after the deployment it is meant to show.
    /// </summary>
    [Fact]
    public void TheEnvironmentsBuildStartedWhenTheProcessDid()
    {
        using Process self = Process.GetCurrentProcess();
        DateTimeOffset processStart = new(self.StartTime.ToUniversalTime(), TimeSpan.Zero);

        BuildInfo build = BuildInfo.FromEnvironment();

        Assert.Equal(TimeSpan.Zero, build.StartedAt.Offset);
        Assert.InRange(build.StartedAt, processStart.AddSeconds(-1), processStart.AddSeconds(1));
    }

    /// <summary>
    /// The bottom of Help, in each language: the version and the commit, when the image was built and — what the person
    /// opening it usually wants — since when it runs, both in Kyiv time. The help text and the legend stay above it.
    /// </summary>
    [Theory]
    [InlineData(Languages.Ukrainian, "ℹ️ Версія 1.0.47 · 3f2a9c1\nзібрано 28.09.2026 10:12 · працює з 28.09.2026 10:14")]
    [InlineData(Languages.English, "ℹ️ Version 1.0.47 · 3f2a9c1\nbuilt 28.09.2026 10:12 · running since 28.09.2026 10:14")]
    [InlineData(Languages.Russian, "ℹ️ Версия 1.0.47 · 3f2a9c1\nсобрано 28.09.2026 10:12 · работает с 28.09.2026 10:14")]
    public void HelpEndsWithTheVersionThatRuns(string language, string expected)
    {
        Texts texts = Texts.CreateDefault();
        Screens screens = new(texts, new ScreenRenderer(texts), BuildInfo.From(Stamped.GetValueOrDefault, Started));

        // As the person reads it: Telegram turns the renderer's entities (the middle dot is &#183;) back into characters.
        string help = WebUtility.HtmlDecode(new ScreenRenderer(texts).Render(screens.Help(language), language).Text);

        Assert.EndsWith("\n\n" + expected, help, StringComparison.Ordinal);
        Assert.StartsWith(texts.Resolve("help.what", language) + "\n\n" + texts.Resolve("legend", language) + "\n\n", help, StringComparison.Ordinal);
        Assert.Empty(texts.MissingKeys);
    }

    /// <summary>A build without stamps says so, with no commit and no build time — and still says since when it runs.</summary>
    [Fact]
    public void HelpOfALocalBuildSaysLocal()
    {
        Texts texts = Texts.CreateDefault();
        Screens screens = new(texts, new ScreenRenderer(texts), BuildInfo.From(static _ => null, Started));

        Assert.Equal("ℹ️ Версія local\nпрацює з 28.09.2026 10:14", screens.Version(Languages.Ukrainian));
    }
}
