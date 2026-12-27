using System.Net;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Data.Logging;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// Every page the Mini App has, opened over the real Host by the people who may and may not open it (plan/18 §5,
/// plan/20 §4). Part 21's third review found that no test had asked for any of them: the endpoint tests proved the
/// door and the markup tests proved the shell, and the pages behind the door — the three admin lists, an object's
/// requests, a report's table — had been rendered by nobody.
/// </summary>
[Collection(MiniAppHost.Name)]
public sealed class MiniAppPagesTests(MiniAppHostFixture host)
{
    private const long ForemanTelegramId = 770002;

    /// <summary>The seeded administrator opens each of the three admin lists and reads what the chat has no room for.</summary>
    [DatabaseFact]
    public async Task TheAdministratorOpensTheThreeAdminListsAsync()
    {
        (UserInfo admin, ObjectInfo site, UserInfo foreman) = await StageAsync();
        string initData = MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId);

        string people = await PageAsync("/app/admin/people", initData);
        Assert.Contains(Text("admin.app.people.title"), people, StringComparison.Ordinal);
        Assert.Contains(admin.FullName, people, StringComparison.Ordinal);
        Assert.Contains(foreman.FullName, people, StringComparison.Ordinal);
        Assert.Contains(Text("admin.app.people.working"), people, StringComparison.Ordinal);
        Assert.Contains(site.Name, people, StringComparison.Ordinal);

        string objects = await PageAsync("/app/admin/objects", initData);
        Assert.Contains(Text("admin.app.objects.title"), objects, StringComparison.Ordinal);
        Assert.Contains(site.Name, objects, StringComparison.Ordinal);
        Assert.Contains(site.Code, objects, StringComparison.Ordinal);
        Assert.Contains(foreman.FullName, objects, StringComparison.Ordinal);

        string logs = await PageAsync("/app/admin/logs?days=30", initData);
        Assert.Contains(Text("admin.app.logs.title"), logs, StringComparison.Ordinal);
        Assert.Contains(Text("admin.app.logs.lead", "30"), logs, StringComparison.Ordinal);
    }

    /// <summary>
    /// Owner, 2026-10-06: every section of the panel is its list in the Mini App, and a row opens the record's form.
    /// The people's and the objects' rows open their forms with the id carried back unseen and the ⏸ switch on them;
    /// a rule's row opens its status; a key's row its form; a module's row its access. The journal has no rows to open.
    /// </summary>
    [DatabaseFact]
    public async Task EveryAdminListOpensItsRecordsFormsAsync()
    {
        (UserInfo admin, ObjectInfo site, UserInfo foreman) = await StageAsync();
        string initData = MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId);
        IReminderRules rules = host.Services.GetRequiredService<IReminderRules>();
        ReminderRule rule = (await rules.ListAsync()).FirstOrDefault(item => item.ScopeId == site.Id)
            ?? (await rules.CreateAsync(
                new NewReminderRule(ModuleCodes.Staffing, "staffing_missing", ReminderScopes.ObjectScope, site.Id, new TimeOnly(16, 0), [1, 2, 3, 4, 5], OnlyIfMissing: true),
                admin.Id)).Value!;

        string people = await PageAsync("/app/admin/people", initData);
        Assert.Contains($"<tr class=\"go\" data-href=\"/app/admin/person?user={foreman.Id}\">", people, StringComparison.Ordinal);
        Assert.Contains($"<a href=\"/app/admin/person?user={admin.Id}\">✏️</a>", people, StringComparison.Ordinal);

        string objects = await PageAsync("/app/admin/objects", initData);
        Assert.Contains($"<tr class=\"go\" data-href=\"/app/admin/object?object={site.Id}\">", objects, StringComparison.Ordinal);

        string list = await PageAsync("/app/admin/rules", initData);
        Assert.Contains(Text("admin.app.rules.title"), list, StringComparison.Ordinal);
        Assert.Contains($"<tr class=\"go\" data-href=\"/app/admin/rule?rule={rule.Id}\">", list, StringComparison.Ordinal);
        Assert.Contains(Text("admin.rules.kind.staffing_missing"), list, StringComparison.Ordinal);

        string settings = await PageAsync("/app/admin/settings", initData);
        Assert.Contains(Text("admin.app.settings.title"), settings, StringComparison.Ordinal);
        Assert.Contains("<tr class=\"go\" data-href=\"/app/admin/setting?key=draft.idle_minutes\">", settings, StringComparison.Ordinal);
        Assert.Contains(Text("setting.draft.idle_minutes.description"), settings, StringComparison.Ordinal);

        string access = await PageAsync("/app/admin/access", initData);
        Assert.Contains("<tr class=\"go\" data-href=\"/app/admin/module?module=staffing\">", access, StringComparison.Ordinal);
        Assert.Contains(Text(ModuleCodes.NameKey(ModuleCodes.Staffing)), access, StringComparison.Ordinal);

        string logs = await PageAsync("/app/admin/logs", initData);
        Assert.DoesNotContain("data-href", logs, StringComparison.Ordinal);

        // The rows' forms: somebody else's person form carries them back and has ⏸; the object's has its archive switch.
        string person = await PageAsync($"/app/admin/person?user={foreman.Id}", initData);
        Assert.Contains($"<input type=\"hidden\" name=\"user\" value=\"{foreman.Id}\">", person, StringComparison.Ordinal);
        Assert.Contains("name=\"active\" value=\"1\" checked>", person, StringComparison.Ordinal);

        string place = await PageAsync($"/app/admin/object?object={site.Id}", initData);
        Assert.Contains($"<input type=\"hidden\" name=\"object\" value=\"{site.Id}\">", place, StringComparison.Ordinal);
        Assert.Contains("data-k=\"active\" data-kind=\"toggle\"", place, StringComparison.Ordinal);

        // A rule's row: its sentence and its status, nothing else of it to change.
        string status = await PageAsync($"/app/admin/rule?rule={rule.Id}", initData);
        Assert.Contains($"<input type=\"hidden\" name=\"rule\" value=\"{rule.Id}\">", status, StringComparison.Ordinal);
        Assert.Contains($"<option value=\"{rule.Status}\" selected>", status, StringComparison.Ordinal);
        Assert.Contains(site.Name, status, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"kind\"", status, StringComparison.Ordinal);

        string missing = await PageAsync("/app/admin/rule?rule=999999999", initData);
        Assert.Contains(Text("admin.rules.gone"), missing, StringComparison.Ordinal);
        Assert.DoesNotContain("<form", missing, StringComparison.Ordinal);

        // And none of them is a foreman's.
        foreach (string route in new[] { "/app/admin/rules", "/app/admin/settings", "/app/admin/access", "/app/admin/module?module=staffing" })
        {
            using HttpResponseMessage refused = await host.GetAsync(route, MiniAppHostFixture.InitData(ForemanTelegramId));
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        }
    }

    /// <summary>The home screen lists what this person may open — the admin lists for an admin — and never the report table, which needs a run.</summary>
    [DatabaseFact]
    public async Task TheHomeScreenListsThePagesThisPersonMayOpenAsync()
    {
        await StageAsync();

        string home = await PageAsync("/app", MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId));
        Assert.Contains(Text("admin.app.people.title"), home, StringComparison.Ordinal);
        Assert.Contains(Text("admin.app.objects.title"), home, StringComparison.Ordinal);
        Assert.Contains(Text("admin.app.logs.title"), home, StringComparison.Ordinal);
        Assert.DoesNotContain(Text("app.report.title"), home, StringComparison.Ordinal);

        // A foreman's home screen has none of the admin's lists on it, and the addresses answer 404 rather than 403.
        string foreman = await PageAsync("/app", MiniAppHostFixture.InitData(ForemanTelegramId));
        Assert.DoesNotContain(Text("admin.app.people.title"), foreman, StringComparison.Ordinal);
        using HttpResponseMessage refused = await host.GetAsync("/app/admin/people", MiniAppHostFixture.InitData(ForemanTelegramId));
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
    }

    /// <summary>
    /// An object's requests as a table: the lines, what was ordered, what arrived. The object in the address is
    /// checked against the person, so an id they are not on is answered with an empty page rather than a table.
    /// </summary>
    [DatabaseFact]
    public async Task TheRequestsPageShowsTheObjectsLinesToSomebodyOnItAsync()
    {
        (UserInfo admin, ObjectInfo site, UserInfo foreman) = await StageAsync();
        IRequestStore requests = host.Services.GetRequiredService<IRequestStore>();
        Request request = await requests.CreateAsync(
            new NewRequest(site.Id, foreman.Id, "цемент 20 мішків", [new NewRequestItem(null, null, "Цемент М400", "мішок", 20, OffSheet: true, OverPlan: false)]),
            "SON-0001",
            DateTimeOffset.UtcNow,
            CancellationToken.None);

        string page = await PageAsync($"/app/requests?object={site.Id}", MiniAppHostFixture.InitData(ForemanTelegramId));
        Assert.Contains(Text("materials.app.requests.title"), page, StringComparison.Ordinal);
        Assert.Contains(request.PublicId, page, StringComparison.Ordinal);
        Assert.Contains("Цемент М400", page, StringComparison.Ordinal);
        Assert.Contains(Text("materials.app.requests.lead", "1", "1"), page, StringComparison.Ordinal);

        // The administrator is not on the object: the same address is an empty page to them, not the foreman's lines.
        string other = await PageAsync($"/app/requests?object={site.Id}", MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId));
        Assert.DoesNotContain(request.PublicId, other, StringComparison.Ordinal);
        Assert.Contains(Text("materials.app.requests.empty"), other, StringComparison.Ordinal);
        Assert.NotEqual(admin.Id, foreman.Id);
    }

    /// <summary>A run of one's own report is rebuilt into a table on the page the button under the report opens.</summary>
    [DatabaseFact]
    public async Task ARunOfYourOwnReportIsShownAsATableAsync()
    {
        (UserInfo admin, ObjectInfo site, UserInfo foreman) = await StageAsync();
        IReports reports = host.Services.GetRequiredService<IReports>();
        ReportInfo report = (await reports.FindAsync("core_records_by_day", CancellationToken.None))!;

        // Something for the report to count: one record, written the way the modules write theirs.
        AppLogStore logs = host.Services.GetRequiredService<AppLogStore>();
        long logId = await host.Services.GetRequiredService<AppLogIds>().NextAsync(CancellationToken.None);
        await logs.WriteAsync(
            [
                new AppLogRow(logId, DateTimeOffset.UtcNow, AppLogRow.StoredLevelOf(ErrorLevel.Info), ModuleCodes.Expenses, BotId: null,
                    EventCode: "expenses.written", Message: "mini app test: запис", Exception: null, CorrelationId: Guid.NewGuid(),
                    TelegramUserId: null, UserId: foreman.Id, ObjectId: site.Id, SubjectType: "record", SubjectId: 1,
                    DurationMs: null, Properties: null),
            ],
            CancellationToken.None);

        ReportAnswers answers = new();
        DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
        answers.SetRange("period", today.AddDays(-7), today.AddDays(1));
        long runId = await reports.StartAsync(report.Id, admin.Id, answers.ToJson(report), CancellationToken.None);
        await reports.FinishAsync(runId, ReportRunStatuses.Done, 1, 0, false, null, CancellationToken.None);

        string page = await PageAsync($"/app/reports?run={runId}", MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId));
        Assert.Contains(Text(report.NameKey), page, StringComparison.Ordinal);
        Assert.Contains(ModuleCodes.Expenses, page, StringComparison.Ordinal);
        Assert.DoesNotContain(Text("app.report.gone"), page, StringComparison.Ordinal);

        // The same run is not the foreman's: to them it is gone.
        string refused = await PageAsync($"/app/reports?run={runId}", MiniAppHostFixture.InitData(ForemanTelegramId));
        Assert.Contains(Text("app.report.gone"), refused, StringComparison.Ordinal);
    }

    /// <summary>The seeded administrator, one object and one foreman on it — made once, found again by every test of this class.</summary>
    private async Task<(UserInfo Admin, ObjectInfo Site, UserInfo Foreman)> StageAsync()
    {
        IUserDirectory users = host.Services.GetRequiredService<IUserDirectory>();
        IObjectDirectory objects = host.Services.GetRequiredService<IObjectDirectory>();
        IUserAdministration people = host.Services.GetRequiredService<IUserAdministration>();
        IObjectAdministration sites = host.Services.GetRequiredService<IObjectAdministration>();

        ObjectInfo site = objects.All().FirstOrDefault(static item => item.Code == "SON")
            ?? (await sites.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: null)).Value!;
        UserInfo foreman = users.FindByTelegramUserId(ForemanTelegramId)
            ?? (await people.CreateAsync(
                new NewUser("Петро Прораб", "+380500000002", RoleCodes.Foreman, [site.Id], TelegramUserId: ForemanTelegramId),
                actorUserId: null)).Value!;
        UserInfo admin = users.FindByTelegramUserId(MiniAppHostFixture.AdminTelegramId)!;
        return (admin, site, foreman);
    }

    /// <summary>The page as a person reads it: the shell encodes every emoji as an entity, and the assertions are about words.</summary>
    private async Task<string> PageAsync(string path, string initData)
    {
        using HttpResponseMessage response = await host.GetAsync(path, initData);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private string Text(string key, params object?[] arguments) =>
        host.Services.GetRequiredService<ITexts>().Resolve(key, Languages.Default, arguments);
}
