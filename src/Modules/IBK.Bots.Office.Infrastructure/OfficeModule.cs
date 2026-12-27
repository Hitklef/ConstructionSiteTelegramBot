using System.Resources;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Modules;
using IBK.Bots.Office.Application.Abstractions;
using IBK.Bots.Office.Infrastructure.Callbacks;
using IBK.Bots.Office.Infrastructure.Flows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace IBK.Bots.Office.Infrastructure;

/// <summary>The codes this module raises (plan/06 §4); their texts live in <c>OfficeTexts.resx</c>.</summary>
public static class OfficeEvents
{
    /// <summary>The daily digest was sent to the office (raised by the job since 2026-10-02; <c>office.opened</c>, catalogued and never raised, was dropped then — an Info line per opened card would have reached the monitoring group).</summary>
    public const string Digest = "office.digest";
}

/// <summary>The background work of this module.</summary>
public static class OfficeJobs
{
    /// <summary>«проведено N, відхилено M, чекають K» — once a day, to everybody of the role.</summary>
    public const string Digest = "office.digest";
}

/// <summary>
/// The Office module (plan/17): what the ПТО used to do in a spreadsheet, as screens. Its whole design is in one
/// sentence — **it is a viewer**. It owns no table, ships no migration and names no other module: the queue is
/// Core's list of approvals, each card is drawn by whichever module asked for the decision, and the actions beside
/// the queue («позначити замовленим», «ручна поставка», «відомість») are that module's operations, discovered
/// through the registry of part 09 and started as ordinary flows. Add a fourth module tomorrow and these screens
/// show its decisions without a line changing here.
/// </summary>
public sealed class OfficeModule : IBotModule
{
    public string Code => ModuleCodes.Office;

    public string CallbackPrefix => CallbackPrefixes.Office;

    /// <summary>
    /// Only the office sees it. The caption carries no count: the menu parser matches a press against exactly the
    /// resource key a button was declared with, in all three languages, so a caption that changes with the queue
    /// would stop being recognisable. The number is the first line of the queue screen, which is where it is read.
    /// </summary>
    public ModuleMenuEntry MenuEntry => new()
    {
        CaptionKey = OfficeTexts.Menu,
        EntryFlowCode = ReviewFlow.FlowCode,
        Roles = [RoleCodes.Office],
        SortOrder = 10,
    };

    public IEnumerable<EventDefinition> Events =>
    [
        Event(OfficeEvents.Digest, ErrorLevel.Info),
    ];

    public IEnumerable<ResourceManager> Texts => [OfficeTexts.Resources];

    /// <summary>The cron is a fallback: the handler's own <c>NextRun</c> puts it at <c>monitoring.digest_time</c>.</summary>
    public IEnumerable<JobDefinition> RecurringJobs =>
    [
        new JobDefinition { Kind = OfficeJobs.Digest, ModuleCode = ModuleCodes.Office, Cron = "0 18 * * *" },
    ];

    /// <summary>None: the office reads other modules' tables through their own code, and writes none of its own.</summary>
    public Type? DbContextType => null;

    public void ConfigureServices(IServiceCollection services, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IPendingDecisions, ReviewQueue>();
        services.TryAddSingleton<OfficeCards>();
        services.AddSingleton<IFlow, ReviewFlow>();
        services.AddSingleton<ICallbackHandler, OfficeCallbackHandler>();
        services.AddSingleton<IJobHandler, OfficeDigestJob>();

        // 📈 Звіти: the platform's own reports flow, offered from this module's sub-menu (part 19).
        services.AddSingleton<IModuleOperation, Operations.ReportsOperation>();
    }

    private static EventDefinition Event(string code, ErrorLevel level, bool needsHuman = false)
    {
        string name = code[(ModuleCodes.Office.Length + 1)..];
        return new EventDefinition(code, level, ModuleCodes.Office, "office.event." + name, "office.monitoring." + name, needsHuman);
    }
}

/// <summary>This module's resource keys that other code needs by name.</summary>
public static class OfficeTexts
{
    public const string Menu = "office.menu";

    public static ResourceManager Resources { get; } =
        new("IBK.Bots.Office.Infrastructure.Localization.OfficeTexts", typeof(OfficeTexts).Assembly);
}
