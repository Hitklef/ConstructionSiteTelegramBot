using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Localization;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Infrastructure.Flows;

namespace IBK.Bots.Materials.Infrastructure.MiniApp;

/// <summary>
/// ❌ on one request (plan/15 §17): the page shows what the request asked for and takes one switch and one button;
/// the answer goes into the sub-menu step of the chat, which checks the ownership again and cancels. Only a request
/// nobody has acted on is offered here, as the chat did (plan/15 §11 item 6) — anything else is answered as gone.
/// </summary>
internal sealed class RequestCancelFormPage(IRequestStore requests, RequestCards cards, ITexts texts) : IMiniAppPageProvider
{
    public const string PageRoute = "materials/request/cancel";

    public const string FormId = "mt_request_cancel";

    public const string RequestQuery = "request";

    public const string RequestField = "request";

    public const string ConfirmField = "confirm";

    public string Route => PageRoute;

    public string ModuleCode => ModuleCodes.Materials;

    public string TitleKey => "materials.app.cancel.title";

    /// <summary>A request is the foreman's to take back; nobody else has a ❌ in the chat either.</summary>
    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Foreman];

    public bool OnHome => false;

    public static string RouteFor(long requestId) => MiniAppRoutes.With(PageRoute, RequestQuery, requestId);

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        string title = texts.Resolve(TitleKey, language);

        // Somebody else's request, one on an object this person is not on, or one already ordered: the same answer
        // for all three, because the page is not where the difference is explained (SECURITY §5).
        Request? request = context.Query.Number(RequestQuery) is { } requestId
            ? await requests.FindAsync(requestId, cancellationToken).ConfigureAwait(false)
            : null;
        if (request is null || request.CreatedBy != context.Person.Id || !context.Person.CanUseObject(request.ObjectId) || !request.Cancellable.Any())
        {
            return new MiniAppPage(title)
            {
                Empty = texts.Resolve("materials.app.cancel.gone", language),
                Links = [MiniAppLink.Close(texts.Resolve("app.back.chat", language))],
            };
        }

        MiniAppForm form = new(
            FormId,
            [
                new MiniAppField(RequestField, string.Empty, MiniAppFieldKind.Hidden) { Value = request.Id.ToString(CultureInfo.InvariantCulture) },
                new MiniAppField(ConfirmField, texts.Resolve("materials.app.cancel.confirm", language), MiniAppFieldKind.Toggle),
            ],
            texts.Resolve("materials.app.cancel.submit", language));

        return new MiniAppPage(title)
        {
            Lead = texts.Resolve(
                "materials.app.cancel.lead",
                language,
                request.PublicId,
                Formats.Day(DateOnly.FromDateTime(Formats.Local(request.CreatedAt).DateTime))),
            Sections =
            [
                new MiniAppSection(texts.Resolve("materials.app.cancel.lines", language))
                {
                    Lines =
                    [
                        .. request.Items.Select(item => new MiniAppLine(
                            item.PosNo is { Length: > 0 } pos ? pos + ". " + item.Name : item.Name,
                            SheetPositionFormPage.Amount(item.QtyOrdered) + " " + item.Unit + " · " + cards.Status(item.Status, language))),
                    ],
                },
            ],
            Form = form,
            Notes = [texts.Resolve("materials.app.cancel.note", language)],
            Links = [new MiniAppLink(RequestsPage.MineRoute(request.ObjectId, cancel: true), texts.Resolve("materials.app.cancel.back", language))],
        };
    }
}
