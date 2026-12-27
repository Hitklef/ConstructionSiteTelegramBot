using System.Resources;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Data.DependencyInjection;
using IBK.Bots.Core.Modules;
using IBK.Bots.Staffing.Application.Abstractions;
using IBK.Bots.Staffing.Infrastructure.Callbacks;
using IBK.Bots.Staffing.Infrastructure.Flows;
using IBK.Bots.Staffing.Infrastructure.Persistence;
using IBK.Bots.Staffing.Infrastructure.Reminders;
using IBK.Bots.Staffing.Infrastructure.Reports;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace IBK.Bots.Staffing.Infrastructure;

/// <summary>The codes this module raises (plan/06 §4); their texts live in <c>StaffingTexts.resx</c>.</summary>
public static class StaffingEvents
{
    /// <summary>A report was written for an object and a day.</summary>
    public const string Submitted = "staffing.submitted";

    /// <summary>A later report replaced an earlier one for the same object and day; both are kept.</summary>
    public const string Replaced = "staffing.replaced";

    /// <summary>The author took a report back inside the cancel window.</summary>
    public const string Cancelled = "staffing.cancelled";
}

/// <summary>
/// The Staffing module (plan/14): «хто працював на об'єкті» on the platform's engine. One flow, one callback prefix,
/// one status provider, one reminder kind — the first in the system — three report functions, its texts, its events
/// and its schema. Nothing here talks to Telegram, a database or a process directly.
/// </summary>
public sealed class StaffingModule : IBotModule
{
    public string Code => ModuleCodes.Staffing;

    public string CallbackPrefix => CallbackPrefixes.Staffing;

    public ModuleMenuEntry MenuEntry => new()
    {
        CaptionKey = StaffingTexts.Menu,
        EntryFlowCode = ReportFlow.FlowCode,
        Roles = [RoleCodes.Foreman],
        SortOrder = 2,
    };

    public IEnumerable<EventDefinition> Events =>
    [
        Event(StaffingEvents.Submitted, ErrorLevel.Info),
        Event(StaffingEvents.Replaced, ErrorLevel.Info),
        Event(StaffingEvents.Cancelled, ErrorLevel.Info),
    ];

    public IEnumerable<ResourceManager> Texts => [StaffingTexts.Resources];

    /// <summary>
    /// The three reports of plan/14 §4, with the questions part 19 asks before each one runs. The questions are in
    /// the order of the function's arguments, because that is how the engine passes them; a <c>date_range</c> is one
    /// question and two arguments. "Від першого запису" is measured where this module keeps its days.
    /// </summary>
    public IEnumerable<ReportDefinition> Reports =>
    [
        new ReportDefinition
        {
            Code = "staffing.by_day",
            ModuleCode = ModuleCodes.Staffing,
            NameKey = "staffing.report.by_day",
            FunctionName = StaffingReportFunctions.ByDay,
            AllowedRoles = [RoleCodes.Office, RoleCodes.Admin],
            SortOrder = 1,
            Parameters =
            [
                new ReportParameter { Code = "date", Type = ReportParameterTypes.Date, DefaultRule = ReportDefaultRules.Today, SortOrder = 1 },
                new ReportParameter { Code = "objects", Type = ReportParameterTypes.ObjectMulti, Required = false, DefaultRule = ReportDefaultRules.All, SortOrder = 2 },
            ],
        },
        new ReportDefinition
        {
            Code = "staffing.by_object",
            ModuleCode = ModuleCodes.Staffing,
            NameKey = "staffing.report.by_object",
            FunctionName = StaffingReportFunctions.ByObject,
            AllowedRoles = [RoleCodes.Office, RoleCodes.Admin],
            SortOrder = 2,
            Parameters =
            [
                new ReportParameter
                {
                    Code = "period",
                    Type = ReportParameterTypes.DateRange,
                    DefaultRule = ReportDefaultRules.CurrentMonth,
                    SortOrder = 1,
                    Source = WorkDates,
                },
                new ReportParameter { Code = "objects", Type = ReportParameterTypes.ObjectMulti, Required = false, DefaultRule = ReportDefaultRules.All, SortOrder = 2 },
                new ReportParameter
                {
                    Code = "foremen",
                    Type = ReportParameterTypes.ForemanMulti,
                    Required = false,
                    DefaultRule = ReportDefaultRules.All,
                    SortOrder = 3,
                    DependsOn = "objects",
                },
            ],
        },
        new ReportDefinition
        {
            Code = "staffing.audit",
            ModuleCode = ModuleCodes.Staffing,
            NameKey = "staffing.report.audit",
            FunctionName = StaffingReportFunctions.Audit,
            AllowedRoles = [RoleCodes.Admin],
            SortOrder = 3,
            Parameters =
            [
                new ReportParameter
                {
                    Code = "period",
                    Type = ReportParameterTypes.DateRange,
                    DefaultRule = ReportDefaultRules.CurrentMonth,
                    SortOrder = 1,
                    Source = WorkDates,
                },
                new ReportParameter { Code = "objects", Type = ReportParameterTypes.ObjectMulti, Required = false, DefaultRule = ReportDefaultRules.All, SortOrder = 2 },
            ],
        },
    ];

    /// <summary>Where this module keeps the day a record is about, for the date defaults of part 19.</summary>
    private static ReportDateSource WorkDates { get; } = new(StaffingDbContext.Schema, "reports", "work_date");

    public Type? DbContextType => typeof(StaffingDbContext);

    public void ConfigureServices(IServiceCollection services, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddMigratableContext<StaffingDbContext>();
        services.TryAddSingleton<IReportStore, ReportStore>();
        services.TryAddSingleton<ReportCards>();
        services.TryAddSingleton<ReportService>();
        services.AddSingleton<IFlow, ReportFlow>();
        services.AddSingleton<ICallbackHandler, StaffingCallbackHandler>();
        services.AddSingleton<IProcessingStatusProvider, StaffingStatusProvider>();
        services.AddSingleton<IReminderKind, StaffingMissing>();
    }

    /// <summary>
    /// A module's texts are registered under its code and looked up by that prefix, so its event texts are
    /// <c>staffing.event.&lt;name&gt;</c> and <c>staffing.monitoring.&lt;name&gt;</c> rather than the platform's
    /// <c>event.core.*</c> shape (the decision of part 13; the catalogue reads whatever keys the definition names).
    /// </summary>
    private static EventDefinition Event(string code, ErrorLevel level, bool needsHuman = false)
    {
        string name = code[(ModuleCodes.Staffing.Length + 1)..];
        return new EventDefinition(code, level, ModuleCodes.Staffing, "staffing.event." + name, "staffing.monitoring." + name, needsHuman);
    }
}

/// <summary>The module's resource file (<c>StaffingTexts.resx</c> and its two translations); every key starts with <c>staffing.</c>.</summary>
public static class StaffingTexts
{
    public const string Menu = "staffing.menu";

    public static ResourceManager Resources { get; } =
        new("IBK.Bots.Staffing.Infrastructure.Localization.StaffingTexts", typeof(StaffingTexts).Assembly);
}
