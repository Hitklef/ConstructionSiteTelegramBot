using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Infrastructure.Operations;

namespace IBK.Bots.Materials.Infrastructure.MiniApp;

/// <summary>
/// One position of the sheet and what the estimator may do to it (plan/15 §14): strike it off, say it has run out,
/// put it back. The page shows the position and offers only the actions its state allows; the answer goes into the
/// «📖 Відомість» step of the chat, which checks everything again and writes.
/// </summary>
internal sealed class SheetPositionFormPage(IResourceStore resources, IObjectDirectory objects, ITexts texts) : IMiniAppPageProvider
{
    public string Route => SheetForms.PositionRoute;

    public string ModuleCode => ModuleCodes.Materials;

    public string TitleKey => "materials.app.sheet.position.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Office, RoleCodes.Admin];

    public bool OnHome => false;

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        string title = texts.Resolve(TitleKey, language);
        ObjectInfo? site = Site(context, objects);
        ResourceItem? item = site is null || context.Query.Number(SheetForms.ItemQuery) is not { } itemId
            ? null
            : await resources.FindByIdAsync(site.Id, itemId, cancellationToken).ConfigureAwait(false);
        if (site is null || item is null)
        {
            return new MiniAppPage(title)
            {
                Empty = texts.Resolve("materials.sheet.gone", language),
                Links = [MiniAppLink.Close(texts.Resolve("app.back.chat", language))],
            };
        }

        List<MiniAppOption> actions = [];
        if (item.IsRemoved)
        {
            actions.Add(new MiniAppOption(SheetForms.RestoreAction, texts.Resolve("materials.app.sheet.action.restore", language)));
        }
        else
        {
            actions.Add(item.IsExhausted
                ? new MiniAppOption(SheetForms.RestoreAction, texts.Resolve("materials.app.sheet.action.restore", language))
                : new MiniAppOption(SheetForms.ExhaustAction, texts.Resolve("materials.app.sheet.action.exhaust", language)));
            actions.Add(new MiniAppOption(SheetForms.RemoveAction, texts.Resolve("materials.app.sheet.action.remove", language)));
        }

        MiniAppForm form = new(
            SheetForms.PositionFormId,
            [
                new MiniAppField(SheetForms.ObjectField, string.Empty, MiniAppFieldKind.Hidden) { Value = site.Id.ToString(CultureInfo.InvariantCulture) },
                new MiniAppField(SheetForms.ItemField, string.Empty, MiniAppFieldKind.Hidden) { Value = item.Id.ToString(CultureInfo.InvariantCulture) },
                new MiniAppField(SheetForms.PosField, string.Empty, MiniAppFieldKind.Hidden) { Value = item.PosNo },
                new MiniAppField(SheetForms.ActionField, texts.Resolve("materials.app.sheet.action", language), MiniAppFieldKind.Choice)
                {
                    Options = actions,
                    Value = actions[0].Value,
                    Required = true,
                },
            ],
            texts.Resolve("materials.app.sheet.form.submit", language))
        {
            Required = texts.Resolve("materials.app.sheet.form.required", language),
        };

        string state = MaterialsSheetPage.State(texts, item, language);
        return new MiniAppPage(title)
        {
            Lead = texts.Resolve("materials.app.sheet.position.lead", language, item.PosNo, item.Name, Amount(item.QtyPlan), item.Unit),
            Form = form,
            Notes = state.Length == 0
                ? [texts.Resolve("materials.app.sheet.form.note", language)]
                : [texts.Resolve("materials.app.sheet.position.state", language, state), texts.Resolve("materials.app.sheet.form.note", language)],
            Links = [new MiniAppLink(SheetForms.SheetRoute(site.Id), texts.Resolve("materials.app.sheet.back", language))],
        };
    }

    internal static ObjectInfo? Site(MiniAppContext context, IObjectDirectory objects) =>
        context.Query.Number(SheetForms.ObjectQuery) is { } asked && context.Person.CanUseObject(asked)
            ? objects.FindById(asked)
            : null;

    internal static string Amount(decimal value) =>
        value == decimal.Truncate(value)
            ? ((long)value).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>
/// A new position for the current sheet (plan/15 §14): the number — a free one, most often the number of a material
/// struck off — the name, the unit, what is planned and at what price. The step reads every field as if typed.
/// </summary>
internal sealed class SheetAddFormPage(IResourceStore resources, IObjectDirectory objects, ITexts texts) : IMiniAppPageProvider
{
    public string Route => SheetForms.AddRoute;

    public string ModuleCode => ModuleCodes.Materials;

    public string TitleKey => "materials.app.sheet.add.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Office, RoleCodes.Admin];

    public bool OnHome => false;

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        string title = texts.Resolve(TitleKey, language);
        ObjectInfo? site = SheetPositionFormPage.Site(context, objects);
        if (site is null || await resources.CurrentAsync(site.Id, cancellationToken).ConfigureAwait(false) is null)
        {
            return new MiniAppPage(title)
            {
                Empty = texts.Resolve("materials.sheet.no_sheet", language),
                Links = [MiniAppLink.Close(texts.Resolve("app.back.chat", language))],
            };
        }

        MiniAppForm form = new(
            SheetForms.AddFormId,
            [
                new MiniAppField(SheetForms.ObjectField, string.Empty, MiniAppFieldKind.Hidden) { Value = site.Id.ToString(CultureInfo.InvariantCulture) },
                new MiniAppField(SheetForms.PosField, texts.Resolve("materials.app.sheet.add.pos", language), MiniAppFieldKind.Text)
                {
                    Required = true,
                    Hint = texts.Resolve("materials.app.sheet.add.pos.hint", language),
                },
                new MiniAppField(SheetForms.NameField, texts.Resolve("materials.app.sheet.add.name", language), MiniAppFieldKind.Text) { Required = true },
                new MiniAppField(SheetForms.UnitField, texts.Resolve("materials.app.sheet.add.unit", language), MiniAppFieldKind.Text)
                {
                    Value = "шт",
                    Hint = texts.Resolve("materials.app.sheet.add.unit.hint", language),
                },
                new MiniAppField(SheetForms.QtyField, texts.Resolve("materials.app.sheet.add.qty", language), MiniAppFieldKind.Number) { Required = true },
                new MiniAppField(SheetForms.PriceField, texts.Resolve("materials.app.sheet.add.price", language), MiniAppFieldKind.Number)
                {
                    Hint = texts.Resolve("materials.app.sheet.add.price.hint", language),
                },
            ],
            texts.Resolve("materials.app.sheet.form.submit", language))
        {
            Required = texts.Resolve("materials.app.sheet.form.required", language),
        };

        return new MiniAppPage(title)
        {
            Lead = site.Name,
            Form = form,
            Notes = [texts.Resolve("materials.app.sheet.form.note", language)],
            Links = [new MiniAppLink(SheetForms.SheetRoute(site.Id), texts.Resolve("materials.app.sheet.back", language))],
        };
    }
}
