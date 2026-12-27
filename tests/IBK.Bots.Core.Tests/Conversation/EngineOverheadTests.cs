using System.Diagnostics;
using System.Globalization;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.Tests.Conversation;

/// <summary>
/// The collection a measurement belongs to. xUnit runs test classes in parallel, which is right for everything that
/// asserts behaviour and wrong for anything that asserts a duration: a budget measured while a dozen other database
/// tests are hammering the same server measures the server, not the code.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class Measurements
{
    public const string Name = "measurement";
}

/// <summary>
/// A07: what one update costs. The number matters because it is per person per tap, and a foreman taps a lot.
/// It is measured in two halves, because a tap has two halves and only one of them is the platform's to be fast at:
/// <list type="bullet">
/// <item>the engine's own work — resolve the person, decide where they are, render the screen, parse what arrived,
/// produce the message — which comes out of the caches of plan/08 §4 and must fit in the budget;</item>
/// <item>the write-through, which is a round trip to PostgreSQL and therefore as fast as the server is that day. What
/// the platform promises about it is not a millisecond figure but a count: <b>one</b> statement per update. That is
/// what is asserted, and it is the assertion that would actually catch the regression — a read-then-write, a second
/// save, an accidental query in a step — where a stopwatch on a shared test server would only catch the weather.</item>
/// </list>
/// </summary>
[Collection(Measurements.Name)]
public sealed class EngineOverheadTests
{
    /// <summary>The budget of the acceptance criterion, per update, at the 95th percentile.</summary>
    private const double BudgetMs = 5;

    private const int Warmup = 50;

    private const int Measured = 300;

    [DatabaseFact]
    public async Task TheEnginesOwnWorkStaysInsideItsBudgetAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(TheEnginesOwnWorkStaysInsideItsBudgetAsync));

        // "Cache warm" is the state a running process is in after its first minute: the draft table has been read
        // once, and every lookup from then on is a dictionary hit rather than a query.
        await chat.Drafts.LoadAsync(chat.Platform.Bots.Find, CancellationToken.None);
        await chat.SendAsync("/start");

        // A line typed into the main menu: the whole engine runs — the person is resolved, the menu is built, the
        // text is matched against its buttons, the answer is rendered — and nothing leaves the process.
        for (int index = 0; index < Warmup; index++)
        {
            await chat.SendAsync("цемент 1850");
        }

        double[] elapsed = new double[Measured];
        for (int index = 0; index < Measured; index++)
        {
            long started = Stopwatch.GetTimestamp();
            await chat.SendAsync("цемент 1850");
            elapsed[index] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }

        Array.Sort(elapsed);
        double p95 = elapsed[(int)(Measured * 0.95)];
        Assert.True(
            p95 <= BudgetMs,
            string.Create(
                CultureInfo.InvariantCulture,
                $"p95 was {p95:F2} ms (median {elapsed[Measured / 2]:F2} ms, worst {elapsed[^1]:F2} ms), the budget is {BudgetMs:F0} ms"));
    }

    /// <summary>
    /// A07: an update inside a flow costs one write, not two and not a read-then-write. The count comes from the
    /// platform's own timer, so the same number is on <c>/metrics</c> in production.
    /// </summary>
    [DatabaseFact]
    public async Task AnUpdateInsideAFlowCostsOneWriteAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(AnUpdateInsideAFlowCostsOneWriteAsync));
        await chat.Drafts.LoadAsync(chat.Platform.Bots.Find, CancellationToken.None);
        await chat.StartFlowAsync();

        IOperationTimer timer = chat.Platform.Services.GetRequiredService<IOperationTimer>();
        int before = Writes(timer);

        // Twenty taps that stay on the same step: a photo where the step wants text is refused, the step is shown
        // again, and the draft is written through once for each of them.
        const int taps = 20;
        for (int index = 0; index < taps; index++)
        {
            await chat.PhotoAsync("file-1");
        }

        Assert.Equal(before + taps, Writes(timer));
    }

    private static int Writes(IOperationTimer timer) =>
        timer.Snapshot().FirstOrDefault(statistics => statistics.Operation == DraftStore.SaveOperation)?.Count ?? 0;
}
