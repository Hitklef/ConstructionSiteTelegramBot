using IBK.Bots.Admin.Infrastructure;
using IBK.Bots.Admin.Infrastructure.Callbacks;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Modules;
using IBK.Bots.Staffing.Infrastructure;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Admin.Tests.Contracts;

/// <summary>
/// The security contract of part 24 against the admin module (plan/18 §7, SECURITY §8). This is the module the
/// contract matters most for: every button on the panel changes master data, and the person the contract acts as is
/// a foreman. Nothing here is about a stranger guessing a payload — it is about a colleague who has the bot, knows
/// what the buttons are called, and is not an administrator.
/// </summary>
public sealed class AdminModuleSecurityContractTests : SecurityContractTests<AdminModule>
{
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "ibk-admin-tests", Guid.NewGuid().ToString("N"));

    protected override AdminModule CreateModule() => new();

    protected override void ConfigurePlatform(IServiceCollection services) =>
        AdminHarness.Configure(services, new FakeAiRuntime(), _dataDirectory);

    /// <summary>The panel administers other modules, so one is registered beside it — access and reminders need a subject.</summary>
    protected override IReadOnlyList<IBotModule> Companions => [new StaffingModule()];

    /// <summary>
    /// The one press this module really parses, aimed at somebody else: letting go of their conversation — plus the
    /// shapes a forged payload could take.
    /// </summary>
    protected override IReadOnlyList<string> ForgedCallbacks =>
    [
        AdminCallbacks.Reset(OtherForemanId),
        AdminCallbacks.Reset(987_654_321),
        "ad:reset:not-a-number",
        "ad:invite:1",
        "ad:monitor:1",
    ];

    /// <summary>The id of the other foreman, learned when the fixture arranges the run.</summary>
    private long OtherForemanId { get; set; } = 987_654_320;

    protected override Task ArrangeAsync(MasterDataHarness platform, UserInfo foreman, UserInfo other, ObjectInfo site)
    {
        ArgumentNullException.ThrowIfNull(other);

        OtherForemanId = other.Id;
        return Task.CompletedTask;
    }

    /// <summary>
    /// The platform's fingerprint plus every table the panel writes to. A press that did nothing must leave the
    /// directory, the access settings, the rules and the invitations exactly as they were — an invitation above all,
    /// because issuing one is how somebody else's account is reached.
    /// </summary>
    protected override async Task<string> SnapshotAsync(MasterDataHarness platform)
    {
        string core = await base.SnapshotAsync(platform);
        await using NpgsqlConnection connection = await platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new(
            """
            SELECT (SELECT count(*) FROM core.invites) || '/' || (SELECT count(*) FROM core.users) || '/'
                || (SELECT count(*) FROM core.objects) || '/' || (SELECT count(*) FROM core.settings) || '/'
                || (SELECT count(*) FROM core.reminder_rules)
            """,
            connection);
        return core + " || " + (string)(await command.ExecuteScalarAsync())!;
    }
}

/// <summary>
/// The notification contract of part 23 against the admin module: every text the panel shows exists in all three
/// languages, and the one thing it tells anybody — that somebody accepted an invitation — goes through the outbox
/// like every other message.
/// </summary>
public sealed class AdminModuleNotificationContractTests : NotificationContractTests<AdminModule>
{
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "ibk-admin-tests", Guid.NewGuid().ToString("N"));

    protected override AdminModule CreateModule() => new();

    protected override void ConfigurePlatform(IServiceCollection services) =>
        AdminHarness.Configure(services, new FakeAiRuntime(), _dataDirectory);

    /// <summary>The panel administers other modules; without one there is nothing to put on its access screen.</summary>
    protected override IReadOnlyList<IBotModule> Companions => [new StaffingModule()];

    /// <summary>The panel owns no submission of anybody's: what it acts on is a person.</summary>
    protected override string SubjectType => "user";

    protected override Task ArrangeAsync(MasterDataHarness platform, UserInfo foreman, ObjectInfo site) => Task.CompletedTask;
}
