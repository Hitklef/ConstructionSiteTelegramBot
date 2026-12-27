using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Data;
using IBK.Bots.Core.Data.Entities;
using IBK.Bots.Core.Data.Seeding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Reports;

/// <summary>
/// DB_SCHEMA §7 / plan/19 §4: the declared reports and their questions, written into <c>core.reports</c> and
/// <c>core.report_parameters</c> on every start. The code is the source of truth for what a report is; the database
/// is where an administrator's one decision about it lives, and that decision — <c>is_active</c> — is the single
/// column this seeder reads and never writes.
/// <para>
/// A report whose code is no longer declared is left exactly as it is. This process may have been started with a
/// subset of the modules (a second bot, a test host), and a deployment that quietly deactivated another bot's
/// reports would be a fault nobody could explain. Removing a report is a migration, on purpose.
/// </para>
/// </summary>
public sealed partial class ReportRegistry(ReportCatalog catalog, IClock clock, ILogger<ReportRegistry> logger) : IDataSeeder
{
    /// <summary>After the registry (0) — a report names a module — and after the roles (10), which it names back.</summary>
    public int Order => 15;

    public async Task SeedAsync(ISeedingSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        CoreDbContext context = session.Context<CoreDbContext>();

        Dictionary<string, ReportDefinitionRow> existing = await context.Reports
            .Include(report => report.Parameters)
            .ToDictionaryAsync(static report => report.Code, StringComparer.Ordinal, cancellationToken);

        int added = 0;
        foreach (ReportDefinition definition in catalog.All)
        {
            if (!existing.TryGetValue(definition.Code, out ReportDefinitionRow? row))
            {
                row = new ReportDefinitionRow
                {
                    Code = definition.Code,
                    ModuleCode = definition.ModuleCode,
                    NameKey = definition.NameKey,
                    FunctionName = definition.FunctionName,
                };
                context.Reports.Add(row);
                added++;
            }

            row.ModuleCode = definition.ModuleCode;
            row.NameKey = definition.NameKey;
            row.DescriptionKey = definition.DescriptionKey;
            row.FunctionName = definition.FunctionName;
            row.SortOrder = definition.SortOrder;
            row.AllowedRoles = [.. definition.AllowedRoles];
            row.RowLimit = definition.RowLimit;
            row.UpdatedAt = clock.UtcNow;

            Synchronise(context, row, definition);
        }

        await context.SaveChangesAsync(cancellationToken);
        LogSeeded(logger, catalog.All.Count, added);
    }

    /// <summary>
    /// The questions follow the definition exactly: a new one is inserted, a changed one updated, and one the code
    /// stopped asking is removed — which is why <c>report_parameters</c> carries no delete guard (<see cref="CoreDbContext.UnprotectedTables"/>).
    /// </summary>
    private static void Synchronise(CoreDbContext context, ReportDefinitionRow row, ReportDefinition definition)
    {
        HashSet<string> declared = [.. definition.Parameters.Select(static parameter => parameter.Code)];
        foreach (ReportParameterRow gone in row.Parameters.Where(parameter => !declared.Contains(parameter.Code)).ToList())
        {
            row.Parameters.Remove(gone);
            context.ReportParameters.Remove(gone);
        }

        foreach (ReportParameter parameter in definition.Parameters)
        {
            ReportParameterRow? target = row.Parameters.FirstOrDefault(candidate => candidate.Code == parameter.Code);
            if (target is null)
            {
                target = new ReportParameterRow { Code = parameter.Code, Type = parameter.Type };
                row.Parameters.Add(target);
            }

            target.Type = parameter.Type;
            target.Required = parameter.Required;
            target.DefaultRule = parameter.DefaultRule;
            target.HintKey = parameter.HintKey;
            target.SortOrder = parameter.SortOrder;
            target.DependsOn = parameter.DependsOn;
            target.Options = ReportParameterOptions.Write(parameter);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Report definitions seeded: {Total} declared, {Added} new")]
    private static partial void LogSeeded(ILogger logger, int total, int added);
}
