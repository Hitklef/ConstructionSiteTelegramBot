using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Testing;

/// <summary>
/// A job whose behaviour the test writes: it counts its runs, it can be told to throw, and it can be told to take
/// long enough that a second worker has something to try to claim. Everything the scheduler promises is about what
/// happens around a handler, so the handler itself is the one part that has to be uninteresting.
/// </summary>
public sealed class TestJob(string kind, Func<JobContext, CancellationToken, Task>? body = null) : IJobHandler
{
    /// <summary>The kind the counting jobs use when a test needs only one.</summary>
    public const string Counting = "test.counting";

    /// <summary>The kind of a job that always throws.</summary>
    public const string Failing = "test.failing";

    public string Kind => kind;

    /// <summary>How many times it has been run, across every worker in the test.</summary>
    public int Runs => _runs;

    /// <summary>What each run was given; the payload and the attempt number, in the order they arrived.</summary>
    public List<JobContext> Contexts { get; } = [];

    private int _runs;

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _runs);
        lock (Contexts)
        {
            Contexts.Add(context);
        }

        if (body is not null)
        {
            await body(context, cancellationToken);
        }
    }

    /// <summary>A job that always fails, with a sentence a test can look for in <c>last_error</c>.</summary>
    public static TestJob ThatFails(string kind = Failing, string message = "the test asked it to fail") =>
        new(kind, (_, _) => throw new InvalidOperationException(message));
}

/// <summary>
/// A reminder kind the test controls: whether the thing is missing, and what pressing the button opens. It stands in
/// for <c>staffing_missing</c> of part 14, which is the only real one release 1 has.
/// </summary>
public sealed class TestReminderKind(
    string flowCode,
    Func<long, long?, DateOnly, bool>? missing = null,
    string code = TestReminderKind.DefaultCode,
    string moduleCode = ModuleCodes.Expenses) : IReminderKind
{
    public const string DefaultCode = "test.missing";

    /// <summary>The resource key of the line a reminder carries; <c>draft.expired</c> takes one argument, like a real one.</summary>
    public const string Text = "draft.expired";

    /// <summary>Who was asked, so a test can prove <c>only_if_missing</c> did not ask twice — or at all.</summary>
    public List<(long UserId, long? ObjectId, DateOnly Day)> Asked { get; } = [];

    public string Code => code;

    public string ModuleCode => moduleCode;

    public string TextKey => Text;

    public Task<bool> IsMissingAsync(long userId, long? objectId, DateOnly day, CancellationToken cancellationToken)
    {
        lock (Asked)
        {
            Asked.Add((userId, objectId, day));
        }

        return Task.FromResult(missing?.Invoke(userId, objectId, day) ?? true);
    }

    public FlowStart StartAction(long? objectId) => new(flowCode, objectId);
}

/// <summary>
/// A module that schedules a kind nobody handles — the mistake the startup check exists to catch (plan/10 §4, A03).
/// It is a whole module rather than a bare <see cref="JobDefinition"/> because that is how the mistake is actually
/// made: somebody adds a schedule to a module and forgets the handler.
/// </summary>
public sealed class SchedulingModule(string kind = SchedulingModule.UnhandledKind, string cron = "0 4 * * *") : IBotModule
{
    /// <summary>A kind no handler in this solution answers to, and none ever should.</summary>
    public const string UnhandledKind = "office.nobody_handles_this";

    public string Code => ModuleCodes.Office;

    public string CallbackPrefix => CallbackPrefixes.Office;

    public ModuleMenuEntry MenuEntry => new()
    {
        CaptionKey = SchedulingFlow.Menu,
        EntryFlowCode = SchedulingFlow.FlowCode,
        SortOrder = 9,
    };

    public IEnumerable<JobDefinition> RecurringJobs =>
        [new JobDefinition { Kind = kind, ModuleCode = ModuleCodes.Office, Cron = cron }];

    public void ConfigureServices(IServiceCollection services, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IFlow, SchedulingFlow>();
    }
}

/// <summary>The one flow <see cref="SchedulingModule"/> needs to be a module at all.</summary>
public sealed class SchedulingFlow : IFlow
{
    public const string FlowCode = "office.note";

    public const string Menu = "office.menu";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Office;

    public string MenuKey => Menu;

    public IReadOnlyList<IStep> Steps { get; } =
    [
        new TextStep("note", ModuleCodes.Office, "office.what", "note", Next: null),
    ];
}
