using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data.Ai;
using IBK.Bots.Core.Localization;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Ai.Budget;

/// <summary>Why a call was refused, in numbers, for the ledger and the alert.</summary>
/// <param name="Scope">The module code, or <c>global</c>.</param>
/// <param name="Month"><c>yyyy-MM</c>, Kyiv.</param>
/// <param name="SpentUsd">What the scope has spent this month.</param>
/// <param name="LimitUsd">What it may.</param>
public sealed record BudgetExceeded(string Scope, string Month, decimal SpentUsd, decimal LimitUsd)
{
    public string Detail =>
        string.Create(CultureInfo.InvariantCulture, $"AI budget of {Scope} for {Month} is spent: ${SpentUsd:0.00} of ${LimitUsd:0.00}");
}

/// <summary>
/// The money rule (plan/11 §4): before a call, this month's spend of the module is compared with
/// <c>ai.budget_usd.&lt;module&gt;</c> and everybody's with <c>ai.budget_usd.global</c>; a limit of 0 means "count,
/// don't cap". Over either → the call is refused before a process exists, and the monitoring group hears about it
/// once per scope per month, not once per photo. The month is Kyiv's, like every other day boundary here; the sum
/// comes from the ledger itself, so a container restart forgets nothing and the next month starts at zero by itself.
/// </summary>
public sealed partial class AiBudget(AiRunStore runs, ISettings settings, IIncidentService incidents, IClock clock, ILogger<AiBudget> logger)
{
    /// <summary>The setting of everybody's limit together.</summary>
    public const string GlobalSetting = "ai.budget_usd.global";

    private readonly HashSet<string> _alerted = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>The key of a module's own limit; a module without one in the catalogue is uncapped on its own.</summary>
    public static string ModuleSetting(string moduleCode) => "ai.budget_usd." + moduleCode;

    /// <summary><see langword="null"/> when the call may go ahead; otherwise which limit stopped it.</summary>
    public async Task<BudgetExceeded?> CheckAsync(string moduleCode, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleCode);

        DateTimeOffset now = clock.UtcNow;
        DateTimeOffset monthStart = MonthStart(now);
        string month = Formats.Local(monthStart).ToString("yyyy-MM", CultureInfo.InvariantCulture);

        decimal moduleLimit = Limit(ModuleSetting(moduleCode));
        if (moduleLimit > 0)
        {
            decimal spent = await runs.SpendSinceAsync(monthStart, moduleCode, cancellationToken);
            if (spent >= moduleLimit)
            {
                return await ExceededAsync(new BudgetExceeded(moduleCode, month, spent, moduleLimit), cancellationToken);
            }
        }

        decimal globalLimit = Limit(GlobalSetting);
        if (globalLimit > 0)
        {
            decimal spent = await runs.SpendSinceAsync(monthStart, null, cancellationToken);
            if (spent >= globalLimit)
            {
                return await ExceededAsync(new BudgetExceeded("global", month, spent, globalLimit), cancellationToken);
            }
        }

        return null;
    }

    /// <summary>Midnight, Kyiv, on the first of the month the instant falls in — as an instant.</summary>
    public static DateTimeOffset MonthStart(DateTimeOffset instant)
    {
        DateTimeOffset local = Formats.Local(instant);
        return Formats.FromKyiv(new DateOnly(local.Year, local.Month, 1), TimeOnly.MinValue);
    }

    private decimal Limit(string key) =>
        settings.Describe(key) is null ? 0 : Math.Max(0, settings.Resolve<decimal>(key));

    private async Task<BudgetExceeded> ExceededAsync(BudgetExceeded exceeded, CancellationToken cancellationToken)
    {
        bool first;
        lock (_gate)
        {
            // One alert per scope per month; the set is small and forgotten with the process, which is the right lifetime.
            _alerted.RemoveWhere(entry => !entry.EndsWith(exceeded.Month, StringComparison.Ordinal));
            first = _alerted.Add(exceeded.Scope + "@" + exceeded.Month);
        }

        if (first)
        {
            LogExceeded(logger, exceeded.Scope, exceeded.Month, exceeded.SpentUsd, exceeded.LimitUsd);
            await incidents.RecordAsync(
                new AppError(CoreEvents.AiBudgetExceeded, ErrorLevel.Notice, exceeded.Detail),
                new IncidentContext(ModuleCode: exceeded.Scope == "global" ? ModuleCodes.Core : exceeded.Scope),
                cancellationToken);
        }

        return exceeded;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "AI budget of {Scope} for {Month} is spent: ${Spent:0.00} of ${Limit:0.00}; calls are refused until the limit is raised or the month turns")]
    private static partial void LogExceeded(ILogger logger, string scope, string month, decimal spent, decimal limit);
}
