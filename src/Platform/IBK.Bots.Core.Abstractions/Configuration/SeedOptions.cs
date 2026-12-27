namespace IBK.Bots.Core.Abstractions.Configuration;

/// <summary><c>Seed</c> (plan/05): data the first start writes into the database — today only the first admin.</summary>
public sealed class SeedOptions
{
    public const string SectionName = ConfigurationSections.Seed;

    public FirstAdminOptions FirstAdmin { get; set; } = new();
}

/// <summary>The owner, seeded as the first <c>admin</c> (plan/05): identified by phone and Telegram user id.</summary>
public sealed class FirstAdminOptions
{
    public string FullName { get; set; } = string.Empty;

    /// <summary>Phone in E.164 (<c>+380…</c>); personal data, kept out of the committed files.</summary>
    [Secret]
    public string Phone { get; set; } = string.Empty;

    public long TelegramUserId { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Phone) || TelegramUserId != 0 || !string.IsNullOrWhiteSpace(FullName);
}
