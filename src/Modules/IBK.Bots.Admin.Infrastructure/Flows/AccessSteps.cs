using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Modules;
using IBK.Bots.Core.Ui;

namespace IBK.Bots.Admin.Infrastructure.Flows;

/// <summary>
/// 🔐 Доступи (plan/18 §4, revised 2026-10-06): which module is switched on for whom. The resolution — person, then
/// object, then the global default — is not implemented here; it is what <c>ISettings.Resolve</c> has always done,
/// and this branch only writes the overrides it resolves. The section has one button, «📋 Доступи», the Mini App's
/// list of the switchable modules; a row opens the module's form. One module's whole access is one Mini App form: the global
/// switch, the objects switched on and off by name, the foremen switched on and off by name — a row ticked in
/// neither list is «за замовч.», the absence of an override, which is why it is a separate call and not a write of
/// <c>true</c>. What comes back is shown as the changes it makes, and «✅ Зберегти» writes them one by one.
/// </summary>
internal static class AccessSteps
{
    internal const string ModuleKey = "ac_module";

    // What the form sent back, shown before it is written.
    internal const string EditGlobalKey = "ac_edit_global";
    internal const string EditObjectsOnKey = "ac_edit_objects_on";
    internal const string EditObjectsOffKey = "ac_edit_objects_off";
    internal const string EditPeopleOnKey = "ac_edit_people_on";
    internal const string EditPeopleOffKey = "ac_edit_people_off";

    /// <summary>The form's id and field keys, shared with <see cref="MiniApp.AccessFormPage"/>.</summary>
    internal const string FormId = "access";
    internal const string ModuleField = "module";
    internal const string GlobalField = "global";
    internal const string ObjectsOnField = "objects_on";
    internal const string ObjectsOffField = "objects_off";
    internal const string PeopleOnField = "people_on";
    internal const string PeopleOffField = "people_off";

    private const string AllAction = "all";
    private const string EditAction = "edit";
    private const string SaveAction = "save";
    private const string CancelAction = "cancel";

    private static readonly string[] EditKeys = [EditGlobalKey, EditObjectsOnKey, EditObjectsOffKey, EditPeopleOnKey, EditPeopleOffKey];

    /// <summary>The modules that have an access switch at all; the office and the panel are role-gated (plan/18 §4).</summary>
    internal static IReadOnlyList<string> Switchable { get; } =
        [ModuleCodes.Expenses, ModuleCodes.Staffing, ModuleCodes.Materials];

    public static IEnumerable<IStep> All(
        AdminService service,
        IUserDirectory users,
        IObjectDirectory objects,
        ISettings settings,
        IMiniAppLinks links) =>
    [
        new SectionStep(users, objects, links),
        new CardStep(settings, users, objects, links),
        new EditStep(service, settings, users, objects, links),
    ];

    /// <summary>
    /// 🔐 Доступи, the section (owner 2026-10-06): one button, «📋 Доступи», which is the Mini App's list of the
    /// switchable modules with their global switch; a row opens the module's form, and the form answers here — the
    /// module it names is selected, the changes shown before they are written. No module is a button in the chat.
    /// </summary>
    private sealed record SectionStep(IUserDirectory Users, IObjectDirectory Objects, IMiniAppLinks Links)
        : UiStep(AdminSteps.Access, "admin.access.title", AdminSteps.AccessEdit)
    {
        public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            ScreenOption? all = Links.KeyboardButton(AllAction, context.Text("admin.access.all"), AdminRoutes.Access);
            return Task.FromResult(new Screen(
                Where(context, ModuleCodes.Admin, "admin.access.title"),
                context.Text("admin.access.what"),
                context.Text("admin.access.next"))
            {
                Details = all is null ? [context.Text("admin.form.no_app")] : [],
                Keyboard = all is null ? ScreenKeyboard.Pairs([]) : new ScreenKeyboard([[all]]),
            });
        }

        public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            if (input.WebAppData is not { } sent)
            {
                return Task.FromResult(StepResult.Stay(context.Text("admin.access.hint")));
            }

            if (MiniAppFormAnswer.Parse(sent.Data) is not { } answer
                || answer.Form != FormId
                || answer.Text(ModuleField) is not { } module
                || !Switchable.Contains(module, StringComparer.Ordinal))
            {
                return Task.FromResult(StepResult.Stay(context.Text("admin.form.unreadable")));
            }

            context.Draft.Set(ModuleKey, module);
            Clear(context.Draft);
            return Task.FromResult(Read(context, sent, Users, Objects) is { } hint ? StepResult.Stay(hint) : Advance());
        }
    }

    /// <summary>The module's access as it stands — the global switch and the overrides by name — and «✏️ Редагувати».</summary>
    private sealed record CardStep(ISettings Settings, IUserDirectory Users, IObjectDirectory Objects, IMiniAppLinks Links)
        : UiStep(AdminSteps.AccessScope, "admin.access.title", AdminSteps.Access)
    {
        public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            string module = Module(context);
            AccessState state = AccessState.Of(Settings, module);
            List<string> details =
            [
                context.Text(state.Global ? "admin.access.global.on" : "admin.access.global.off"),
                context.Text("admin.access.card.objects_on", Names(context, state.ObjectsOn, Objects)),
                context.Text("admin.access.card.objects_off", Names(context, state.ObjectsOff, Objects)),
                context.Text("admin.access.card.people_on", Names(context, state.PeopleOn, Users)),
                context.Text("admin.access.card.people_off", Names(context, state.PeopleOff, Users)),
            ];

            ScreenOption? edit = Links.KeyboardButton(EditAction, context.Text("admin.access.edit"), AdminRoutes.AccessForm + "?module=" + module);
            if (edit is null)
            {
                details.Add(context.Text("admin.form.no_app"));
            }

            return Task.FromResult(new Screen(
                Where(context, ModuleCodes.Admin, "admin.access.title"),
                context.Text("admin.access.scope.what", context.Text(ModuleCodes.NameKey(module))),
                context.Text("admin.access.scope.next"))
            {
                Details = details,
                Monospace = true,
                Keyboard = edit is null ? ScreenKeyboard.Pairs([]) : new ScreenKeyboard([[edit]]),
            });
        }

        public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            if (input.WebAppData is { } sent)
            {
                return Task.FromResult(Read(context, sent, Users, Objects) is { } hint ? StepResult.Stay(hint) : StepResult.Next(AdminSteps.AccessEdit));
            }

            return Task.FromResult(StepResult.Stay(context.Text("admin.access.scope.hint")));
        }
    }

    /// <summary>What the form sent back, as the access it would become; «✅ Зберегти» writes what differs, one row at a time.</summary>
    private sealed record EditStep(AdminService Service, ISettings Settings, IUserDirectory Users, IObjectDirectory Objects, IMiniAppLinks Links)
        : UiStep(AdminSteps.AccessEdit, "admin.access.title", AdminSteps.AccessScope)
    {
        public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            string module = Module(context);
            FlowDraft draft = context.Draft;
            ScreenOption? edit = Links.KeyboardButton(EditAction, context.Text("admin.access.edit"), AdminRoutes.AccessForm + "?module=" + module);
            return Task.FromResult(new Screen(
                Where(context, ModuleCodes.Admin, "admin.access.title"),
                context.Text("admin.access.edit.what", context.Text(ModuleCodes.NameKey(module))),
                context.Text("admin.access.edit.next"))
            {
                Details =
                [
                    context.Text(draft.Get<bool>(EditGlobalKey) ? "admin.access.global.on" : "admin.access.global.off"),
                    context.Text("admin.access.card.objects_on", Names(context, draft.GetList<long>(EditObjectsOnKey), Objects)),
                    context.Text("admin.access.card.objects_off", Names(context, draft.GetList<long>(EditObjectsOffKey), Objects)),
                    context.Text("admin.access.card.people_on", Names(context, draft.GetList<long>(EditPeopleOnKey), Users)),
                    context.Text("admin.access.card.people_off", Names(context, draft.GetList<long>(EditPeopleOffKey), Users)),
                ],
                Monospace = true,
                Inline =
                [
                    [InlineButtons.Step(context.Text("admin.people.edit.save"), SaveAction)],
                    [InlineButtons.Step(context.Text("admin.people.form.cancel"), CancelAction), InlineButtons.Menu(context)],
                ],
                Keyboard = edit is null ? ScreenKeyboard.Pairs([]) : new ScreenKeyboard([[edit]]),
            });
        }

        public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            if (input.WebAppData is { } sent)
            {
                return Read(context, sent, Users, Objects) is { } hint ? StepResult.Stay(hint) : StepResult.Redraw();
            }

            switch (input.Button)
            {
                case SaveAction:
                    return await SaveAsync(context, cancellationToken);

                case CancelAction:
                    Clear(context.Draft);
                    return StepResult.Next(AdminSteps.AccessScope) with { Hint = context.Text("admin.form.cancelled") };

                default:
                    return StepResult.Stay(context.Text("admin.access.edit.hint"));
            }
        }

        /// <summary>Every row whose override would change is written; a row that is the same is left alone, so the audit says what changed.</summary>
        private async Task<StepResult> SaveAsync(FlowContext context, CancellationToken cancellationToken)
        {
            string module = Module(context);
            FlowDraft draft = context.Draft;
            AccessState now = AccessState.Of(Settings, module);
            AccessState wanted = new(
                draft.Get<bool>(EditGlobalKey),
                draft.GetList<long>(EditObjectsOnKey),
                draft.GetList<long>(EditObjectsOffKey),
                draft.GetList<long>(EditPeopleOnKey),
                draft.GetList<long>(EditPeopleOffKey));
            long actor = context.User.Id;

            if (wanted.Global != now.Global)
            {
                Result written = await Service.SetAccessAsync(module, scopeType: null, scopeId: 0, wanted.Global, actor, cancellationToken);
                if (!written.IsSuccess)
                {
                    return StepResult.Stay(Service.Explain(written.Error, context.Language));
                }
            }

            foreach ((string scope, IReadOnlyList<long> ids) in new[]
                     {
                         (SettingScopes.ObjectScope, (IReadOnlyList<long>)[.. Objects.Active().Select(static site => site.Id)]),
                         (SettingScopes.UserScope, [.. Users.All().Where(static person => person.IsForeman && person.IsActive).Select(static person => person.Id)]),
                     })
            {
                foreach (long id in ids)
                {
                    bool? before = now.Override(scope, id);
                    bool? after = wanted.Override(scope, id);
                    if (before == after)
                    {
                        continue;
                    }

                    Result written = await Service.SetAccessAsync(module, scope, id, after, actor, cancellationToken);
                    if (!written.IsSuccess)
                    {
                        return StepResult.Stay(Service.Explain(written.Error, context.Language));
                    }
                }
            }

            Clear(draft);
            return StepResult.Next(AdminSteps.AccessScope) with { Hint = context.Text("admin.access.saved") };
        }
    }

    /// <summary>
    /// The form's answer, read into the edit keys: the switch, and four lists of ids the directory has — an object or
    /// a person in both the on and the off list is a form that misbehaved. The hint when it is refused.
    /// </summary>
    private static string? Read(FlowContext context, IncomingWebAppData sent, IUserDirectory users, IObjectDirectory objects)
    {
        string module = Module(context);
        if (MiniAppFormAnswer.Parse(sent.Data) is not { } answer || answer.Form != FormId || answer.Text(ModuleField) != module)
        {
            return context.Text("admin.form.unreadable");
        }

        if (Ids(answer.List(ObjectsOnField), id => objects.FindById(id) is { IsActive: true }) is not { } objectsOn
            || Ids(answer.List(ObjectsOffField), id => objects.FindById(id) is { IsActive: true }) is not { } objectsOff
            || Ids(answer.List(PeopleOnField), id => users.FindById(id) is { IsForeman: true, IsActive: true }) is not { } peopleOn
            || Ids(answer.List(PeopleOffField), id => users.FindById(id) is { IsForeman: true, IsActive: true }) is not { } peopleOff
            || objectsOn.Intersect(objectsOff).Any()
            || peopleOn.Intersect(peopleOff).Any())
        {
            return context.Text("admin.form.unreadable");
        }

        FlowDraft draft = context.Draft;
        draft.Set(EditGlobalKey, answer.Flag(GlobalField));
        draft.SetList(EditObjectsOnKey, objectsOn);
        draft.SetList(EditObjectsOffKey, objectsOff);
        draft.SetList(EditPeopleOnKey, peopleOn);
        draft.SetList(EditPeopleOffKey, peopleOff);
        return null;
    }

    private static List<long>? Ids(IReadOnlyList<string> items, Func<long, bool> known)
    {
        List<long> ids = [];
        foreach (string item in items)
        {
            if (!long.TryParse(item, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || !known(id) || ids.Contains(id))
            {
                return null;
            }

            ids.Add(id);
        }

        return ids;
    }

    private static string Names(FlowContext context, IReadOnlyList<long> ids, IObjectDirectory objects)
    {
        IReadOnlyList<string> names = [.. ids.Select(objects.FindById).Where(static site => site is not null).Select(static site => site!.Name).Order(StringComparer.CurrentCulture)];
        return names.Count == 0 ? context.Text("admin.none") : string.Join(", ", names);
    }

    private static string Names(FlowContext context, IReadOnlyList<long> ids, IUserDirectory users)
    {
        IReadOnlyList<string> names = [.. ids.Select(users.FindById).Where(static person => person is not null).Select(static person => person!.FullName).Order(StringComparer.CurrentCulture)];
        return names.Count == 0 ? context.Text("admin.none") : string.Join(", ", names);
    }

    private static void Clear(FlowDraft draft)
    {
        foreach (string key in EditKeys)
        {
            draft.Remove(key);
        }
    }

    internal static string Module(FlowContext context) =>
        context.Draft.Get<string>(ModuleKey) ?? ModuleCodes.Expenses;

    /// <summary>One module's access as the settings hold it: the global value and the overrides, split on and off.</summary>
    internal sealed record AccessState(bool Global, IReadOnlyList<long> ObjectsOn, IReadOnlyList<long> ObjectsOff, IReadOnlyList<long> PeopleOn, IReadOnlyList<long> PeopleOff)
    {
        public static AccessState Of(ISettings settings, string module)
        {
            string key = MainMenuComposer.AccessSetting(module);
            IReadOnlyList<SettingOverrideInfo> overrides = settings.Describe(key)?.Overrides ?? [];
            return new AccessState(
                settings.Resolve<bool>(key),
                [.. overrides.Where(static item => item.ScopeType == SettingScopes.ObjectScope && item.Value == "true").Select(static item => item.ScopeId)],
                [.. overrides.Where(static item => item.ScopeType == SettingScopes.ObjectScope && item.Value == "false").Select(static item => item.ScopeId)],
                [.. overrides.Where(static item => item.ScopeType == SettingScopes.UserScope && item.Value == "true").Select(static item => item.ScopeId)],
                [.. overrides.Where(static item => item.ScopeType == SettingScopes.UserScope && item.Value == "false").Select(static item => item.ScopeId)]);
        }

        /// <summary>The override of one row: on, off, or none («за замовч.»).</summary>
        public bool? Override(string scope, long id) =>
            scope == SettingScopes.ObjectScope
                ? ObjectsOn.Contains(id) ? true : ObjectsOff.Contains(id) ? false : null
                : PeopleOn.Contains(id) ? true : PeopleOff.Contains(id) ? false : null;
    }
}
