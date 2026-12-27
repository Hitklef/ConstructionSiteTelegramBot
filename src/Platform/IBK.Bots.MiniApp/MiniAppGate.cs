using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IBK.Bots.MiniApp;

/// <summary>
/// The door. Every request under <c>/app</c> arrives here first, and leaves either with a person attached or with a
/// 401 — there is no third way through, and no page below is written as though there could be.
/// <para>
/// A page request and a request for the page's data are the same request in this app, so the header is checked once
/// per page and the check is the only authentication there is (plan/20 §4). It deliberately says nothing about
/// <i>why</i> a request was refused: the log gets the reason, the caller gets "no".
/// </para>
/// <para>
/// The header is one of two (2026-10-06): <c>tma &lt;init data&gt;</c>, Telegram's signature, for a page opened
/// from a menu or an inline button; or <c>ibk &lt;ticket&gt;</c>, the bot's own <see cref="LaunchTicket"/>, for a
/// page opened from a bottom-keyboard button — Telegram gives those pages no init data at all, and the panel's lists
/// and forms are opened that way so that a form may answer into the chat.
/// </para>
/// </summary>
internal sealed partial class MiniAppGate
{
    /// <summary>Telegram's own scheme name for this header, lower-cased as it is sent.</summary>
    public const string Scheme = "tma";

    /// <summary>Where the resolved person is put for the endpoint below to read.</summary>
    public const string PersonKey = "ibk.miniapp.person";

    /// <summary>Where the name of the bot whose signature it was is put — the chat a form's prefill is read from.</summary>
    public const string BotKey = "ibk.miniapp.bot";

    private readonly RequestDelegate _next;
    private readonly IBotInstanceCatalog _bots;
    private readonly IUserDirectory _users;
    private readonly IOptionsMonitor<MiniAppOptions> _options;
    private readonly IClock _clock;
    private readonly ILogger<MiniAppGate> _log;

    public MiniAppGate(
        RequestDelegate next,
        IBotInstanceCatalog bots,
        IUserDirectory users,
        IOptionsMonitor<MiniAppOptions> options,
        IClock clock,
        ILogger<MiniAppGate> log)
    {
        _next = next;
        _bots = bots;
        _users = users;
        _options = options;
        _clock = clock;
        _log = log;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        MiniAppOptions options = _options.CurrentValue;
        string? header = context.Request.Headers.Authorization.ToString();
        string? initData = header is not null && header.StartsWith(Scheme + " ", StringComparison.OrdinalIgnoreCase)
            ? header[(Scheme.Length + 1)..]
            : null;
        string? ticket = header is not null && header.StartsWith(LaunchTicket.Scheme + " ", StringComparison.OrdinalIgnoreCase)
            ? header[(LaunchTicket.Scheme.Length + 1)..]
            : null;

        // A file (2026-10-15) is fetched by Telegram's client from the address a page's download link carries, and
        // that client sends no header of ours; the address itself carries the ticket. Only under /files/: a page
        // address with a ticket in it is the keyboard's launch, which the bootstrap below takes out of the address.
        if (ticket is null
            && context.Request.Path.StartsWithSegments("/" + MiniAppRoutes.FilesPrefix)
            && context.Request.Query.TryGetValue(LaunchTicket.QueryName, out Microsoft.Extensions.Primitives.StringValues fromQuery)
            && fromQuery.ToString() is { Length: > 0 } carried)
        {
            ticket = carried;
        }

        if (ticket is not null)
        {
            await AdmitAsync(context, options, ticket).ConfigureAwait(false);
            return;
        }

        if (initData is null)
        {
            // A navigation — the Telegram webview opening a page, a link inside a page, the back button — carries no
            // header: the init data lives in window.Telegram.WebApp once telegram-web-app.js has run. Such a request
            // gets the bootstrap page, which reads the init data, fetches this same address with the header and puts
            // the answer in place of itself (plan/20 §4). Until 2026-10-02 it got the refusal below, so no page could
            // open from Telegram at all. Anything that is not a navigation — a fetch without the header, a probe —
            // gets the page that says to open it from Telegram, not a bare 401.
            if (IsNavigation(context.Request))
            {
                await BootstrapAsync(context).ConfigureAwait(false);
                return;
            }

            await RefuseAsync(context, "no header").ConfigureAwait(false);
            return;
        }

        // Every bot with a token is tried: one process may serve several, and which one signed this is not in the
        // header. A bot whose polling is switched off still counts — whether Telegram's signature over that token is
        // genuine has nothing to do with whether that bot is currently reading updates, and the switch for serving
        // the app at all is MiniApp:Enabled. It also means the pages keep working while polling is stopped.
        InitDataResult result = InitDataResult.Failed("no bot");
        string signedBy = string.Empty;
        TimeSpan maxAge = TimeSpan.FromHours(Math.Clamp(options.InitDataMaxAgeHours, 1, 24 * 7));
        DateTimeOffset now = _clock.UtcNow;
        foreach (string name in _bots.Names)
        {
            BotInstanceOptions bot = _bots.Resolve(name);
            if (bot.Token.Length == 0)
            {
                continue;
            }

            result = InitData.Validate(initData, bot.Token, maxAge, now);
            if (result.IsValid)
            {
                signedBy = name;
                break;
            }
        }

        if (!result.IsValid)
        {
            await RefuseAsync(context, result.Reason ?? "refused").ConfigureAwait(false);
            return;
        }

        await LetInAsync(context, result.TelegramUserId, signedBy).ConfigureAwait(false);
    }

    /// <summary>A page opened from a bottom-keyboard button: the bot's ticket instead of Telegram's init data.</summary>
    private async Task AdmitAsync(HttpContext context, MiniAppOptions options, string ticket)
    {
        TimeSpan lifetime = TimeSpan.FromHours(Math.Clamp(options.InitDataMaxAgeHours, 1, 24 * 7));
        LaunchTicketResult result = LaunchTicket.Validate(
            ticket,
            name => _bots.Names.Contains(name, StringComparer.Ordinal) ? _bots.Resolve(name).Token : null,
            _clock.UtcNow,
            lifetime);
        if (!result.IsValid)
        {
            await RefuseAsync(context, "ticket: " + (result.Reason ?? "refused")).ConfigureAwait(false);
            return;
        }

        await LetInAsync(context, result.TelegramUserId, result.Bot).ConfigureAwait(false);
    }

    /// <summary>The account is somebody's, and that somebody works here: through, with the bot it came by.</summary>
    private async Task LetInAsync(HttpContext context, long telegramUserId, string bot)
    {
        UserInfo? person = _users.FindByTelegramUserId(telegramUserId);
        if (person is null || !person.IsActive)
        {
            // Signed, unknown or switched off here. Same answer as a bad signature: whether a Telegram account is a
            // person in this system is not something the door should be willing to tell anybody.
            await RefuseAsync(context, person is null ? "unknown person" : "inactive person").ConfigureAwait(false);
            return;
        }

        context.Items[PersonKey] = person;
        context.Items[BotKey] = bot;
        await _next(context).ConfigureAwait(false);
    }

    /// <summary>A GET that wants a document: what a webview or a browser sends when it opens an address.</summary>
    private static bool IsNavigation(HttpRequest request) =>
        HttpMethods.IsGet(request.Method)
        && request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase);

    private async Task BootstrapAsync(HttpContext context)
    {
        LogBootstrap(_log, context.Request.Path.Value ?? "/");
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.WriteAsync(Bootstrap).ConfigureAwait(false);
    }

    private async Task RefuseAsync(HttpContext context, string reason)
    {
        LogRefused(_log, reason, context.Request.Path.Value ?? "/");
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.WriteAsync(Unauthorized).ConfigureAwait(false);
    }

    /// <summary>
    /// The only page this app serves without knowing who is reading it. It is deliberately in all three languages at
    /// once: nobody has been identified, so there is no language to choose.
    /// </summary>
    private const string Unauthorized = """
        <!DOCTYPE html>
        <html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Telegram</title>
        <style>body{margin:0;padding:48px 24px;font:16px/1.5 -apple-system,BlinkMacSystemFont,"Segoe UI",Roboto,sans-serif;text-align:center;color:#707579}p{margin:0 0 8px}</style>
        </head><body>
        <p>Відкрийте цю сторінку з Telegram.</p>
        <p>Please open this page from Telegram.</p>
        <p>Откройте эту страницу из Telegram.</p>
        </body></html>
        """;

    /// <summary>
    /// The page a navigation gets: Telegram's script, then the init data it exposes, then this same address fetched
    /// with the header and written over this document. Every link and the back button are navigations too, so each
    /// page comes through here once — two requests a page, which is what the per-address limit allows for.
    /// <para>
    /// Without init data — a page opened from a bottom-keyboard button, which Telegram gives none (2026-10-06) — it
    /// looks for the bot's ticket: in the address the button opened (then it is kept for this window in
    /// <c>sessionStorage</c> and taken out of the address, so it is not in the next link nor in the history), or kept
    /// from that first page when a row or a link of the app was followed. With neither (a plain browser) it shows the
    /// same sentences the refusal does.
    /// </para>
    /// </summary>
    internal const string Bootstrap = """
        <!DOCTYPE html>
        <html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Telegram</title>
        <script src="https://telegram.org/js/telegram-web-app.js"></script>
        <style>body{margin:0;padding:48px 24px;font:16px/1.5 -apple-system,BlinkMacSystemFont,"Segoe UI",Roboto,sans-serif;text-align:center;color:#707579}p{margin:0 0 8px}#m{display:none}</style>
        </head><body>
        <div id="m">
        <p>Відкрийте цю сторінку з Telegram. Якщо ви відкрили її кнопкою в чаті — відкрийте розділ ще раз і натисніть кнопку знову.</p>
        <p>Please open this page from Telegram. If you opened it with a button in the chat, open the section again and press the button once more.</p>
        <p>Откройте эту страницу из Telegram. Если вы открыли её кнопкой в чате — откройте раздел ещё раз и нажмите кнопку снова.</p>
        </div>
        <script>
        (function(){
          var tg = window.Telegram && window.Telegram.WebApp;
          var data = tg && tg.initData;
          function fail(){ document.getElementById('m').style.display = 'block'; }
          var auth = data ? 'tma ' + data : null;
          if (!auth) {
            var ticket = null;
            try {
              var url = new URL(location.href);
              ticket = url.searchParams.get('ticket');
              if (ticket) {
                sessionStorage.setItem('ibk.ticket', ticket);
                url.searchParams.delete('ticket');
                history.replaceState(history.state, '', url.pathname + url.search + url.hash);
              } else {
                ticket = sessionStorage.getItem('ibk.ticket');
              }
            } catch (e) { ticket = null; }
            if (ticket) { auth = 'ibk ' + ticket; }
          }
          if (!auth) { fail(); return; }
          fetch(location.href, { headers: { 'Authorization': auth, 'Accept': 'text/html' }, credentials: 'omit', cache: 'no-store' })
            .then(function(response){ if (!response.ok) { throw new Error(String(response.status)); } return response.text(); })
            .then(function(html){ document.open(); document.write(html); document.close(); })
            .catch(fail);
        })();
        </script>
        </body></html>
        """;

    [LoggerMessage(EventId = 2001, Level = LogLevel.Debug, Message = "Mini App request refused ({Reason}) for {Path}.")]
    private static partial void LogRefused(ILogger logger, string reason, string path);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Debug, Message = "Mini App bootstrap page served for {Path}.")]
    private static partial void LogBootstrap(ILogger logger, string path);
}
