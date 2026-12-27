using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Localization;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Core.Tests.Localization;

/// <summary>
/// A key nobody translated is answered with the key itself (plan/08 §5) — and, since part 21's review, noticed: the
/// Host writes a warning, and the test harness fails the test. Twenty-five keys had been missing for parts, behind
/// tests that passed, because the key on the screen and the key in the assertion were the same string.
/// </summary>
public sealed class TextsTests
{
    /// <summary>Reported once, whatever language asked and however often; remembered; a translated key never is.</summary>
    [Fact]
    public void AMissingKeyIsReportedOnceAndRemembered()
    {
        Texts texts = Texts.CreateDefault();
        List<string> reported = [];
        texts.Missing = reported.Add;

        Assert.Equal("nothing.here", texts.Resolve("nothing.here", Languages.Ukrainian));
        Assert.Equal("nothing.here", texts.Resolve("nothing.here", Languages.English));
        Assert.Equal("nothing.here", texts.Resolve("nothing.here", Languages.Ukrainian));
        Assert.NotEqual("monitoring.core.log_gap", texts.Resolve("monitoring.core.log_gap", Languages.Russian));

        Assert.Equal(["nothing.here"], reported);
        Assert.Equal(["nothing.here"], texts.MissingKeys);
    }

    /// <summary>
    /// The harness fails a test that showed somebody a key, at disposal, naming the key — after the test's own
    /// assertions, so that a test failing for another reason still says so first.
    /// </summary>
    [DatabaseFact]
    public async Task TheHarnessFailsATestThatShowedSomebodyAKeyAsync()
    {
        MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(TheHarnessFailsATestThatShowedSomebodyAKeyAsync));
        Assert.Equal("nothing.here", harness.Texts.Resolve("nothing.here", Languages.Ukrainian));
        Assert.NotEqual("menu.what", harness.Texts.Resolve("menu.what", Languages.Ukrainian));

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(async () => await harness.DisposeAsync());
        Assert.Contains("nothing.here", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("menu.what", failure.Message, StringComparison.Ordinal);
    }
}
