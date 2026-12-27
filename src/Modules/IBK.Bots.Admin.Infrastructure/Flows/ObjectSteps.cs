using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.MasterData;
using IBK.Bots.Core.Ui;

namespace IBK.Bots.Admin.Infrastructure.Flows;

/// <summary>
/// 🏗 Об'єкти (plan/18 §4, revised 2026-10-06): the section with its two buttons, one object's card, and what an
/// administrator does to one. «📋 Усі об'єкти» is the Mini App's list, where a row opens the object's form; «➕ Новий
/// об'єкт» is the form for a new one — the name, a code when the automatic one will not do, and who works on it. Either
/// form comes back as a card in the chat with the code its request numbers are built from, «✏️ Редагувати» to open
/// the form again and «✅ Створити»/«✅ Зберегти» to write it; the archive switch is a toggle on the form of an
/// existing object. A name the directory already has is refused on the spot, with the object that has it. No delete.
/// </summary>
internal static class ObjectSteps
{
    /// <summary>The draft keys this branch owns; prefixed so two branches in one flow cannot collide.</summary>
    internal const string SelectedKey = "ob_id";
    internal const string NameKey = "ob_name";
    internal const string CodeKey = "ob_code";

    /// <summary>The code was typed in the form; it is not the one made from the name.</summary>
    internal const string CodeTypedKey = "ob_code_typed";
    internal const string ForemenKey = "ob_foremen";

    // An existing object's values as the form sent them back, shown before they are written.
    internal const string EditNameKey = "ob_edit_name";
    internal const string EditCodeKey = "ob_edit_code";
    internal const string EditForemenKey = "ob_edit_foremen";
    internal const string EditActiveKey = "ob_edit_active";

    /// <summary>The edit came from a row of the list, not from the card: ◀️ from the card it ends on is the section.</summary>
    internal const string FromListKey = "ob_from_list";

    /// <summary>The form's id and field keys, shared with <see cref="MiniApp.ObjectFormPage"/>.</summary>
    internal const string FormId = "object";
    internal const string NameField = "name";
    internal const string CodeField = "code";
    internal const string ForemenField = "foremen";
    internal const string ObjectField = "object";
    internal const string ActiveField = "active";

    private const string NewAction = "new";
    private const string AllAction = "all";
    private const string CreateAction = "create";
    private const string SaveAction = "save";
    private const string CancelAction = "cancel";
    private const string FormAction = "form";
    private const string EditAction = "edit";

    private static readonly string[] NewKeys = [NameKey, CodeKey, CodeTypedKey, ForemenKey];
    private static readonly string[] EditKeys = [EditNameKey, EditCodeKey, EditForemenKey, EditActiveKey];

    public static IEnumerable<IStep> All(
        AdminService service,
        IObjectDirectory objects,
        IUserDirectory users,
        IMiniAppLinks links) =>
    [
        new SectionStep(objects, users, links),
        new CardStep(objects, users, links),
        new EditStep(service, objects, users, links),
        new FormStep(service, objects, users, links),
    ];

    /// <summary>
    /// 🏗 Об'єкти, the section (owner 2026-10-06: «всього дві кнопки»): «📋 Усі об'єкти» opens the Mini App's list,
    /// where a row opens the object's form, and «➕ Новий об'єкт» the form for a new one. No object is listed as a
    /// button any more. The form a row opened answers here: with the object's id it is that object's edit, shown
    /// before it is written; without one it is a new object, shown on its card.
    /// </summary>
    private sealed record SectionStep(IObjectDirectory Objects, IUserDirectory Users, IMiniAppLinks Links)
        : UiStep(AdminSteps.Objects, "admin.objects.title", AdminSteps.ObjectForm)
    {
        public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            ScreenOption? all = Links.KeyboardButton(AllAction, context.Text("admin.objects.all"), AdminRoutes.Objects);
            List<IReadOnlyList<ScreenOption>> rows = [];
            if (all is not null)
            {
                rows.Add([all]);
            }

            rows.Add([context.Option(NewAction, "admin.objects.new")]);
            return Task.FromResult(new Screen(
                Where(context, ModuleCodes.Admin, "admin.objects.title"),
                context.Text("admin.objects.what", Objects.All().Count.ToString(CultureInfo.InvariantCulture)),
                context.Text("admin.objects.next"))
            {
                Details = all is null ? [context.Text("admin.form.no_app")] : [],
                Keyboard = new ScreenKeyboard(rows),
            });
        }

        public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            if (input.WebAppData is { } sent)
            {
                return Task.FromResult(FromForm(context, sent));
            }

            if (input.Button == NewAction)
            {
                Clear(context.Draft, NewKeys);
                return Task.FromResult(StepResult.Next(AdminSteps.ObjectForm));
            }

            return Task.FromResult(StepResult.Stay(context.Text("admin.objects.hint")));
        }

        /// <summary>A form that came from the list: an object's edit when it names one, a new object otherwise.</summary>
        private StepResult FromForm(FlowContext context, IncomingWebAppData sent)
        {
            FlowDraft draft = context.Draft;
            if (MiniAppFormAnswer.Parse(sent.Data) is not { } answer || answer.Form != FormId)
            {
                return StepResult.Stay(context.Text("admin.form.unreadable"));
            }

            if (answer.Text(ObjectField) is { } named)
            {
                if (!long.TryParse(named, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || Objects.FindById(id) is not { } site)
                {
                    return StepResult.Stay(context.Text("admin.objects.gone"));
                }

                if (Received(context, sent, site, Objects, Users) is { } hint)
                {
                    return StepResult.Stay(hint);
                }

                draft.Set(SelectedKey, site.Id);
                draft.Set(FromListKey, true);
                return StepResult.Next(AdminSteps.ObjectEdit);
            }

            Clear(draft, NewKeys);
            return Fill(context, sent, Objects, Users) is { } refused
                ? StepResult.Stay(refused)
                : StepResult.Next(AdminSteps.ObjectForm) with { Hint = context.Text("admin.objects.form.form_filled") };
        }
    }

    /// <summary>
    /// One object: what it is, who works on it, and «✏️ Редагувати» on the keyboard — the archive switch is on the
    /// form since 2026-10-06, so nothing is left under the card but the way back.
    /// </summary>
    private sealed record CardStep(IObjectDirectory Objects, IUserDirectory Users, IMiniAppLinks Links)
        : UiStep(AdminSteps.ObjectCard, "admin.objects.title", AdminSteps.Objects)
    {
        public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            if (Selected(context, Objects) is not { } site)
            {
                return Task.FromResult(AdminCards.Gone(context, "admin.objects.gone"));
            }

            List<string> details = [.. AdminCards.Site(context, site, Users)];
            ScreenOption? edit = Links.KeyboardButton(EditAction, context.Text("admin.objects.edit"), MiniAppRoutes.With(AdminRoutes.ObjectForm, "object", site.Id));
            if (edit is null)
            {
                details.Add(context.Text("admin.form.no_app"));
            }

            return Task.FromResult(new Screen(
                Where(context, ModuleCodes.Admin, "admin.objects.title"),
                site.Name,
                context.Text("admin.objects.card.next"))
            {
                Details = details,
                Monospace = true,
                Inline = [InlineButtons.Navigation(context)],
                Keyboard = edit is null ? ScreenKeyboard.Pairs([]) : new ScreenKeyboard([[edit]]),
            });
        }

        public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            if (Selected(context, Objects) is not { } site)
            {
                return Task.FromResult(StepResult.Next(AdminSteps.Objects));
            }

            if (input.WebAppData is { } sent)
            {
                context.Draft.Remove(FromListKey);
                return Task.FromResult(Received(context, sent, site, Objects, Users) is { } hint
                    ? StepResult.Stay(hint)
                    : StepResult.Next(AdminSteps.ObjectEdit));
            }

            return Task.FromResult(StepResult.Stay(context.Text("admin.objects.card.hint")));
        }
    }

    /// <summary>
    /// What the form sent back for an object that exists, before it is written: the card as it would become, «✅
    /// Зберегти» under it and «✏️ Редагувати» to open the form again on these values. The name and the code go
    /// through the administration service (which refuses a taken one in its own words), the foremen after them.
    /// </summary>
    private sealed record EditStep(AdminService Service, IObjectDirectory Objects, IUserDirectory Users, IMiniAppLinks Links)
        : UiStep(AdminSteps.ObjectEdit, "admin.objects.edit.title", AdminSteps.ObjectCard)
    {
        public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            if (Selected(context, Objects) is not { } site)
            {
                return Task.FromResult(AdminCards.Gone(context, "admin.objects.gone"));
            }

            FlowDraft draft = context.Draft;
            string code = draft.Get<string>(EditCodeKey) ?? site.Code;
            ScreenOption? edit = Links.KeyboardButton(EditAction, context.Text("admin.objects.edit"), MiniAppRoutes.With(AdminRoutes.ObjectForm, "object", site.Id));
            return Task.FromResult(new Screen(
                Where(context, ModuleCodes.Admin, "admin.objects.edit.title"),
                context.Text("admin.objects.edit.what", site.Name),
                context.Text("admin.objects.edit.next"))
            {
                Details =
                [
                    context.Text("admin.objects.form.name", draft.Get<string>(EditNameKey) ?? site.Name),
                    context.Text("admin.objects.form.code", code),
                    context.Text("admin.objects.form.numbers", code + "-00001"),
                    context.Text("admin.objects.form.foremen", ForemenNames(context, draft.GetList<long>(EditForemenKey), Users)),
                    context.Text(Active(draft, site) ? "admin.objects.card.active" : "admin.objects.card.archived"),
                ],
                Monospace = true,
                Inline =
                [
                    [InlineButtons.Step(context.Text("admin.objects.edit.save"), SaveAction)],
                    [InlineButtons.Step(context.Text("admin.objects.form.cancel"), CancelAction), InlineButtons.Menu(context)],
                ],
                Keyboard = edit is null ? ScreenKeyboard.Pairs([]) : new ScreenKeyboard([[edit]]),
            });
        }

        public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            if (Selected(context, Objects) is not { } site)
            {
                return StepResult.Next(AdminSteps.Objects);
            }

            FlowDraft draft = context.Draft;
            if (input.WebAppData is { } sent)
            {
                return Received(context, sent, site, Objects, Users) is { } hint ? StepResult.Stay(hint) : StepResult.Redraw();
            }

            switch (input.Button)
            {
                case SaveAction:
                    long actor = context.User.Id;
                    string? name = draft.Get<string>(EditNameKey);
                    string? code = draft.Get<string>(EditCodeKey);
                    if ((name is not null && name != site.Name) || (code is not null && code != site.Code))
                    {
                        Result<ObjectInfo> edited = await Service.EditObjectAsync(
                            site.Id,
                            name == site.Name ? null : name,
                            code == site.Code ? null : code,
                            actor,
                            cancellationToken);
                        if (!edited.IsSuccess)
                        {
                            return StepResult.Stay(Service.Explain(edited.Error, context.Language));
                        }
                    }

                    IReadOnlyList<long> foremen = draft.GetList<long>(EditForemenKey);
                    if (!foremen.Order().SequenceEqual(Assigned(site, Users).Order()))
                    {
                        Result<ObjectInfo> assigned = await Service.AssignForemenAsync(site.Id, foremen, actor, cancellationToken);
                        if (!assigned.IsSuccess)
                        {
                            return StepResult.Stay(Service.Explain(assigned.Error, context.Language));
                        }
                    }

                    // ⏸/▶️ from the form (2026-10-06): the archive switch is a toggle on the form, not a button.
                    if (Active(draft, site) != site.IsActive)
                    {
                        Result<ObjectInfo> switched = await Service.SetObjectStatusAsync(
                            site.Id,
                            Active(draft, site) ? ObjectStatuses.Active : ObjectStatuses.Archived,
                            actor,
                            cancellationToken);
                        if (!switched.IsSuccess)
                        {
                            return StepResult.Stay(Service.Explain(switched.Error, context.Language));
                        }
                    }

                    Clear(draft, EditKeys);
                    return ToCard(draft) with { Hint = context.Text("admin.objects.saved") };

                case CancelAction:
                    Clear(draft, EditKeys);
                    return ToCard(draft) with { Hint = context.Text("admin.form.cancelled") };

                default:
                    return StepResult.Stay(context.Text("admin.objects.edit.hint"));
            }
        }
    }

    /// <summary>
    /// ➕ Новий об'єкт: the Mini App form, then the card — the name, the code (made from the name unless one was
    /// typed) and the request numbers that code gives, who works on it — with «✅ Створити» under it and
    /// «✏️ Редагувати» to open the form again. Nothing is written until ✅.
    /// </summary>
    private sealed record FormStep(AdminService Service, IObjectDirectory Objects, IUserDirectory Users, IMiniAppLinks Links)
        : UiStep(AdminSteps.ObjectForm, "admin.objects.new.title", AdminSteps.ObjectCard)
    {
        public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            FlowDraft draft = context.Draft;
            if (draft.Get<string>(NameKey) is not { } name)
            {
                ScreenOption? form = Links.KeyboardButton(FormAction, context.Text("admin.objects.form.open"), AdminRoutes.ObjectForm);
                return Task.FromResult(new Screen(
                    Where(context, ModuleCodes.Admin, "admin.objects.new.title"),
                    context.Text(form is null ? "admin.objects.form.ask.no_app" : "admin.objects.form.ask"),
                    context.Text("admin.objects.form.ask.next"))
                {
                    Details = form is null ? [context.Text("admin.form.no_app")] : [],
                    Keyboard = form is null ? ScreenKeyboard.Pairs([]) : new ScreenKeyboard([[form]]),
                });
            }

            string? code = draft.Get<string>(CodeKey);
            string empty = context.Text("admin.form.empty");
            List<string> details =
            [
                context.Text("admin.objects.form.name", name),
                code is null
                    ? context.Text("admin.objects.form.code", empty)
                    : context.Text(draft.Get<bool>(CodeTypedKey) ? "admin.objects.form.code" : "admin.objects.form.code.auto", code),
            ];

            if (code is not null)
            {
                details.Add(context.Text("admin.objects.form.numbers", code + "-00001"));
            }

            details.Add(context.Text("admin.objects.form.foremen", ForemenNames(context, draft.GetList<long>(ForemenKey), Users)));

            ScreenOption? edit = Links.KeyboardButton(EditAction, context.Text("admin.objects.edit"), AdminRoutes.ObjectForm);
            return Task.FromResult(new Screen(
                Where(context, ModuleCodes.Admin, "admin.objects.new.title"),
                context.Text("admin.objects.form.what"),
                context.Text("admin.objects.form.next"))
            {
                Details = details,
                Monospace = true,
                Inline =
                [
                    [InlineButtons.Step(context.Text("admin.objects.form.create"), CreateAction)],
                    [InlineButtons.Step(context.Text("admin.objects.form.cancel"), CancelAction), InlineButtons.Menu(context)],
                ],
                Keyboard = edit is null ? ScreenKeyboard.Pairs([]) : new ScreenKeyboard([[edit]]),
            });
        }

        public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            FlowDraft draft = context.Draft;
            if (input.WebAppData is { } sent)
            {
                return FromForm(context, sent);
            }

            switch (input.Button)
            {
                case CreateAction:
                    return await CreateAsync(context, cancellationToken);

                case CancelAction:
                    Clear(draft, NewKeys);
                    return StepResult.Next(AdminSteps.Back) with { Hint = context.Text("admin.form.cancelled") };

                default:
                    return StepResult.Stay(context.Text(draft.Has(NameKey) ? "admin.objects.form.hint" : "admin.objects.form.ask.hint"));
            }
        }

        /// <summary>The form came back for a new object: into the draft, then the card; the refusal stays on the screen.</summary>
        private StepResult FromForm(FlowContext context, IncomingWebAppData sent) =>
            Fill(context, sent, Objects, Users) is { } refused
                ? StepResult.Stay(refused)
                : StepResult.Redraw(context.Text(context.Draft.Has(CodeKey) ? "admin.objects.form.form_filled" : "admin.objects.form.no_code"));

        private async Task<StepResult> CreateAsync(FlowContext context, CancellationToken cancellationToken)
        {
            FlowDraft draft = context.Draft;
            if (draft.Get<string>(NameKey) is not { } name)
            {
                return StepResult.Stay(context.Text("admin.objects.form.need_name"));
            }

            if (draft.Get<string>(CodeKey) is not { } code)
            {
                return StepResult.Stay(context.Text("admin.objects.form.no_code"));
            }

            Result<ObjectInfo> created = await Service.CreateObjectAsync(code, name, context.User.Id, cancellationToken);
            if (!created.TryGet(out ObjectInfo? site))
            {
                return StepResult.Stay(Service.Explain(created.Error, context.Language));
            }

            IReadOnlyList<long> foremen = draft.GetList<long>(ForemenKey);
            if (foremen.Count > 0)
            {
                Result<ObjectInfo> assigned = await Service.AssignForemenAsync(site.Id, foremen, context.User.Id, cancellationToken);
                if (!assigned.IsSuccess)
                {
                    // The object exists; the card shows it without the foremen, and says why.
                    draft.Set(SelectedKey, site.Id);
                    Clear(draft, NewKeys);
                    return StepResult.Open(AdminSteps.ObjectCard, from: AdminSteps.Objects) with { Hint = Service.Explain(assigned.Error, context.Language) };
                }
            }

            Clear(draft, NewKeys);

            // The card of the new object, reached as if from the list: ◀️ from it is the list, not the form.
            draft.Set(SelectedKey, site.Id);
            return StepResult.Open(AdminSteps.ObjectCard, from: AdminSteps.Objects) with
            {
                Hint = context.Text("admin.objects.created"),
            };
        }
    }

    /// <summary>What the object form sent back, checked; <see cref="Error"/> is the sentence for the card when it is refused.</summary>
    private sealed record FormReading(string? Name, string? Code, IReadOnlyList<long> Foremen, bool? Active, string? Error = null)
    {
        public static FormReading Refused(string error) => new(null, null, [], null, error);
    }

    /// <summary>
    /// The form's answer for a new object, into the new keys: the name, checked against every object the directory has
    /// — the archive too: a finished «Липки» and a new «липки » are the same site to anybody reading a report; the
    /// code typed, or made from the name (none when every root is taken — the card says so); the foremen, each one
    /// the directory has. The hint when it is refused.
    /// </summary>
    private static string? Fill(FlowContext context, IncomingWebAppData sent, IObjectDirectory objects, IUserDirectory users)
    {
        if (ReadForm(context, sent, objects, users, except: null) is not { } read)
        {
            return context.Text("admin.form.unreadable");
        }

        if (read.Error is { } error)
        {
            return error;
        }

        FlowDraft draft = context.Draft;
        draft.Set(NameKey, read.Name!);
        draft.SetList(ForemenKey, read.Foremen);
        if (read.Code is { } typed)
        {
            draft.Set(CodeKey, typed);
            draft.Set(CodeTypedKey, true);
            return null;
        }

        draft.Remove(CodeTypedKey);
        if (ObjectCode.Free(read.Name!, code => objects.FindByCode(code) is not null, ObjectCode.ShortRootLength) is { } free)
        {
            draft.Set(CodeKey, free);
        }
        else
        {
            draft.Remove(CodeKey);
        }

        return null;
    }

    /// <summary>
    /// From the check screen to the object's card: back along the path when the card is on it, or — when a row of the
    /// list opened the form — as if the card had been opened from the section, so ◀️ from it is the section.
    /// </summary>
    private static StepResult ToCard(FlowDraft draft)
    {
        bool fromList = draft.Get<bool>(FromListKey);
        draft.Remove(FromListKey);
        return fromList ? StepResult.Open(AdminSteps.ObjectCard, from: AdminSteps.Objects) : StepResult.Next(AdminSteps.ObjectCard);
    }

    /// <summary>Whether the check screen says the object works: the form's switch, or the row when the form had none.</summary>
    private static bool Active(FlowDraft draft, ObjectInfo site) =>
        draft.Has(EditActiveKey) ? draft.Get<bool>(EditActiveKey) : site.IsActive;

    /// <summary>The form's answer for an existing object, read into the edit keys; the hint when it is refused.</summary>
    private static string? Received(FlowContext context, IncomingWebAppData sent, ObjectInfo site, IObjectDirectory objects, IUserDirectory users)
    {
        if (ReadForm(context, sent, objects, users, except: site.Id) is not { } read)
        {
            return context.Text("admin.form.unreadable");
        }

        if (read.Error is { } error)
        {
            return error;
        }

        FlowDraft draft = context.Draft;
        draft.Set(EditNameKey, read.Name!);
        draft.Set(EditCodeKey, read.Code ?? site.Code);
        draft.SetList(EditForemenKey, read.Foremen);
        draft.Set(EditActiveKey, read.Active ?? site.IsActive);
        return null;
    }

    /// <summary>
    /// The form's answer as the chat would have taken it typed: a name of the panel's length that no other object has,
    /// a code of the column's own rule that no other object has (or none, which means the one made from the name),
    /// and foremen the directory has. Null when what came back is not this form at all.
    /// </summary>
    private static FormReading? ReadForm(FlowContext context, IncomingWebAppData sent, IObjectDirectory objects, IUserDirectory users, long? except)
    {
        if (MiniAppFormAnswer.Parse(sent.Data) is not { } answer || answer.Form != FormId)
        {
            return null;
        }

        // Which object the form is about must be the one on screen: another object's edit here, or any edit on the
        // new object's screen, is a form opened for another screen — not an answer to this one.
        if (answer.Text(ObjectField) != except?.ToString(CultureInfo.InvariantCulture))
        {
            return null;
        }

        if (Names.Clean(answer.Text(NameField)) is not { } name)
        {
            return FormReading.Refused(context.Text("admin.objects.new.name.hint"));
        }

        if (objects.FindByName(name) is { } twin && twin.Id != except)
        {
            return FormReading.Refused(context.Text("admin.objects.form.name_taken", twin.Name, twin.Code));
        }

        string? code = null;
        if (answer.Text(CodeField) is { } typed)
        {
            code = typed.ToUpperInvariant();
            if (code.Length is < 2 or > ObjectCode.MaxLength
                || !char.IsAsciiLetterOrDigit(code[0])
                || !code.All(static character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
            {
                return FormReading.Refused(context.Text("admin.objects.new.code.hint"));
            }

            if (objects.FindByCode(code) is { } other && other.Id != except)
            {
                return FormReading.Refused(context.Text("admin.objects.form.code_taken", code, other.Name));
            }
        }

        List<long> foremen = [];
        foreach (string item in answer.List(ForemenField))
        {
            if (!long.TryParse(item, NumberStyles.None, CultureInfo.InvariantCulture, out long id)
                || users.FindById(id) is not { IsForeman: true, IsActive: true })
            {
                return FormReading.Refused(context.Text("admin.form.unreadable"));
            }

            foremen.Add(id);
        }

        return new FormReading(name, code, foremen, answer.Has(ActiveField) ? answer.Flag(ActiveField) : null);
    }

    /// <summary>The foremen assigned to a site by name, as the card lists them and the form ticks them.</summary>
    internal static IReadOnlyList<long> Assigned(ObjectInfo site, IUserDirectory users) =>
        [.. users.All().Where(person => person.IsForeman && person.IsActive && person.IsAssignedTo(site.Id)).Select(static person => person.Id)];

    private static string ForemenNames(FlowContext context, IReadOnlyList<long> ids, IUserDirectory users)
    {
        IReadOnlyList<string> names =
        [
            .. ids.Select(users.FindById)
                .Where(static person => person is not null)
                .Select(static person => person!.FullName)
                .OrderBy(static name => name, StringComparer.CurrentCulture),
        ];
        return names.Count == 0 ? context.Text("admin.none") : string.Join(", ", names);
    }

    private static void Clear(FlowDraft draft, IEnumerable<string> keys)
    {
        foreach (string key in keys)
        {
            draft.Remove(key);
        }
    }

    internal static ObjectInfo? Selected(FlowContext context, IObjectDirectory objects)
    {
        long id = context.Draft.Get<long>(SelectedKey);
        return id == 0 ? null : objects.FindById(id);
    }

    /// <summary>Objects as the panel lists them: working sites first, then the archive, each alphabetically.</summary>
    internal static IReadOnlyList<ObjectInfo> Ordered(IObjectDirectory objects) =>
        [.. objects.All()
            .OrderByDescending(static item => item.IsActive)
            .ThenBy(static item => item.Name, StringComparer.CurrentCulture)];
}

/// <summary>The one rule every typed name in this panel follows.</summary>
internal static class Names
{
    /// <summary>A name with its spaces tidied, or null when there is not enough of one to store.</summary>
    public static string? Clean(string? text)
    {
        string name = ObjectAdministration.Normalised(text ?? string.Empty);
        return name.Length is >= 2 and <= 200 ? name : null;
    }
}
