using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// The Mini App over the real thing (plan/20): the real Host, real Kestrel on a loopback port, a real database and a
/// real bot token, with init data signed the way Telegram signs it. The unit tests of <c>IBK.Bots.MiniApp.Tests</c>
/// prove the signature check and the markup; this proves that what the door is asked and what it answers line up —
/// which is the part that cannot be got right by reading either side on its own.
/// </summary>
[Collection(MiniAppHost.Name)]
public sealed class MiniAppEndpointsTests(MiniAppHostFixture host)
{
    /// <summary>Nobody gets in without init data — and gets a page saying so rather than a bare 401 body.</summary>
    [DatabaseFact]
    public async Task WithoutInitDataTheAppSaysToOpenItFromTelegramAsync()
    {
        using HttpResponseMessage response = await host.Client.GetAsync(new Uri("/app", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Відкрийте цю сторінку з Telegram", body, StringComparison.Ordinal);
    }

    /// <summary>
    /// What the Telegram webview itself sends — a navigation with no header, asking for HTML — gets the bootstrap
    /// page: Telegram's script, the init data it exposes, the same address fetched with the header (plan/20 §4).
    /// Until 2026-10-02 it got the refusal, so no page could open from Telegram at all. A fetch without the header
    /// still gets the refusal: the bootstrap is for a browser that can run it.
    /// </summary>
    [DatabaseFact]
    public async Task ANavigationWithoutInitDataGetsThePageThatFetchesWithItAsync()
    {
        using HttpRequestMessage navigation = new(HttpMethod.Get, new Uri("/app/reports?run=1", UriKind.Relative));
        navigation.Headers.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        using HttpResponseMessage response = await host.Client.SendAsync(navigation);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.Contains("https://telegram.org/js/telegram-web-app.js", body, StringComparison.Ordinal);
        Assert.Contains("'tma ' + data", body, StringComparison.Ordinal);
        Assert.Contains("'Authorization': auth", body, StringComparison.Ordinal);
        Assert.Contains("fetch(location.href", body, StringComparison.Ordinal);
        // Without init data — a page opened from a bottom-keyboard button — the bot's ticket, taken out of the address.
        Assert.Contains("url.searchParams.get('ticket')", body, StringComparison.Ordinal);
        Assert.Contains("sessionStorage.setItem('ibk.ticket', ticket)", body, StringComparison.Ordinal);
        Assert.Contains("history.replaceState", body, StringComparison.Ordinal);
        Assert.Contains("'ibk ' + ticket", body, StringComparison.Ordinal);
        Assert.Contains("Відкрийте цю сторінку з Telegram", body, StringComparison.Ordinal);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());

        using HttpRequestMessage probe = new(HttpMethod.Get, new Uri("/app/reports?run=1", UriKind.Relative));
        probe.Headers.Accept.ParseAdd("application/json");
        using HttpResponseMessage refused = await host.Client.SendAsync(probe);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.DoesNotContain("fetch(location.href", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>
    /// The owner's first try of the panel's lists (2026-10-06): a page opened from a bottom-keyboard button gets no
    /// init data from Telegram, so it said «Відкрийте цю сторінку з Telegram». The bot's ticket lets it in — for the
    /// person it names, as that person — and nothing else that looks like one does.
    /// </summary>
    [DatabaseFact]
    public async Task APageOpenedFromTheKeyboardIsLetInByTheBotsTicketAsync()
    {
        DateTimeOffset expires = LaunchTicket.ExpiresAt(DateTimeOffset.UtcNow, TimeSpan.FromHours(24));

        using HttpResponseMessage people = await host.GetWithTicketAsync("/app/admin/people", MiniAppHostFixture.Ticket(MiniAppHostFixture.AdminTelegramId, expires));
        Assert.Equal(HttpStatusCode.OK, people.StatusCode);
        string body = await people.Content.ReadAsStringAsync();
        Assert.Contains("Марія Коваль", body, StringComparison.Ordinal);
        Assert.Contains("<tr class=\"go\"", body, StringComparison.Ordinal);

        // A form's prefill reads the conversation of the bot the ticket names: the page knows who and which bot.
        using HttpResponseMessage form = await host.GetWithTicketAsync($"/app/admin/person?user={host.AdminId}", MiniAppHostFixture.Ticket(MiniAppHostFixture.AdminTelegramId, expires));
        Assert.Equal(HttpStatusCode.OK, form.StatusCode);
        Assert.Contains("<form id=\"f\" data-id=\"person\"", await form.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // Another account in the ticket, an account nobody here has, another token, an expired one: each a 401.
        string forged = MiniAppHostFixture.Ticket(MiniAppHostFixture.AdminTelegramId, expires)
            .Replace("." + MiniAppHostFixture.AdminTelegramId.ToString(CultureInfo.InvariantCulture) + ".", ".770002.", StringComparison.Ordinal);
        foreach (string refused in new[]
                 {
                     forged,
                     MiniAppHostFixture.Ticket(88888888, expires),
                     LaunchTicket.Issue("main", "1:another-token", MiniAppHostFixture.AdminTelegramId, expires),
                     MiniAppHostFixture.Ticket(MiniAppHostFixture.AdminTelegramId, DateTimeOffset.UtcNow.AddMinutes(-1)),
                     "not a ticket",
                 })
        {
            using HttpResponseMessage response = await host.GetWithTicketAsync("/app/admin/people", refused);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    /// <summary>A ticket says who, not what: a foreman's ticket opens no admin page — the same 404 as with init data.</summary>
    [DatabaseFact]
    public async Task AForemansTicketOpensNoAdminPageAsync()
    {
        const long foreman = 770003;
        IUserDirectory users = host.Services.GetRequiredService<IUserDirectory>();
        if (users.FindByTelegramUserId(foreman) is null)
        {
            await host.Services.GetRequiredService<IUserAdministration>().CreateAsync(
                new NewUser("Олег Прораб", "+380500000003", RoleCodes.Foreman, TelegramUserId: foreman),
                actorUserId: null);
        }

        // The administration reloads the directory before it returns; the door reads the directory.
        Assert.NotNull(users.FindByTelegramUserId(foreman));

        string ticket = MiniAppHostFixture.Ticket(foreman, LaunchTicket.ExpiresAt(DateTimeOffset.UtcNow, TimeSpan.FromHours(24)));
        using HttpResponseMessage home = await host.GetWithTicketAsync("/app", ticket);
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        using HttpResponseMessage admin = await host.GetWithTicketAsync("/app/admin/people", ticket);
        Assert.Equal(HttpStatusCode.NotFound, admin.StatusCode);
    }

    /// <summary>Init data changed after signing is init data from nobody.</summary>
    [DatabaseFact]
    public async Task TamperedInitDataIsRefusedAsync()
    {
        string signed = MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId);
        string tampered = signed.Replace(
            MiniAppHostFixture.AdminTelegramId.ToString(CultureInfo.InvariantCulture),
            "999999",
            StringComparison.Ordinal);

        using HttpResponseMessage response = await host.GetAsync("/app", tampered);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>A Telegram account nobody here has heard of is refused exactly as a bad signature is.</summary>
    [DatabaseFact]
    public async Task AnUnknownTelegramAccountIsRefusedAsync()
    {
        using HttpResponseMessage response = await host.GetAsync("/app", MiniAppHostFixture.InitData(telegramUserId: 88888888));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>Signed, known, active: the home page, with the headers SECURITY §5 asks for.</summary>
    [DatabaseFact]
    public async Task SignedInitDataOpensTheHomePageAsync()
    {
        using HttpResponseMessage response = await host.GetAsync("/app", MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);

        string body = await response.Content.ReadAsStringAsync();
        Assert.Contains("<!DOCTYPE html>", body, StringComparison.Ordinal);
        Assert.Contains("telegram-web-app.js", body, StringComparison.Ordinal);

        // No cookie is set, because there is no session: the header is the whole of the authentication.
        Assert.False(response.Headers.Contains("Set-Cookie"));

        string policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("default-src 'none'", policy, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors https://telegram.org https://web.telegram.org", policy, StringComparison.Ordinal);
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
    }

    /// <summary>
    /// The admin's person form (2026-10-06): served to the administrator, filled from the row when an id is given,
    /// with the form that answers into the chat — and not on the home page, which lists only what can be opened
    /// without a conversation to answer into.
    /// </summary>
    [DatabaseFact]
    public async Task ThePersonFormIsServedToTheAdministratorFilledFromTheRowAsync()
    {
        using HttpResponseMessage home = await host.GetAsync("/app", MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId));
        Assert.DoesNotContain("admin/person", await home.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using HttpResponseMessage blank = await host.GetAsync("/app/admin/person", MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId));
        Assert.Equal(HttpStatusCode.OK, blank.StatusCode);
        string empty = await blank.Content.ReadAsStringAsync();
        Assert.Contains("<form id=\"f\" data-id=\"person\"", empty, StringComparison.Ordinal);
        Assert.Contains("data-k=\"phone\" data-kind=\"phone\" data-req=\"1\"", empty, StringComparison.Ordinal);
        Assert.DoesNotContain("Марія Коваль", empty, StringComparison.Ordinal);

        long adminId = host.AdminId;
        using HttpResponseMessage filled = await host.GetAsync($"/app/admin/person?user={adminId}", MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId));
        Assert.Equal(HttpStatusCode.OK, filled.StatusCode);
        string own = await filled.Content.ReadAsStringAsync();
        Assert.Contains("value=\"Марія Коваль\"", own, StringComparison.Ordinal);
        // The encoder spells the plus as an entity; a browser reads it back as the number it is.
        Assert.Contains("value=\"&#x2B;380500000001\"", own, StringComparison.Ordinal);
        Assert.Contains("name=\"roles\" value=\"admin\" checked>", own, StringComparison.Ordinal);
        // Bound already: the phone is not required of somebody the bot knows by account.
        Assert.Contains("data-k=\"phone\" data-kind=\"phone\">", own, StringComparison.Ordinal);
        Assert.Contains("tg.sendData(data)", own, StringComparison.Ordinal);
        // Whose form it is goes back unseen; one's own form has no ⏸ switch, because nobody switches themselves off.
        Assert.Contains($"<input type=\"hidden\" name=\"user\" value=\"{adminId}\">", own, StringComparison.Ordinal);
        Assert.DoesNotContain("data-k=\"active\"", own, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"user\"", empty, StringComparison.Ordinal);

        using HttpResponseMessage gone = await host.GetAsync("/app/admin/person?user=999999", MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId));
        Assert.Equal(HttpStatusCode.OK, gone.StatusCode);
        Assert.DoesNotContain("<form", await gone.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>
    /// The other three forms of the panel (2026-10-06): a rule, a setting by key, a module's access — each a form, the
    /// key and the module carried back unseen, each off the home page (which lists the lists, not the forms).
    /// </summary>
    [DatabaseFact]
    public async Task TheRuleSettingAndAccessFormsAreServedToTheAdministratorAsync()
    {
        using HttpResponseMessage rule = await host.GetAsync("/app/admin/rule", MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId));
        string ruleForm = await rule.Content.ReadAsStringAsync();
        Assert.Contains("<form id=\"f\" data-id=\"rule\"", ruleForm, StringComparison.Ordinal);
        Assert.Contains("name=\"days\" value=\"5\" checked>", ruleForm, StringComparison.Ordinal);
        Assert.Contains("name=\"only_missing\" value=\"1\" checked>", ruleForm, StringComparison.Ordinal);

        using HttpResponseMessage setting = await host.GetAsync("/app/admin/setting?key=draft.idle_minutes", MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId));
        string settingForm = await setting.Content.ReadAsStringAsync();
        Assert.Contains("<form id=\"f\" data-id=\"setting\"", settingForm, StringComparison.Ordinal);
        Assert.Contains("<input type=\"hidden\" name=\"key\" value=\"draft.idle_minutes\">", settingForm, StringComparison.Ordinal);
        Assert.Contains("data-k=\"value\" data-kind=\"text\" data-req=\"1\"", settingForm, StringComparison.Ordinal);

        using HttpResponseMessage unknown = await host.GetAsync("/app/admin/setting?key=no.such.key", MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId));
        Assert.DoesNotContain("<form", await unknown.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using HttpResponseMessage access = await host.GetAsync("/app/admin/module?module=staffing", MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId));
        string accessForm = await access.Content.ReadAsStringAsync();
        Assert.Contains("<form id=\"f\" data-id=\"access\"", accessForm, StringComparison.Ordinal);
        Assert.Contains("<input type=\"hidden\" name=\"module\" value=\"staffing\">", accessForm, StringComparison.Ordinal);
        Assert.Contains("name=\"global\" value=\"1\" checked>", accessForm, StringComparison.Ordinal);
        Assert.Contains("data-k=\"objects_off\" data-kind=\"ticks\"", accessForm, StringComparison.Ordinal);

        using HttpResponseMessage home = await host.GetAsync("/app", MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId));
        string landing = await home.Content.ReadAsStringAsync();
        Assert.DoesNotContain("admin/rule\"", landing, StringComparison.Ordinal);
        Assert.DoesNotContain("admin/setting\"", landing, StringComparison.Ordinal);
        Assert.DoesNotContain("admin/module", landing, StringComparison.Ordinal);
        Assert.Contains("admin/rules\"", landing, StringComparison.Ordinal);
        Assert.Contains("admin/settings\"", landing, StringComparison.Ordinal);
        Assert.Contains("admin/access\"", landing, StringComparison.Ordinal);
    }

    /// <summary>An address that is not a page is a 404 — not a list of the ones that are.</summary>
    [DatabaseFact]
    public async Task AnUnknownRouteIsNotFoundAsync()
    {
        using HttpResponseMessage response =
            await host.GetAsync("/app/there-is-no-such-page", MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, response.Content.Headers.ContentLength ?? 0);
    }

    /// <summary>
    /// A run of somebody else's report is answered as though it were not there. The point is that the refusal is the
    /// page's own, over a real database: the table page checks the run's owner before it runs anything.
    /// </summary>
    [DatabaseFact]
    public async Task AReportRunThatIsNotYoursIsNotShownAsync()
    {
        using HttpResponseMessage response =
            await host.GetAsync("/app/reports?run=999999", MiniAppHostFixture.InitData(MiniAppHostFixture.AdminTelegramId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.Contains("більше недоступний", body, StringComparison.Ordinal);
    }

    /// <summary>
    /// The health and metrics endpoints are outside the app's branch and keep the pipeline they had — this is the
    /// local half of "not reachable from the internet"; the other half is the Caddyfile, which proxies /app and
    /// nothing else.
    /// </summary>
    [DatabaseFact]
    public async Task TheInternalEndpointsAreUntouchedByTheAppsPipelineAsync()
    {
        using HttpResponseMessage health = await host.Client.GetAsync(new Uri("/healthz", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.False(health.Headers.Contains("Content-Security-Policy"));
    }
}

/// <summary>
/// One Host for every Mini App test class: a second Host per class would start beside the first, and the two of
/// them beside the other fixtures of this assembly, which is load the cold-start assertion feels.
/// </summary>
[CollectionDefinition(Name)]
public sealed class MiniAppHost : ICollectionFixture<MiniAppHostFixture>
{
    public const string Name = "Mini App host";
}

/// <summary>
/// The Host with a bot token this test knows, so init data can be signed for it, and a first admin whose Telegram
/// account is seeded — the two things the door needs before it will let anybody through.
/// </summary>
public sealed class MiniAppHostFixture : HostFixture
{
    public const long AdminTelegramId = 770001;

    private const string Token = "7123456789:AAHdqTcvCH1vGWJxfSeofSAs0K5PALDsaw";

    public MiniAppHostFixture()
    {
        Configuration["Bots:Instances:main:Token"] = Token;
        Configuration["Seed:FirstAdmin:FullName"] = "Марія Коваль";
        Configuration["Seed:FirstAdmin:Phone"] = "+380500000001";
        Configuration["Seed:FirstAdmin:TelegramUserId"] = AdminTelegramId.ToString(CultureInfo.InvariantCulture);
        Configuration["MiniApp:BaseUrl"] = "https://bots.example.com";
    }

    /// <summary>The seeded administrator's row id — what <c>?user=</c> names.</summary>
    public long AdminId => Services.GetRequiredService<IUserDirectory>().FindByTelegramUserId(AdminTelegramId)!.Id;

    public async Task<HttpResponseMessage> GetAsync(string path, string initData)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(path, UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("tma", initData);
        return await Client.SendAsync(request);
    }

    /// <summary>What the bootstrap page sends for a page opened from a bottom-keyboard button: the bot's ticket.</summary>
    public async Task<HttpResponseMessage> GetWithTicketAsync(string path, string ticket)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(path, UriKind.Relative));
        request.Headers.TryAddWithoutValidation("Authorization", LaunchTicket.Scheme + " " + ticket);
        return await Client.SendAsync(request);
    }

    /// <summary>A ticket as the bot issues it for the button it sends (the engine's <c>MiniAppTickets</c>).</summary>
    public static string Ticket(long telegramUserId, DateTimeOffset expires) =>
        LaunchTicket.Issue("main", Token, telegramUserId, expires);

    /// <summary>Telegram's algorithm, written out here so the test signs rather than replays.</summary>
    public static string InitData(long telegramUserId)
    {
        Dictionary<string, string> fields = new(StringComparer.Ordinal)
        {
            ["auth_date"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            ["user"] = $$"""{"id":{{telegramUserId}},"first_name":"Марія","language_code":"uk"}""",
        };

        string check = string.Join(
            '\n',
            fields.OrderBy(static field => field.Key, StringComparer.Ordinal).Select(static field => $"{field.Key}={field.Value}"));
        byte[] secret = HMACSHA256.HashData(Encoding.UTF8.GetBytes("WebAppData"), Encoding.UTF8.GetBytes(Token));
        string hash = Convert.ToHexStringLower(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(check)));

        return string.Join('&', fields.Select(static field => $"{field.Key}={HttpUtility.UrlEncode(field.Value)}")) + "&hash=" + hash;
    }
}
