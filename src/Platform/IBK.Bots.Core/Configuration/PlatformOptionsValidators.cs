using System.Globalization;
using IBK.Bots.Core.Abstractions.Configuration;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Core.Configuration;

/// <summary>Human-message validators of the platform sections (plan/03 §4). Every failure names the key and the place to set it.</summary>
internal sealed class StorageOptionsValidator : IValidateOptions<StorageOptions>
{
    public ValidateOptionsResult Validate(string? name, StorageOptions options)
    {
        string key = $"{StorageOptions.SectionName}:{nameof(StorageOptions.DataDirectory)}";
        if (string.IsNullOrWhiteSpace(options.DataDirectory))
        {
            return ValidateOptionsResult.Fail(ConfigurationFailure.Missing(key, "the data directory (/data in the container)"));
        }

        return options.DataDirectory.IndexOfAny(Path.GetInvalidPathChars()) >= 0
            ? ValidateOptionsResult.Fail(ConfigurationFailure.Invalid(key, $"\"{options.DataDirectory}\" contains characters a path cannot have"))
            : ValidateOptionsResult.Success;
    }
}

/// <summary>All three roles must be named; when one connection string is given, the other two must be too (SECURITY: three roles).</summary>
internal sealed class DatabaseOptionsValidator : IValidateOptions<DatabaseOptions>
{
    public ValidateOptionsResult Validate(string? name, DatabaseOptions options)
    {
        // All three are required from part 04: the platform does not run without its database.
        List<string> failures = [];
        Check(nameof(DatabaseOptions.Migrations), options.Migrations, "the ibk_owner connection string (migrations)", failures);
        Check(nameof(DatabaseOptions.App), options.App, "the ibk_runtime connection string (the application)", failures);
        Check(nameof(DatabaseOptions.ReportsReadOnly), options.ReportsReadOnly, "the ibk_reports_ro connection string (reports)", failures);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void Check(string property, string value, string what, List<string> failures)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            failures.Add(ConfigurationFailure.Missing($"{DatabaseOptions.SectionName}:{property}", what));
        }
    }
}

internal sealed class BackupOptionsValidator : IValidateOptions<BackupOptions>
{
    public ValidateOptionsResult Validate(string? name, BackupOptions options)
    {
        List<string> failures = [];
        if (!TimeOnly.TryParseExact(options.Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            failures.Add(ConfigurationFailure.Invalid($"{BackupOptions.SectionName}:{nameof(BackupOptions.Time)}", "use HH:mm, e.g. 02:30"));
        }

        if (options.KeepDays is < 1 or > 365)
        {
            failures.Add(ConfigurationFailure.Invalid($"{BackupOptions.SectionName}:{nameof(BackupOptions.KeepDays)}", "must be between 1 and 365"));
        }

        if (options.KeepWeeks is < 1 or > 260)
        {
            failures.Add(ConfigurationFailure.Invalid($"{BackupOptions.SectionName}:{nameof(BackupOptions.KeepWeeks)}", "must be between 1 and 260"));
        }

        if (options.HasKey && !IsAes256Key(options.Key))
        {
            failures.Add(ConfigurationFailure.Invalid($"{BackupOptions.SectionName}:{nameof(BackupOptions.Key)}", "must be 32 random bytes in base64 (44 characters)"));
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsAes256Key(string value)
    {
        Span<byte> buffer = stackalloc byte[48];
        return Convert.TryFromBase64String(value.Trim(), buffer, out int written) && written == 32;
    }
}

internal sealed class AiOptionsValidator : IValidateOptions<AiOptions>
{
    private static readonly string[] PermissionModes = ["default", "acceptEdits", "plan", "auto", "dontAsk", "bypassPermissions"];

    private static readonly string[] ImageFallbackModes = ["WhenOcrLooksWeak", "Always", "Never"];

    public ValidateOptionsResult Validate(string? name, AiOptions options)
    {
        List<string> failures = [];
        // An empty executable path is not a mistake: it is how AI is switched off (plan/11 §4), and every module
        // then hears ai.disabled instead of a process that cannot start.
        if (options.Enabled && string.IsNullOrWhiteSpace(options.Model))
        {
            failures.Add(ConfigurationFailure.Missing($"{AiOptions.SectionName}:{nameof(AiOptions.Model)}", "a model alias (sonnet | haiku | opus)"));
        }

        if (options.TimeoutSeconds is < 10 or > 900)
        {
            failures.Add(ConfigurationFailure.Invalid($"{AiOptions.SectionName}:{nameof(AiOptions.TimeoutSeconds)}", "must be between 10 and 900 seconds"));
        }

        if (options.MaxTurns is < 1 or > 10)
        {
            failures.Add(ConfigurationFailure.Invalid($"{AiOptions.SectionName}:{nameof(AiOptions.MaxTurns)}", "must be between 1 and 10"));
        }

        if (!PermissionModes.Contains(options.PermissionMode.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            failures.Add(ConfigurationFailure.Invalid($"{AiOptions.SectionName}:{nameof(AiOptions.PermissionMode)}", $"one of: {string.Join(", ", PermissionModes)}"));
        }

        VisionOptions vision = options.Vision;
        string visionSection = $"{AiOptions.SectionName}:{nameof(AiOptions.Vision)}";
        if (vision.TimeoutSeconds is < 10 or > 600)
        {
            failures.Add(ConfigurationFailure.Invalid($"{visionSection}:{nameof(VisionOptions.TimeoutSeconds)}", "must be between 10 and 600 seconds"));
        }

        if (!string.IsNullOrWhiteSpace(vision.TesseractPath) && string.IsNullOrWhiteSpace(vision.Languages))
        {
            failures.Add(ConfigurationFailure.Missing($"{visionSection}:{nameof(VisionOptions.Languages)}", "the Tesseract languages (ukr+rus+eng)"));
        }

        foreach ((string property, string value) in new[]
        {
            (nameof(VisionOptions.ReceiptImageFallbackMode), vision.ReceiptImageFallbackMode),
            (nameof(VisionOptions.InvoiceImageFallbackMode), vision.InvoiceImageFallbackMode),
        })
        {
            if (!string.IsNullOrWhiteSpace(value) && !ImageFallbackModes.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                failures.Add(ConfigurationFailure.Invalid($"{visionSection}:{property}", $"one of: {string.Join(", ", ImageFallbackModes)}"));
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>Drive is optional (files wait in the buffer without it); when a root folder is given, the credentials file must be named too.</summary>
internal sealed class DriveOptionsValidator : IValidateOptions<DriveOptions>
{
    public ValidateOptionsResult Validate(string? name, DriveOptions options) =>
        options.IsConfigured && string.IsNullOrWhiteSpace(options.CredentialsPath)
            ? ValidateOptionsResult.Fail(ConfigurationFailure.Missing(
                $"{DriveOptions.SectionName}:{nameof(DriveOptions.CredentialsPath)}",
                "the path of the service-account JSON (e.g. /data/secrets/service-account.json)"))
            : ValidateOptionsResult.Success;
}

/// <summary>The first administrator is optional (seeded once); when started, phone and Telegram user id must both be present.</summary>
internal sealed class SeedOptionsValidator : IValidateOptions<SeedOptions>
{
    public ValidateOptionsResult Validate(string? name, SeedOptions options)
    {
        FirstAdminOptions admin = options.FirstAdmin;
        if (!admin.IsConfigured)
        {
            return ValidateOptionsResult.Success;
        }

        List<string> failures = [];
        const string prefix = $"{SeedOptions.SectionName}:{nameof(SeedOptions.FirstAdmin)}";
        if (string.IsNullOrWhiteSpace(admin.Phone) || admin.Phone[0] != '+' || admin.Phone.Length < 8 || !admin.Phone.Skip(1).All(char.IsAsciiDigit))
        {
            failures.Add(ConfigurationFailure.Invalid($"{prefix}:{nameof(FirstAdminOptions.Phone)}", "the owner's phone in E.164 form, e.g. +380501234567"));
        }

        if (admin.TelegramUserId <= 0)
        {
            failures.Add(ConfigurationFailure.Missing($"{prefix}:{nameof(FirstAdminOptions.TelegramUserId)}", "the owner's Telegram user id (a positive number)"));
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>
/// The Mini App (plan/20). An empty base address is the ordinary state before the domain exists and is not a failure — but an
/// address that is not HTTPS is, because Telegram will refuse to open it and the failure would otherwise be a button
/// that silently does nothing on somebody's phone.
/// </summary>
internal sealed class MiniAppOptionsValidator : IValidateOptions<MiniAppOptions>
{
    public ValidateOptionsResult Validate(string? name, MiniAppOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        string key = $"{MiniAppOptions.SectionName}:{nameof(MiniAppOptions.BaseUrl)}";
        if (options.BaseUrl.Length > 0)
        {
            if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out Uri? address))
            {
                return ValidateOptionsResult.Fail(
                    ConfigurationFailure.Invalid(key, $"\"{options.BaseUrl}\" is not an address"));
            }

            if (address.Scheme != Uri.UriSchemeHttps)
            {
                return ValidateOptionsResult.Fail(ConfigurationFailure.Invalid(
                    key,
                    $"\"{options.BaseUrl}\" is not HTTPS; Telegram opens a Mini App over HTTPS and nothing else"));
            }

            if (address.Query.Length > 0 || address.Fragment.Length > 0)
            {
                return ValidateOptionsResult.Fail(ConfigurationFailure.Invalid(
                    key,
                    $"\"{options.BaseUrl}\" carries a query or a fragment; it is the site's address, such as https://bots.example.com"));
            }
        }

        List<string> failures = [];
        Positive(nameof(MiniAppOptions.InitDataMaxAgeHours), options.InitDataMaxAgeHours, failures);
        Positive(nameof(MiniAppOptions.RequestsPerMinutePerUser), options.RequestsPerMinutePerUser, failures);
        Positive(nameof(MiniAppOptions.RequestsPerMinutePerAddress), options.RequestsPerMinutePerAddress, failures);
        Positive(nameof(MiniAppOptions.PageSize), options.PageSize, failures);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);

        static void Positive(string property, int value, List<string> failures)
        {
            if (value <= 0)
            {
                failures.Add(ConfigurationFailure.Invalid(
                    $"{MiniAppOptions.SectionName}:{property}",
                    $"{value.ToString(CultureInfo.InvariantCulture)} is not a count"));
            }
        }
    }
}
