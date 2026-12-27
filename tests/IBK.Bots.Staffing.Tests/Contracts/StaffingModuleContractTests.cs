using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Staffing.Application.Abstractions;
using IBK.Bots.Staffing.Domain;
using IBK.Bots.Staffing.Infrastructure;
using IBK.Bots.Staffing.Infrastructure.Callbacks;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Staffing.Tests.Contracts;

/// <summary>
/// The security contract of part 24 against the real module (plan/14 §7, SECURITY §8): a stranger and an inactive
/// person get nothing of it, oversize inputs never reach it, a flood does not delay the other foreman — and ↩️ with
/// another person's report in the payload changes neither that report nor anything else.
/// </summary>
public sealed class StaffingModuleSecurityContractTests : SecurityContractTests<StaffingModule>
{
    private long _othersReport;

    protected override StaffingModule CreateModule() => new();

    protected override IReadOnlyList<string> ForgedCallbacks =>
    [
        StaffingCallbacks.Undo(_othersReport),
        StaffingCallbacks.Undo(987_654_321),
        "st:undo:not-a-number",
        "st:open:1",
    ];

    protected override async Task ArrangeAsync(MasterDataHarness platform, UserInfo foreman, UserInfo other, ObjectInfo site)
    {
        IReportStore reports = platform.Services.GetRequiredService<IReportStore>();
        ReportWrite write = await reports.SubmitAsync(
            new NewReport(
                site.Id,
                other.Id,
                DateOnly.FromDateTime(platform.Clock!.UtcNow.UtcDateTime),
                [PersonName.From("Петро")!, PersonName.From("Іван")!],
                platform.Bots.Require("main"),
                OtherForemanAccount,
                4242),
            platform.Clock.UtcNow);
        _othersReport = write.Report.Id;
    }

    /// <summary>The platform's fingerprint plus this module's: every report with its status and every name written.</summary>
    protected override async Task<string> SnapshotAsync(MasterDataHarness platform)
    {
        string core = await base.SnapshotAsync(platform);
        await using NpgsqlConnection connection = await platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new(
            """
            SELECT (SELECT coalesce(string_agg(id || ':' || status || ':' || people_count || ':' || coalesce(superseded_by::text, '') || ':' || coalesce(cancelled_by::text, ''), ',' ORDER BY id), '') FROM staffing.reports)
                || ' | ' || (SELECT coalesce(string_agg(report_id || ':' || position || ':' || name_raw, ',' ORDER BY report_id, position), '') FROM staffing.report_people)
            """,
            connection);
        return core + " || " + (string)(await command.ExecuteScalarAsync())!;
    }
}

/// <summary>
/// The notification contract of part 23 against the real module: "what did I send today?" in the platform's states,
/// every text in three languages, an acknowledgement and a result for a report.
/// </summary>
public sealed class StaffingModuleNotificationContractTests : NotificationContractTests<StaffingModule>
{
    protected override StaffingModule CreateModule() => new();

    protected override string SubjectType => "report";

    /// <summary>One report of the foreman's, so the provider has something of his to list.</summary>
    protected override async Task ArrangeAsync(MasterDataHarness platform, UserInfo foreman, ObjectInfo site)
    {
        IReportStore reports = platform.Services.GetRequiredService<IReportStore>();
        await reports.SubmitAsync(
            new NewReport(
                site.Id,
                foreman.Id,
                DateOnly.FromDateTime(DateTime.UtcNow),
                [PersonName.From("Петренко П.")!],
                platform.Bots.Require("main"),
                ForemanAccount,
                7001),
            DateTimeOffset.UtcNow);
    }
}
