using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Localization;
using IBK.Bots.Materials.Application.Abstractions;

namespace IBK.Bots.Materials.Infrastructure.MiniApp;

/// <summary>
/// An object's request lines and what has arrived against them — the module's first Mini App page (plan/20 §4), and
/// the one that shows a module can contribute one without knowing that the app is on the web: it builds a
/// <see cref="MiniAppPage"/> and the shell does the rest.
/// <para>
/// It is the screen the chat is worst at. «📋 Стан заявок» can list a few lines; a site with forty open positions
/// wants a table it can sort by what is still missing, which is what this is. Every number comes from
/// <c>v_request_items</c>, so the status here is the status everywhere (part 15: the module cannot compute one
/// differently).
/// </para>
/// <para>
/// Since plan/15 §17 (owner, 2026-10-22: «через чат їх читати неможливо») this is also where «📋 Стан заявок» leads:
/// opened from the chat with <c>mine=1</c> it is this person's requests of the object, with the date each was made
/// and when each line is expected; with <c>cancel=1</c> a request nobody has acted on leads to the form that takes
/// it back, answered into the sub-menu step that opened the page.
/// </para>
/// </summary>
internal sealed class RequestsPage : IMiniAppPageProvider
{
    /// <summary>How many requests are read per object; a page is for looking at, not for archiving.</summary>
    private const int Limit = 50;

    public const string ObjectQuery = "object";

    /// <summary>This person's requests only — what «📋 Стан заявок» shows, as the chat did.</summary>
    public const string MineQuery = "mine";

    /// <summary>Offer ❌ on the requests nobody has acted on; only where the chat step is listening for the answer.</summary>
    public const string CancelQuery = "cancel";

    /// <summary>The page «📋 Стан заявок» opens: one object, this person's requests, ❌ where it applies.</summary>
    public static string MineRoute(long objectId, bool cancel) =>
        MiniAppRoutes.With(MiniAppRoutes.Requests, ObjectQuery, objectId) + "&" + MineQuery + "=1" + (cancel ? "&" + CancelQuery + "=1" : string.Empty);

    private readonly IRequestStore _requests;
    private readonly IObjectDirectory _objects;
    private readonly ITexts _texts;

    public RequestsPage(IRequestStore requests, IObjectDirectory objects, ITexts texts)
    {
        _requests = requests;
        _objects = objects;
        _texts = texts;
    }

    public string Route => MiniAppRoutes.Requests;

    public string ModuleCode => ModuleCodes.Materials;

    public string TitleKey => "materials.app.requests.title";

    /// <summary>Empty: access to this module is decided per person and per object, not by a role (plan/09 §4).</summary>
    public IReadOnlyList<string> AllowedRoles => [];

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;

        // The object comes from the address, and the address is checked against what this person may see — an id
        // typed into the bar by hand is answered exactly as a missing one (SECURITY §5: ownership on every request).
        long[] objectIds = context.Query.Number(ObjectQuery) is { } asked
            ? context.Person.CanUseObject(asked) ? [asked] : []
            : context.Person.AllObjects
                ? [.. _objects.Active().Select(static item => item.Id)]
                : [.. context.Person.ObjectIds];
        bool mine = context.Query.Flag(MineQuery);
        bool cancel = mine && context.Query.Flag(CancelQuery);

        List<IReadOnlyList<ReportCell>> rows = [];
        List<string?> routes = [];
        int requests = 0;
        foreach (long objectId in objectIds)
        {
            string site = _objects.FindById(objectId)?.Name ?? objectId.ToString(CultureInfo.InvariantCulture);
            foreach (Request request in await _requests
                .OfObjectAsync(objectId, mine ? context.Person.Id : null, Limit, cancellationToken)
                .ConfigureAwait(false))
            {
                requests++;
                string made = Formats.Day(DateOnly.FromDateTime(Formats.Local(request.CreatedAt).DateTime));
                string? route = cancel && request.Cancellable.Any() ? RequestCancelFormPage.RouteFor(request.Id) : null;
                foreach (RequestItem item in request.Items)
                {
                    rows.Add(
                    [
                        new ReportCell(site, site),
                        new ReportCell(request.PublicId, request.PublicId),
                        new ReportCell(made, request.CreatedAt),
                        new ReportCell(item.Name, item.Name),
                        new ReportCell(Quantity(item.QtyOrdered) + " " + item.Unit, item.QtyOrdered),
                        new ReportCell(Quantity(item.QtyDelivered), item.QtyDelivered),
                        new ReportCell(Quantity(item.QtyOrdered - item.QtyDelivered), item.QtyOrdered - item.QtyDelivered),
                        new ReportCell(item.ExpectedDate is { } expected ? Formats.Day(expected) : string.Empty, item.ExpectedDate),
                        new ReportCell(Status(item.Status, language), item.Status),
                    ]);
                    routes.Add(route);
                }
            }
        }

        string title = _texts.Resolve(mine ? "materials.app.requests.mine.title" : TitleKey, language);
        return new MiniAppPage(title)
        {
            Lead = mine && objectIds.Length == 1
                ? _texts.Resolve(
                    "materials.app.requests.mine.lead",
                    language,
                    _objects.FindById(objectIds[0])?.Name ?? string.Empty,
                    requests.ToString(CultureInfo.InvariantCulture),
                    rows.Count.ToString(CultureInfo.InvariantCulture))
                : _texts.Resolve(
                    "materials.app.requests.lead",
                    language,
                    objectIds.Length.ToString(CultureInfo.InvariantCulture),
                    rows.Count.ToString(CultureInfo.InvariantCulture)),
            Table = new MiniAppTable(Columns(language), rows) { RowRoutes = routes.Any(static route => route is not null) ? routes : [] },
            Empty = _texts.Resolve(mine ? "materials.app.requests.mine.empty" : "materials.app.requests.empty", language),
            Notes = cancel && routes.Any(static route => route is not null) ? [_texts.Resolve("materials.app.requests.cancel.note", language)] : [],
            Links = [MiniAppLink.Close(_texts.Resolve("app.back.chat", language))],
        };
    }

    private IReadOnlyList<ReportColumn> Columns(string language) =>
    [
        new ReportColumn("object", _texts.Resolve("materials.app.column.object", language), ReportColumnFormats.Text),
        new ReportColumn("request", _texts.Resolve("materials.app.column.request", language), ReportColumnFormats.Text),
        new ReportColumn("date", _texts.Resolve("materials.app.column.date", language), ReportColumnFormats.Date),
        new ReportColumn("name", _texts.Resolve("materials.app.column.name", language), ReportColumnFormats.Text),
        new ReportColumn("ordered", _texts.Resolve("materials.app.column.ordered", language), ReportColumnFormats.Number),
        new ReportColumn("delivered", _texts.Resolve("materials.app.column.delivered", language), ReportColumnFormats.Number),
        new ReportColumn("left", _texts.Resolve("materials.app.column.left", language), ReportColumnFormats.Number),
        new ReportColumn("expected", _texts.Resolve("materials.app.column.expected", language), ReportColumnFormats.Date),
        new ReportColumn("status", _texts.Resolve("materials.app.column.status", language), ReportColumnFormats.Text),
    ];

    /// <summary>Quantities are written the way the chat writes them: no trailing zeros on a whole number of bags.</summary>
    private static string Quantity(decimal value) =>
        value == decimal.Truncate(value)
            ? decimal.Truncate(value).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.###", CultureInfo.InvariantCulture);

    private string Status(string status, string language) =>
        _texts.Resolve(
            Domain.RequestStatuses.IsKnown(status) ? "materials.status." + status : "materials.status.new",
            language);
}
