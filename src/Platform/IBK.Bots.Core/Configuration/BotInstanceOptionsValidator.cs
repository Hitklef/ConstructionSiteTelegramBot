using System.Text.RegularExpressions;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Core.Configuration;

/// <summary>
/// Validates one resolved bot instance. A disabled instance is not checked (its values are irrelevant); an enabled one
/// needs a well-formed token, at least one module code and its monitoring group.
/// </summary>
internal sealed partial class BotInstanceOptionsValidator : IValidateOptions<BotInstanceOptions>
{
    public ValidateOptionsResult Validate(string? name, BotInstanceOptions options)
    {
        if (string.IsNullOrEmpty(name))
        {
            return ValidateOptionsResult.Skip;
        }

        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        string prefix = ConfigurationSections.BotInstance(name);
        List<string> failures = [];

        if (string.IsNullOrWhiteSpace(options.Token))
        {
            failures.Add(ConfigurationFailure.Missing($"{prefix}:{nameof(BotInstanceOptions.Token)}", "the BotFather token of this bot"));
        }
        else if (!BotToken().IsMatch(options.Token.Trim()))
        {
            failures.Add(ConfigurationFailure.Invalid($"{prefix}:{nameof(BotInstanceOptions.Token)}", "a BotFather token looks like 123456789:AAF…; check for spaces or quotes"));
        }

        if (options.Modules.Count == 0)
        {
            failures.Add(ConfigurationFailure.Missing($"{prefix}:{nameof(BotInstanceOptions.Modules)}", "the module codes this bot exposes, e.g. [\"expenses\"]"));
        }
        else
        {
            foreach (string code in options.Modules.Where(static code => !ModuleCode().IsMatch(code)))
            {
                failures.Add(ConfigurationFailure.Invalid($"{prefix}:{nameof(BotInstanceOptions.Modules)}", $"module code \"{code}\" must be lower case letters, digits or '-' (expenses, staffing, materials, office, admin)"));
            }

            // A code the platform does not know is a configuration mistake, named here; until 2026-10-02 it reached
            // the registry seeder as a foreign-key violation and the Host exited 2 with a database error.
            foreach (string code in options.Modules.Where(static code => ModuleCode().IsMatch(code) && (!ModuleCodes.IsKnown(code) || code == ModuleCodes.Core)))
            {
                failures.Add(ConfigurationFailure.Invalid($"{prefix}:{nameof(BotInstanceOptions.Modules)}", $"module code \"{code}\" is not a module of this build (expenses, staffing, materials, office, admin)"));
            }

            if (options.Modules.Distinct(StringComparer.Ordinal).Count() != options.Modules.Count)
            {
                failures.Add(ConfigurationFailure.Invalid($"{prefix}:{nameof(BotInstanceOptions.Modules)}", "a module is listed twice"));
            }
        }

        if (options.MonitoringChatId == 0)
        {
            failures.Add(ConfigurationFailure.Missing($"{prefix}:{nameof(BotInstanceOptions.MonitoringChatId)}", "the id of the monitoring group (negative for groups, e.g. -1001234567890)"));
        }

        PollingOptions polling = options.Polling;
        string pollingPrefix = $"{prefix}:{nameof(BotInstanceOptions.Polling)}";
        if (polling.TimeoutSeconds is < 1 or > 120)
        {
            failures.Add(ConfigurationFailure.Invalid($"{pollingPrefix}:{nameof(PollingOptions.TimeoutSeconds)}", "must be between 1 and 120 seconds"));
        }

        if (polling.Limit is < 1 or > 100)
        {
            failures.Add(ConfigurationFailure.Invalid($"{pollingPrefix}:{nameof(PollingOptions.Limit)}", "must be between 1 and 100 updates"));
        }

        if (polling.RetryDelaySeconds is < 1 or > 300)
        {
            failures.Add(ConfigurationFailure.Invalid($"{pollingPrefix}:{nameof(PollingOptions.RetryDelaySeconds)}", "must be between 1 and 300 seconds"));
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    [GeneratedRegex(@"^\d{5,}:[A-Za-z0-9_-]{20,}$")]
    private static partial Regex BotToken();

    [GeneratedRegex(@"^[a-z][a-z0-9-]*$")]
    private static partial Regex ModuleCode();
}
