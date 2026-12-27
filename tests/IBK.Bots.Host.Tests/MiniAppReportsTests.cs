using System.Globalization;
using System.Net;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// «📊 Звіти» over the real Host (owner, 2026-10-15): the list names the materials report for an estimator and not for
/// a foreman; the report page draws the workbook's sheets and offers the file; the file is fetched from
/// <c>/app/files/…</c> by the ticket in its address — the way Telegram's client fetches it — and by nothing less.
/// </summary>
[Collection(MiniAppHost.Name)]
public sealed class MiniAppReportsTests(MiniAppHostFixture host)
{
    private const long OfficeTelegramId = 770004;

    private const long ForemanTelegramId = 770005;

    [DatabaseFact]
    public async Task TheReportsListNamesTheMaterialsReportForTheEstimatorOnlyAsync()
    {
        await StageAsync();

        string office = await PageAsync("/app/" + MiniAppRoutes.ReportsList, MiniAppHostFixture.InitData(OfficeTelegramId));
        Assert.Contains(Text("app.reports.title"), office, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/app/materials/report\">" + Text("materials.app.report.title") + "</a>", office, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/app/materials/sheet\">" + Text("materials.app.sheet.title") + "</a>", office, StringComparison.Ordinal);

        string foreman = await PageAsync("/app/" + MiniAppRoutes.ReportsList, MiniAppHostFixture.InitData(ForemanTelegramId));
        Assert.DoesNotContain("/app/materials/report", foreman, StringComparison.Ordinal);
        Assert.DoesNotContain("/app/materials/sheet", foreman, StringComparison.Ordinal);
        Assert.Contains(Text("app.reports.nothing"), foreman, StringComparison.Ordinal);

        using HttpResponseMessage refused = await host.GetAsync("/app/materials/report", MiniAppHostFixture.InitData(ForemanTelegramId));
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
    }

    [DatabaseFact]
    public async Task TheReportPageDrawsTheSheetsAndTheFileIsFetchedByTheTicketInItsAddressAsync()
    {
        (ObjectInfo site, UserInfo foreman) = await StageAsync();
        IRequestStore requests = host.Services.GetRequiredService<IRequestStore>();
        Request request = await requests.CreateAsync(
            new NewRequest(site.Id, foreman.Id, "цемент 20 мішків", [new NewRequestItem(null, null, "Цемент М400", "мішок", 20, OffSheet: true, OverPlan: false)]),
            "REP-0001",
            DateTimeOffset.UtcNow,
            CancellationToken.None);

        // One object: the page skips the choice and draws the report — the summary, the journals, the estimate.
        string page = await PageAsync("/app/materials/report", MiniAppHostFixture.InitData(OfficeTelegramId));
        Assert.Contains(Text("materials.report.workbook.title"), page, StringComparison.Ordinal);
        Assert.Contains(site.Name, page, StringComparison.Ordinal);
        Assert.Contains("<h2>" + Text("materials.report.sheet.summary") + "</h2>", page, StringComparison.Ordinal);
        Assert.Contains(Text("materials.report.summary.left_total"), page, StringComparison.Ordinal);
        Assert.Contains("<h2>" + Text("materials.report.sheet.requests") + "</h2>", page, StringComparison.Ordinal);
        Assert.Contains(request.PublicId, page, StringComparison.Ordinal);

        // The download: an absolute address under /files/ with the bot's ticket, and the file's name for Telegram.
        string prefix = "https://bots.example.com/app/" + MiniAppRoutes.FilesPrefix + "/materials/report/xlsx?object=" + site.Id.ToString(CultureInfo.InvariantCulture) + "&" + LaunchTicket.QueryName + "=";
        int at = page.IndexOf("<a class=\"dl\" href=\"" + prefix, StringComparison.Ordinal);
        Assert.True(at >= 0, "no download link on the page");
        int start = at + "<a class=\"dl\" href=\"".Length;
        string url = page[start..page.IndexOf('"', start)];
        Assert.Contains("data-name=\"Матеріали_REP_", page, StringComparison.Ordinal);

        // Fetched as Telegram's client fetches it — no header, the ticket in the address — it is the workbook.
        string path = url["https://bots.example.com".Length..];
        using HttpResponseMessage file = await host.Client.GetAsync(new Uri(path, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", file.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("attachment; filename*=UTF-8''", file.Content.Headers.ContentDisposition?.ToString(), StringComparison.Ordinal);
        byte[] bytes = await file.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length > 4 && bytes[0] == (byte)'P' && bytes[1] == (byte)'K', "not a zip");

        // Without the ticket the address is nobody's; with a foreman's ticket the page is not theirs; the page
        // address never lets a ticket in from the query — that one is the keyboard launch the bootstrap takes out.
        using HttpResponseMessage bare = await host.Client.GetAsync(new Uri(path[..path.IndexOf('&', StringComparison.Ordinal)], UriKind.Relative));
        Assert.Equal(HttpStatusCode.Unauthorized, bare.StatusCode);
        string foremanTicket = MiniAppHostFixture.Ticket(ForemanTelegramId, LaunchTicket.ExpiresAt(DateTimeOffset.UtcNow, TimeSpan.FromHours(24)));
        using HttpResponseMessage other = await host.Client.GetAsync(new Uri(path[..(path.IndexOf("ticket=", StringComparison.Ordinal) + "ticket=".Length)] + Uri.EscapeDataString(foremanTicket), UriKind.Relative));
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        using HttpResponseMessage probe = await host.Client.GetAsync(new Uri("/app/materials/report?" + LaunchTicket.QueryName + "=" + Uri.EscapeDataString(foremanTicket), UriKind.Relative));
        Assert.Equal(HttpStatusCode.Unauthorized, probe.StatusCode);
    }

    /// <summary>An estimator on the one object, and a foreman beside them; made once, found again.</summary>
    private async Task<(ObjectInfo Site, UserInfo Foreman)> StageAsync()
    {
        IUserDirectory users = host.Services.GetRequiredService<IUserDirectory>();
        IObjectDirectory objects = host.Services.GetRequiredService<IObjectDirectory>();
        IUserAdministration people = host.Services.GetRequiredService<IUserAdministration>();
        IObjectAdministration sites = host.Services.GetRequiredService<IObjectAdministration>();

        ObjectInfo site = objects.All().FirstOrDefault(static item => item.Code == "REP")
            ?? (await sites.CreateAsync(new NewObject("REP", "Ріпакове поле"), actorUserId: null)).Value!;
        UserInfo foreman = users.FindByTelegramUserId(ForemanTelegramId)
            ?? (await people.CreateAsync(
                new NewUser("Іван Прораб", "+380500000005", RoleCodes.Foreman, [site.Id], TelegramUserId: ForemanTelegramId),
                actorUserId: null)).Value!;
        if (users.FindByTelegramUserId(OfficeTelegramId) is null)
        {
            await people.CreateAsync(
                new NewUser("Олена ПТО", "+380500000004", RoleCodes.Office, [site.Id], TelegramUserId: OfficeTelegramId),
                actorUserId: null);
        }

        // The administration reloads the directory before it returns — one reload at a time since 2026-10-15, so the
        // refresher\x27s own reload on the notification cannot put an older directory back; the door reads the directory.
        Assert.NotNull(users.FindByTelegramUserId(OfficeTelegramId));
        Assert.NotNull(users.FindByTelegramUserId(ForemanTelegramId));

        return (site, foreman);
    }

    private async Task<string> PageAsync(string path, string initData)
    {
        using HttpResponseMessage response = await host.GetAsync(path, initData);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private string Text(string key, params object?[] arguments) =>
        host.Services.GetRequiredService<ITexts>().Resolve(key, Languages.Default, arguments);
}
