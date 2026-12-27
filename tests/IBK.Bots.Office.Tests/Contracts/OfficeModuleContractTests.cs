using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Modules;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure;
using IBK.Bots.Office.Infrastructure;
using IBK.Bots.Office.Infrastructure.Callbacks;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Office.Tests.Contracts;

/// <summary>
/// The security contract of part 24 against the office module (plan/17 §7, SECURITY §8). The interesting case here
/// is not a stranger but a colleague: `of:open` names an approval, and an approval belongs to a role, so the check
/// is whether this person holds it — the payload is never the permission.
/// </summary>
public sealed class OfficeModuleSecurityContractTests : SecurityContractTests<OfficeModule>
{
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "ibk-office-tests", Guid.NewGuid().ToString("N"));

    private long _waiting;

    protected override OfficeModule CreateModule() => new();

    protected override void ConfigurePlatform(IServiceCollection services) =>
        OfficeHarness.Configure(services, new FakeAiRuntime(), _dataDirectory);

    /// <summary>The office is a viewer, so the module it views is registered beside it — otherwise the queue is empty.</summary>
    protected override IReadOnlyList<IBotModule> Companions => [new MaterialsModule()];

    protected override IReadOnlyList<string> ForgedCallbacks =>
    [
        OfficeCallbacks.Open(_waiting),
        OfficeCallbacks.Open(987_654_321),
        "of:open:not-a-number",
        "of:decide:1",
    ];

    /// <summary>A decision waiting for the office, asked for by somebody who is not the person under test.</summary>
    protected override async Task ArrangeAsync(MasterDataHarness platform, UserInfo foreman, UserInfo other, ObjectInfo site)
    {
        IRequestStore requests = platform.Services.GetRequiredService<IRequestStore>();
        Request request = await requests.CreateAsync(
            new NewRequest(site.Id, other.Id, "цемент 10 мішок", [new NewRequestItem(null, null, "Цемент", "мішок", 10, true, false)]),
            PublicId.Of(site.Code, 1),
            platform.Clock!.UtcNow);

        IApprovals approvals = platform.Services.GetRequiredService<IApprovals>();
        _waiting = (await approvals.RequestAsync(
            new ApprovalRequest(
                ModuleCodes.Materials,
                ApprovalKinds.RequestApproval,
                "request",
                request.Id,
                other.Id,
                RoleCodes.Office,
                site.Id))).Value.Id;
    }

    /// <summary>The platform's fingerprint plus the rows a press could have moved.</summary>
    protected override async Task<string> SnapshotAsync(MasterDataHarness platform)
    {
        string core = await base.SnapshotAsync(platform);
        await using NpgsqlConnection connection = await platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new(
            """
            SELECT (SELECT coalesce(string_agg(id || ':' || status, ',' ORDER BY id), '') FROM core.approvals)
                || ' | ' || (SELECT coalesce(string_agg(id || ':' || status, ',' ORDER BY id), '') FROM materials.v_request_items)
            """,
            connection);
        return core + " || " + (string)(await command.ExecuteScalarAsync())!;
    }
}

/// <summary>
/// The notification contract of part 23 against the office module: every text it shows exists in all three
/// languages, and its own daily message goes through the outbox like everything else.
/// </summary>
public sealed class OfficeModuleNotificationContractTests : NotificationContractTests<OfficeModule>
{
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "ibk-office-tests", Guid.NewGuid().ToString("N"));

    protected override OfficeModule CreateModule() => new();

    protected override void ConfigurePlatform(IServiceCollection services) =>
        OfficeHarness.Configure(services, new FakeAiRuntime(), _dataDirectory);

    /// <summary>The office owns no subject of its own: everything it shows belongs to another module.</summary>
    protected override string SubjectType => "approval";

    protected override Task ArrangeAsync(MasterDataHarness platform, UserInfo foreman, ObjectInfo site) => Task.CompletedTask;
}
