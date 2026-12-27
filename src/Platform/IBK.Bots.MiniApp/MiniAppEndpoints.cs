using System.Globalization;
using System.Threading.RateLimiting;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.MiniApp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace IBK.Bots.MiniApp;

/// <summary>
/// The Mini App's whole HTTP surface (plan/20 §4, SECURITY §5). It is one branch under <c>/app</c> and nothing
/// outside it changes: the health and metrics endpoints keep the pipeline they had, which is none, and Caddy is
/// configured to proxy this path and no other — two independent reasons the internal endpoints stay internal.
/// </summary>
public static class MiniAppEndpoints
{
    /// <summary>The name of the limiter policy; one policy covers every page, because a person is a person.</summary>
    private const string Limiter = "miniapp";

    /// <summary>
    /// Registers the shell's own services. The pages themselves are registered by Core and by the modules, as
    /// <c>IMiniAppPageProvider</c>s — this project hosts them and does not know what they are.
    /// </summary>
    public static IServiceCollection AddBotsMiniApp(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(Limiter, static context =>
            {
                MiniAppOptions settings = context.RequestServices
                    .GetRequiredService<IOptionsMonitor<MiniAppOptions>>().CurrentValue;

                // A person who is through the door is limited as that person; anybody else is limited as an address,
                // which is the only thing known about a request that has not identified itself (SECURITY §5).
                if (context.Items.TryGetValue(MiniAppGate.PersonKey, out object? item) && item is UserInfo person)
                {
                    return Window(
                        "u:" + person.Id.ToString(CultureInfo.InvariantCulture),
                        settings.RequestsPerMinutePerUser);
                }

                return Window(
                    "a:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                    settings.RequestsPerMinutePerAddress);
            });
        });

        return services;
    }

    private static RateLimitPartition<string> Window(string key, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, permits),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        });

    /// <summary>
    /// Maps the app under <c>/app</c>. Called by the Host after the health endpoints, and a no-op when the Mini App
    /// is switched off — a deployment that wants the bot and nothing public gets exactly that.
    /// </summary>
    public static WebApplication MapMiniApp(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (!app.Services.GetRequiredService<IOptionsMonitor<MiniAppOptions>>().CurrentValue.Enabled)
        {
            return app;
        }

        // Built here, at start, rather than when the first request arrives: a page with a route that collides with
        // another or names a role that does not exist should stop the process, and a claim like that is worth nothing
        // if the first person to find out is whoever opened the app.
        app.Services.GetRequiredService<MiniAppCatalog>();

        app.UseRateLimiter();

        app.Map("/app", branch =>
        {
            branch.Use(static async (context, next) =>
            {
                // The headers of SECURITY §5. Framing is expressed as a policy rather than as X-Frame-Options,
                // because Telegram Web *does* frame the app and that header cannot say "this one host may".
                IHeaderDictionary headers = context.Response.Headers;
                headers["Content-Security-Policy"] =
                    "default-src 'none'; script-src 'self' 'unsafe-inline' https://telegram.org; "
                    + "style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; "
                    + "base-uri 'none'; form-action 'none'; frame-ancestors https://telegram.org https://web.telegram.org";
                headers["Referrer-Policy"] = "no-referrer";
                headers["X-Content-Type-Options"] = "nosniff";
                headers["Cache-Control"] = "no-store";
                headers["Permissions-Policy"] = "geolocation=(), microphone=(), camera=()";
                await next().ConfigureAwait(false);
            });

            branch.UseMiddleware<MiniAppGate>();
            branch.UseRouting();
            branch.UseEndpoints(static endpoints =>
            {
                // One route pattern for the whole app: the catalogue decides what exists, so a page added by a module
                // needs no line here and an address that matches nothing is a 404 rather than a hint. A page that is
                // a file (2026-10-15) is also served under /files/, the address the gate lets in by a ticket in the
                // query — what Telegram's client fetches when a page's download link is pressed.
                endpoints.MapGet("/" + MiniAppRoutes.FilesPrefix + "/{**route}", FileAsync).RequireRateLimiting(Limiter);
                endpoints.MapGet("/{**route}", PageAsync).RequireRateLimiting(Limiter);
            });
        });

        return app;
    }

    private static async Task PageAsync(HttpContext context, string? route)
    {
        (MiniAppPage? rendered, UserInfo person, string bot) = await RenderAsync(context, route).ConfigureAwait(false);
        if (rendered is null)
        {
            return;
        }

        if (rendered.File is { } file)
        {
            await WriteFileAsync(context, file).ConfigureAwait(false);
            return;
        }

        // A download link is an absolute address with the bot's ticket on it: Telegram downloads it with its own
        // client, which carries neither the page's header nor its session, so the address has to say who asks.
        IMiniAppLinks links = context.RequestServices.GetRequiredService<IMiniAppLinks>();
        string? ticket = context.RequestServices.GetRequiredService<MiniAppTickets>().Issue(bot, person.TelegramUserId ?? 0);
        string? FileUrl(string fileRoute) =>
            ticket is not null && links.Page(MiniAppRoutes.FilesPrefix + "/" + fileRoute) is { } url ? LaunchTicket.AppendTo(url, ticket) : null;

        // The words of the search over every table, in the reader's language (2026-10-22); the shell has none of its own.
        ITexts texts = context.RequestServices.GetRequiredService<ITexts>();
        MiniAppSearchTexts search = new(
            texts.Resolve("app.search.placeholder", person.Language),
            texts.Resolve("app.search.all", person.Language),
            texts.Resolve("app.search.found", person.Language),
            texts.Resolve("app.search.page", person.Language));

        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response
            .WriteAsync(PageHtml.Render(rendered, person.Language, FileUrl, search), context.RequestAborted)
            .ConfigureAwait(false);
    }

    private static async Task FileAsync(HttpContext context, string? route)
    {
        (MiniAppPage? rendered, _, _) = await RenderAsync(context, route).ConfigureAwait(false);
        if (rendered is null)
        {
            return;
        }

        if (rendered.File is not { } file)
        {
            // A page that is not a file has no business under /files/: the same 404 as for a page that does not exist.
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await WriteFileAsync(context, file).ConfigureAwait(false);
    }

    /// <summary>The page the catalogue has for this route, rendered for the person the gate let in; null (and a 404 written) otherwise.</summary>
    private static async Task<(MiniAppPage? Page, UserInfo Person, string Bot)> RenderAsync(HttpContext context, string? route)
    {
        MiniAppCatalog catalog = context.RequestServices.GetRequiredService<MiniAppCatalog>();
        UserInfo person = (UserInfo)context.Items[MiniAppGate.PersonKey]!;
        string bot = context.Items[MiniAppGate.BotKey] as string ?? string.Empty;

        IMiniAppPageProvider? provider = catalog.Find(route ?? string.Empty);
        if (provider is null || !MiniAppCatalog.Allows(provider, person))
        {
            // The same answer for "no such page" and "not yours": a 403 would confirm that the page exists.
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return (null, person, bot);
        }

        Dictionary<string, string> query = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, Microsoft.Extensions.Primitives.StringValues> value in context.Request.Query)
        {
            query[value.Key] = value.Value.ToString();
        }

        MiniAppContext page = new(person, person.Language, new MiniAppQuery(query)) { Bot = bot };
        return (await provider.RenderAsync(page, context.RequestAborted).ConfigureAwait(false), person, bot);
    }

    private static async Task WriteFileAsync(HttpContext context, MiniAppFile file)
    {
        context.Response.ContentType = file.MediaType;
        context.Response.Headers.ContentDisposition = "attachment; filename*=UTF-8''" + Uri.EscapeDataString(file.Name);
        context.Response.ContentLength = file.Content.Length;
        await context.Response.Body.WriteAsync(file.Content, context.RequestAborted).ConfigureAwait(false);
    }
}
