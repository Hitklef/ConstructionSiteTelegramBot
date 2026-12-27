using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Modules;

namespace IBK.Bots.Core.Reports;

/// <summary>
/// Every report this process knows about, checked once while the host is composed (plan/19 §4): the ones the
/// registered modules declare, plus the service reports Core declares about itself. It is the same idea as
/// <see cref="ModuleRegistry"/> and for the same reason — a report is a name, a function and a list of questions,
/// and every way those three can disagree is a bug whose symptom is a person pressing ▶ and getting an error from
/// PostgreSQL. A process that refuses to start says instead which report, which parameter and what is wrong with it.
/// <para>
/// The checks are deliberately about shape and never about the database: whether the function exists is answered by
/// the migration that ships it, and whether it returns anything is answered when somebody runs it.
/// </para>
/// </summary>
public sealed class ReportCatalog
{
    /// <summary>The schema every report function lives in (DB_SCHEMA §5); a definition pointing elsewhere is refused.</summary>
    public const string FunctionSchema = "reports";

    private readonly Dictionary<string, ReportDefinition> _byCode = new(StringComparer.Ordinal);

    public ReportCatalog(ModuleRegistry modules, IEnumerable<ReportDefinition> serviceReports)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(serviceReports);

        foreach (ReportDefinition definition in modules.All.SelectMany(static module => module.Reports).Concat(serviceReports))
        {
            Check(definition, modules);
            if (!_byCode.TryAdd(definition.Code, definition))
            {
                throw new InvalidOperationException(
                    $"Two reports are declared as \"{definition.Code}\": one by module \"{_byCode[definition.Code].ModuleCode}\" and one by \"{definition.ModuleCode}\".");
            }
        }
    }

    /// <summary>Every declared report, module order first and each module's <c>SortOrder</c> within it.</summary>
    public IReadOnlyList<ReportDefinition> All =>
        [.. _byCode.Values.OrderBy(static report => report.ModuleCode, StringComparer.Ordinal).ThenBy(static report => report.SortOrder)];

    public ReportDefinition? Find(string? code) => code is null ? null : _byCode.GetValueOrDefault(code);

    /// <summary>
    /// What a person of these roles may run. A definition with no <c>AllowedRoles</c> is open to everybody the
    /// owning module is open to, which the menu has already decided by the time this is asked.
    /// </summary>
    public IReadOnlyList<ReportDefinition> For(IReadOnlyCollection<string> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        return [.. All.Where(report => report.AllowedRoles.Count == 0 || report.AllowedRoles.Any(role => roles.Contains(role)))];
    }

    private static void Check(ReportDefinition definition, ModuleRegistry modules)
    {
        ArgumentNullException.ThrowIfNull(definition);

        if (definition.ModuleCode != ModuleCodes.Core && modules.Find(definition.ModuleCode) is null)
        {
            throw new InvalidOperationException(
                $"The report \"{definition.Code}\" says it belongs to module \"{definition.ModuleCode}\", which is not registered in this process.");
        }

        if (!definition.FunctionName.StartsWith(FunctionSchema + ".", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The report \"{definition.Code}\" names the function \"{definition.FunctionName}\"; every report function lives in the \"{FunctionSchema}\" schema (DB_SCHEMA §5).");
        }

        foreach (string role in definition.AllowedRoles.Where(static role => !RoleCodes.IsKnown(role)))
        {
            throw new InvalidOperationException($"The report \"{definition.Code}\" is allowed to the role \"{role}\", which this platform does not have.");
        }

        if (definition.RowLimit <= 0)
        {
            throw new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"The report \"{definition.Code}\" has a row limit of {definition.RowLimit}; a report that may return nothing is not a report."));
        }

        CheckParameters(definition);
    }

    private static void CheckParameters(ReportDefinition definition)
    {
        if (definition.Parameters.Count > ModuleContributions.Limit)
        {
            throw new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"The report \"{definition.Code}\" asks {definition.Parameters.Count} questions; that is a form, not a filter."));
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        HashSet<string> kinds = new(StringComparer.Ordinal);
        foreach (ReportParameter parameter in definition.Parameters.OrderBy(static parameter => parameter.SortOrder))
        {
            if (!ReportParameterTypes.IsKnown(parameter.Type))
            {
                throw new InvalidOperationException(
                    $"The parameter \"{parameter.Code}\" of report \"{definition.Code}\" is of type \"{parameter.Type}\", which the wizard has no screen for.");
            }

            if (parameter.DefaultRule is not null && !ReportDefaultRules.IsKnown(parameter.DefaultRule))
            {
                throw new InvalidOperationException(
                    $"The parameter \"{parameter.Code}\" of report \"{definition.Code}\" defaults by the rule \"{parameter.DefaultRule}\", which nothing resolves.");
            }

            if ((parameter.Type == ReportParameterTypes.Enum) != (parameter.Options.Count > 0))
            {
                throw new InvalidOperationException(
                    $"The parameter \"{parameter.Code}\" of report \"{definition.Code}\" is of type \"{parameter.Type}\" — only an \"{ReportParameterTypes.Enum}\" has options, and it must have some.");
            }

            if (!seen.Add(parameter.Code))
            {
                throw new InvalidOperationException($"The report \"{definition.Code}\" asks twice for \"{parameter.Code}\".");
            }

            // One question of a kind: the wizard's screens are keyed by the kind of question, and the engine cuts its
            // path back to a step already on it (plan/08 §4), so a second question of the same kind would answer ◀️
            // with the screen before the first. Refused here, at the start, rather than found by the first ◀️ (2026-10-02).
            if (!kinds.Add(parameter.Type))
            {
                throw new InvalidOperationException(
                    $"The report \"{definition.Code}\" asks two questions of the kind \"{parameter.Type}\" (\"{parameter.Code}\"); the wizard has one screen per kind.");
            }

            // A dependency may only point backwards: the answer it narrows by has to have been given already, and a
            // wizard that walked its questions in a different order than it checks them would be a puzzle to debug.
            if (parameter.DependsOn is { } dependency && !seen.Contains(dependency))
            {
                throw new InvalidOperationException(
                    $"The parameter \"{parameter.Code}\" of report \"{definition.Code}\" narrows by \"{dependency}\", which is not one of the questions asked before it.");
            }
        }
    }
}
