using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Modules;

namespace IBK.Bots.Core.MiniApp;

/// <summary>
/// Every page of the Mini App, checked once while the host is composed — the same bargain as
/// <see cref="ModuleRegistry"/> and <see cref="Reports.ReportCatalog"/>. A route is a public URL; two modules
/// claiming one, or a page naming a role that does not exist, is the kind of mistake whose symptom is a person
/// opening somebody else's page, so it stops the process with the route and the module named instead.
/// </summary>
public sealed class MiniAppCatalog
{
    private readonly Dictionary<string, IMiniAppPageProvider> _byRoute = new(StringComparer.Ordinal);

    public MiniAppCatalog(ModuleRegistry modules, IEnumerable<IMiniAppPageProvider> pages)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(pages);

        foreach (IMiniAppPageProvider page in pages)
        {
            Check(page, modules);
            if (!_byRoute.TryAdd(page.Route, page))
            {
                throw new InvalidOperationException(
                    $"Two Mini App pages are declared at route \"{page.Route}\": one by module \"{_byRoute[page.Route].ModuleCode}\" and one by \"{page.ModuleCode}\".");
            }
        }
    }

    /// <summary>Every declared page, by module and then by route, so a listing is stable between starts.</summary>
    public IReadOnlyList<IMiniAppPageProvider> All =>
        [.. _byRoute.Values
            .OrderBy(static page => page.ModuleCode, StringComparer.Ordinal)
            .ThenBy(static page => page.Route, StringComparer.Ordinal)];

    /// <summary>The page at a route, or null — which the shell answers with 404, never with a list of what exists.</summary>
    public IMiniAppPageProvider? Find(string? route) =>
        route is null ? null : _byRoute.GetValueOrDefault(route.Trim('/'));

    /// <summary>
    /// What this person may open. As everywhere else in the platform the list is a convenience and never a
    /// permission: <see cref="Allows"/> is asked again when the page is actually requested (SECURITY §3).
    /// </summary>
    public IReadOnlyList<IMiniAppPageProvider> For(UserInfo person)
    {
        ArgumentNullException.ThrowIfNull(person);
        return [.. All.Where(page => Allows(page, person))];
    }

    /// <summary>Whether this person may open this page; an empty role list means everyone the module is open to.</summary>
    public static bool Allows(IMiniAppPageProvider page, UserInfo person)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(person);
        return page.AllowedRoles.Count == 0 || page.AllowedRoles.Any(person.HasRole);
    }

    private static void Check(IMiniAppPageProvider page, ModuleRegistry modules)
    {
        if (string.IsNullOrEmpty(page.TitleKey))
        {
            throw new InvalidOperationException(
                $"Mini App page \"{page.Route}\" of module \"{page.ModuleCode}\" has no title key; the home screen lists pages by name.");
        }

        // The empty route is the home page, and only the platform may be it: /app itself has to lead somewhere.
        if (page.Route.Length == 0)
        {
            if (page.ModuleCode != ModuleCodes.Core)
            {
                throw new InvalidOperationException(
                    $"Module \"{page.ModuleCode}\" declares the Mini App's home page; that route belongs to the platform.");
            }

            return;
        }

        if (page.Route != page.Route.Trim() || page.Route.StartsWith('/') || page.Route.EndsWith('/'))
        {
            throw new InvalidOperationException(
                $"Mini App route \"{page.Route}\" is written with a slash or a space at an end; it is a path under /app/, such as \"office/review\".");
        }

        if (page.Route.Any(static character =>
                !char.IsAsciiLetterOrDigit(character) && character is not ('/' or '-' or '_')))
        {
            throw new InvalidOperationException(
                $"Mini App route \"{page.Route}\" has a character a URL path should not carry; use ASCII letters, digits, \"/\", \"-\" and \"_\".");
        }

        // Core owns the routes it serves itself; a module claiming one would shadow a page the platform draws.
        if (page.ModuleCode != ModuleCodes.Core && CoreRoutes.Contains(page.Route))
        {
            throw new InvalidOperationException(
                $"Module \"{page.ModuleCode}\" declares the Mini App route \"{page.Route}\", which belongs to the platform.");
        }

        if (page.ModuleCode != ModuleCodes.Core && modules.Find(page.ModuleCode) is null)
        {
            throw new InvalidOperationException(
                $"Mini App page \"{page.Route}\" names module \"{page.ModuleCode}\", which is not registered in this process.");
        }

        foreach (string role in page.AllowedRoles)
        {
            if (!RoleCodes.IsKnown(role))
            {
                throw new InvalidOperationException(
                    $"Mini App page \"{page.Route}\" allows role \"{role}\", which is not one of {string.Join(", ", RoleCodes.All)}.");
            }
        }
    }

    private static readonly string[] CoreRoutes = [Abstractions.MiniApp.MiniAppRoutes.Report, Abstractions.MiniApp.MiniAppRoutes.ReportsList];
}
