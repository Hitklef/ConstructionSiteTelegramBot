using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Data.Migrations;

namespace IBK.Bots.Core.Reports;

/// <summary>
/// The platform's own three reports (plan/19 §4). They are declared here rather than by a module because they are
/// about the platform: an incident anybody can quote by code, what each module recorded on a day, and who is in the
/// middle of a conversation right now. They are also the engine's first customers — everything a module's report
/// will need in part 22 is exercised by these three before any module asks for it.
/// </summary>
public static class CoreReports
{
    /// <summary>Where "від першого запису" is measured for the platform's own log.</summary>
    private static ReportDateSource LogDays { get; } = new(Data.CoreDbContext.SchemaName, "app_log", "at");

    public static IReadOnlyList<ReportDefinition> All { get; } =
    [
        new ReportDefinition
        {
            Code = "core_incident",
            ModuleCode = ModuleCodes.Core,
            NameKey = "core.report.incident",
            DescriptionKey = "core.report.incident.about",
            FunctionName = CoreReportFunctions.Incident,
            AllowedRoles = [RoleCodes.Admin],
            RowLimit = 200,
            SortOrder = 1,
            Parameters =
            [
                new ReportParameter
                {
                    Code = "code",
                    Type = ReportParameterTypes.IncidentCode,
                    HintKey = "core.report.incident.code",
                    SortOrder = 1,
                },
            ],
        },
        new ReportDefinition
        {
            Code = "core_records_by_day",
            ModuleCode = ModuleCodes.Core,
            NameKey = "core.report.records_by_day",
            DescriptionKey = "core.report.records_by_day.about",
            FunctionName = CoreReportFunctions.RecordsByDay,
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
                    Source = LogDays,
                },
                new ReportParameter
                {
                    Code = "objects",
                    Type = ReportParameterTypes.ObjectMulti,
                    Required = false,
                    DefaultRule = ReportDefaultRules.All,
                    SortOrder = 2,
                },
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
            Code = "core_drafts",
            ModuleCode = ModuleCodes.Core,
            NameKey = "core.report.drafts",
            DescriptionKey = "core.report.drafts.about",
            FunctionName = CoreReportFunctions.Drafts,
            AllowedRoles = [RoleCodes.Admin],
            RowLimit = 500,
            SortOrder = 3,
            Parameters =
            [
                new ReportParameter
                {
                    Code = "foremen",
                    Type = ReportParameterTypes.ForemanMulti,
                    Required = false,
                    DefaultRule = ReportDefaultRules.All,
                    SortOrder = 1,
                },
            ],
        },
    ];
}
