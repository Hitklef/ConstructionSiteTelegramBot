using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure;
using IBK.Bots.Materials.Infrastructure.Callbacks;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Materials.Tests.Contracts;

/// <summary>
/// The security contract of part 24 against the real module (plan/15 §7, SECURITY §8): a stranger and an inactive
/// person get nothing of it, oversize inputs never reach it, a flood does not delay the other foreman — and ❌ with
/// another person's request in the payload changes neither that request nor anything else.
/// </summary>
public sealed class MaterialsModuleSecurityContractTests : SecurityContractTests<MaterialsModule>
{
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "ibk-materials-tests", Guid.NewGuid().ToString("N"));

    private long _othersRequest;

    protected override MaterialsModule CreateModule() => new();

    protected override void ConfigurePlatform(IServiceCollection services) =>
        MaterialsHarness.Configure(services, new FakeAiRuntime(), new FakeInvoiceRecognition(), _dataDirectory);

    protected override IReadOnlyList<string> ForgedCallbacks =>
    [
        MaterialsCallbacks.Cancel(_othersRequest),
        MaterialsCallbacks.Cancel(987_654_321),
        "mt:cancel:not-a-number",
        "mt:dok:1",
        "mt:approve:1",
    ];

    protected override async Task ArrangeAsync(MasterDataHarness platform, UserInfo foreman, UserInfo other, ObjectInfo site)
    {
        IRequestStore requests = platform.Services.GetRequiredService<IRequestStore>();
        Request request = await requests.CreateAsync(
            new NewRequest(site.Id, other.Id, "цемент 10 мішок", [new NewRequestItem(null, null, "Цемент", "мішок", 10, true, false)]),
            PublicId.Of(site.Code, 1),
            platform.Clock!.UtcNow);
        _othersRequest = request.Id;
    }

    /// <summary>The platform's fingerprint plus this module's: every request line with what has happened to it.</summary>
    protected override async Task<string> SnapshotAsync(MasterDataHarness platform)
    {
        string core = await base.SnapshotAsync(platform);
        await using NpgsqlConnection connection = await platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new(
            """
            SELECT (SELECT coalesce(string_agg(id || ':' || public_id, ',' ORDER BY id), '') FROM materials.requests)
                || ' | ' || (SELECT coalesce(string_agg(id || ':' || status || ':' || qty_ordered, ',' ORDER BY id), '') FROM materials.v_request_items)
                || ' | ' || (SELECT count(*) FROM materials.request_events)
                || ' | ' || (SELECT coalesce(string_agg(id || ':' || status, ',' ORDER BY id), '') FROM materials.deliveries)
                || ' | ' || (SELECT coalesce(string_agg(id || ':' || status || ':' || qty, ',' ORDER BY id), '') FROM materials.delivery_items)
            """,
            connection);
        return core + " || " + (string)(await command.ExecuteScalarAsync())!;
    }
}

/// <summary>
/// The notification contract of part 23 against the real module: "what did I send today?" in the platform's states,
/// every text in three languages, an acknowledgement and a result for a request.
/// </summary>
public sealed class MaterialsModuleNotificationContractTests : NotificationContractTests<MaterialsModule>
{
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "ibk-materials-tests", Guid.NewGuid().ToString("N"));

    protected override MaterialsModule CreateModule() => new();

    protected override void ConfigurePlatform(IServiceCollection services) =>
        MaterialsHarness.Configure(services, new FakeAiRuntime(), new FakeInvoiceRecognition(), _dataDirectory);

    protected override string SubjectType => "request";

    /// <summary>One request of the foreman's, so the provider has something of his to list.</summary>
    protected override async Task ArrangeAsync(MasterDataHarness platform, UserInfo foreman, ObjectInfo site)
    {
        IRequestStore requests = platform.Services.GetRequiredService<IRequestStore>();
        await requests.CreateAsync(
            new NewRequest(site.Id, foreman.Id, "цемент 10 мішок", [new NewRequestItem(null, null, "Цемент", "мішок", 10, true, false)]),
            PublicId.Of(site.Code, 1),
            DateTimeOffset.UtcNow);
    }
}
