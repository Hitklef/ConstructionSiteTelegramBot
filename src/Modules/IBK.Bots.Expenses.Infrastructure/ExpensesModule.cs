using System.Resources;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Data.DependencyInjection;
using IBK.Bots.Core.Modules;
using IBK.Bots.Expenses.Application.Abstractions;
using IBK.Bots.Expenses.Infrastructure.Callbacks;
using IBK.Bots.Expenses.Infrastructure.Flows;
using IBK.Bots.Expenses.Infrastructure.Persistence;
using IBK.Bots.Expenses.Infrastructure.Recognition;
using IBK.Bots.Expenses.Infrastructure.Submissions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace IBK.Bots.Expenses.Infrastructure;

/// <summary>The codes this module raises (plan/06 §4); their texts live in <c>ExpensesTexts.resx</c>.</summary>
public static class ExpensesEvents
{
    /// <summary>Records were written from a submission.</summary>
    public const string Written = "expenses.written";

    /// <summary>A record or a whole submission was cancelled by the person.</summary>
    public const string Cancelled = "expenses.cancelled";

    /// <summary>A photo could not be read as a receipt; the person was told what to send instead.</summary>
    public const string Unrecognized = "expenses.unrecognized";

    /// <summary>Recognition failed for a technical reason after every attempt; the person got a code.</summary>
    public const string Failed = "expenses.failed";
}

/// <summary>The job kinds this module owns (plan/10 §4).</summary>
public static class ExpensesJobs
{
    /// <summary>Reads one submission with the platform's vision and AI and tells the person (heavy).</summary>
    public const string ProcessSubmission = "expenses.process_submission";

    /// <summary>Forgets duplicate-guard rows older than <c>receipt.duplicate_window_days</c>; nightly.</summary>
    public const string ReceiptIndexPurge = "expenses.receipt_index_purge";
}

/// <summary>
/// The Expenses module (plan/13): recording expenses on the platform's engine, schema and jobs. It
/// contributes one flow, one callback prefix, one status provider, two job handlers, its texts, its events and its
/// schema — and nothing that talks to Telegram, a database or a process directly.
/// </summary>
public sealed class ExpensesModule : IBotModule
{
    public string Code => ModuleCodes.Expenses;

    public string CallbackPrefix => CallbackPrefixes.Expenses;

    public ModuleMenuEntry MenuEntry => new()
    {
        CaptionKey = ExpensesTexts.Menu,
        EntryFlowCode = RecordFlow.FlowCode,
        Roles = [RoleCodes.Foreman],
        SortOrder = 1,
    };

    public IEnumerable<EventDefinition> Events =>
    [
        Event(ExpensesEvents.Written, ErrorLevel.Info),
        Event(ExpensesEvents.Cancelled, ErrorLevel.Info),
        Event(ExpensesEvents.Unrecognized, ErrorLevel.Info),
        Event(ExpensesEvents.Failed, ErrorLevel.Error, needsHuman: true),
    ];

    public IEnumerable<ResourceManager> Texts => [ExpensesTexts.Resources];

    public IEnumerable<JobDefinition> RecurringJobs =>
    [
        new JobDefinition { Kind = ExpensesJobs.ReceiptIndexPurge, ModuleCode = ModuleCodes.Expenses, Cron = "20 4 * * *" },
    ];

    public Type? DbContextType => typeof(ExpensesDbContext);

    public void ConfigureServices(IServiceCollection services, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddMigratableContext<ExpensesDbContext>();
        services.TryAddSingleton<ISubmissionStore, SubmissionStore>();
        services.TryAddSingleton<RecordStore>();
        services.TryAddSingleton<IRecordStore>(static provider => provider.GetRequiredService<RecordStore>());
        services.TryAddSingleton<IReceiptIndex>(static provider => provider.GetRequiredService<RecordStore>());
        services.TryAddSingleton<IExpenseRecognition, ExpenseRecognition>();
        services.AddSingleton<IAiTaskDescriptor>(RecognitionTask.ParseText);
        services.AddSingleton<IAiTaskDescriptor>(RecognitionTask.ExtractReceipt);
        services.TryAddSingleton<ExpenseCards>();
        services.TryAddSingleton<SubmissionService>();
        services.AddSingleton<IFlow, RecordFlow>();
        services.AddSingleton<IFlow, FixNameFlow>();
        services.AddSingleton<IFlow, FixDateFlow>();
        services.AddSingleton<IFlow, FixPhotoFlow>();
        services.AddSingleton<IFlow, AnswerFlow>();
        services.AddSingleton<ICallbackHandler, ExpensesCallbackHandler>();
        services.AddSingleton<IProcessingStatusProvider, ExpensesStatusProvider>();
        services.AddSingleton<IJobHandler, SubmissionJob>();
        services.AddSingleton<IJobHandler, ReceiptIndexPurgeJob>();
    }

    /// <summary>
    /// A module's texts are registered under its code and looked up by that prefix (<c>Texts.Register</c>), so its
    /// event texts are <c>expenses.event.&lt;name&gt;</c> and <c>expenses.monitoring.&lt;name&gt;</c> rather than the
    /// platform's <c>event.core.*</c> shape — the catalogue reads whatever keys the definition names.
    /// </summary>
    private static EventDefinition Event(string code, ErrorLevel level, bool needsHuman = false)
    {
        string name = code[(ModuleCodes.Expenses.Length + 1)..];
        return new EventDefinition(code, level, ModuleCodes.Expenses, "expenses.event." + name, "expenses.monitoring." + name, needsHuman);
    }
}

/// <summary>The module's resource file (<c>ExpensesTexts.resx</c> and its two translations); every key starts with <c>expenses.</c>.</summary>
public static class ExpensesTexts
{
    public const string Menu = "expenses.menu";

    public static ResourceManager Resources { get; } =
        new("IBK.Bots.Expenses.Infrastructure.Localization.ExpensesTexts", typeof(ExpensesTexts).Assembly);
}
