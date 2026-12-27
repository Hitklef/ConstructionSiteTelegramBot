using System.Globalization;
using IBK.Bots.Admin.Infrastructure.Flows;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Reminders;

namespace IBK.Bots.Admin.Infrastructure.MiniApp;

/// <summary>
/// The person form (plan/18 revision 2026-10-06): every field of a person on one page, filled from what the chat
/// already knows and sent back into it. Without <c>?user=</c> it is the new person's — prefilled from the panel's
/// draft when the administrator is on that screen (the picker's name and account, the roles ticked on the card, or a
/// previous answer of this very form). With <c>?user=</c> it is an existing person's — from the row, or from the
/// values the form sent last time when the administrator is still looking at them — and carries their id back
/// hidden, so the list's row can open it and the chat knows whose edit came in, with the ⏸/▶️ switch as a field
/// (never on one's own form: the service refuses that anyway). Nothing here writes: the answer is read by
/// <see cref="PeopleSteps"/> as if typed.
/// </summary>
internal sealed class PersonFormPage(IUserDirectory users, IObjectDirectory objects, IDraftAdministration drafts, ITexts texts) : IMiniAppPageProvider
{
    public string Route => AdminRoutes.PersonForm;

    public string ModuleCode => ModuleCodes.Admin;

    public string TitleKey => "admin.app.person.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Admin];

    /// <summary>Reached from the chat's buttons only: without a conversation to answer into, the form has nowhere to go.</summary>
    public bool OnHome => false;

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        DraftSnapshot? draft = await FormPages.DraftOfAsync(drafts, context, cancellationToken).ConfigureAwait(false);
        FlowDraft values = draft?.Draft ?? new FlowDraft();

        UserInfo? person = context.Query.Number("user") is { } id ? users.FindById(id) : null;
        if (context.Query.Number("user") is not null && person is null)
        {
            return new MiniAppPage(texts.Resolve(TitleKey, language))
            {
                Empty = texts.Resolve("admin.people.gone", language),
                Links = [MiniAppLink.Close(texts.Resolve("app.back.chat", language))],
            };
        }

        string? name;
        string? phone;
        IReadOnlyList<string> roles;
        IReadOnlyList<long> sites;
        bool all;
        string lang;
        bool accountKnown;
        bool active = true;
        if (person is null)
        {
            // The new person: what the panel's screen already has, when the administrator is on it.
            bool onForm = draft?.StepCode == AdminSteps.PersonForm;
            name = onForm ? values.Get<string>(PeopleSteps.NameKey) : null;
            phone = onForm ? values.Get<string>(PeopleSteps.PhoneKey) : null;
            roles = onForm ? values.GetList<string>(PeopleSteps.RolesKey) : [];
            sites = onForm ? values.GetList<long>(PeopleSteps.ObjectsKey) : [];
            all = onForm && values.Get<bool>(PeopleSteps.AllObjectsKey);
            lang = (onForm ? values.Get<string>(PeopleSteps.LanguageKey) : null) ?? Languages.Default;
            accountKnown = onForm && PeopleSteps.Account(values) is not null;
        }
        else
        {
            // Somebody who exists: the form's last answer while it is being looked at, otherwise the row.
            bool onEdit = draft?.StepCode == AdminSteps.PersonEdit && values.Get<long>(PeopleSteps.SelectedKey) == person.Id;
            name = (onEdit ? values.Get<string>(PeopleSteps.EditNameKey) : null) ?? person.FullName;
            phone = onEdit ? values.Get<string>(PeopleSteps.EditPhoneKey) : person.Phone;
            roles = onEdit ? values.GetList<string>(PeopleSteps.EditRolesKey) : person.Roles;
            sites = onEdit ? values.GetList<long>(PeopleSteps.EditObjectsKey) : person.ObjectIds;
            all = onEdit ? values.Get<bool>(PeopleSteps.EditAllKey) : person.AllObjects;
            lang = (onEdit ? values.Get<string>(PeopleSteps.EditLanguageKey) : null) ?? person.Language;
            accountKnown = person.TelegramUserId is not null;
            active = onEdit && values.Has(PeopleSteps.EditActiveKey) ? values.Get<bool>(PeopleSteps.EditActiveKey) : person.IsActive;
        }

        List<MiniAppField> fields =
        [
                new MiniAppField(PeopleSteps.NameField, texts.Resolve("admin.app.person.name", language), MiniAppFieldKind.Text)
                {
                    Value = name,
                    Required = true,
                    Hint = texts.Resolve("admin.app.person.name.hint", language),
                },
                new MiniAppField(PeopleSteps.PhoneField, texts.Resolve("admin.app.person.phone", language), MiniAppFieldKind.Phone)
                {
                    Value = phone,
                    Required = !accountKnown,
                    Hint = texts.Resolve(accountKnown ? "admin.app.person.phone.optional" : "admin.app.person.phone.hint", language),
                },
                new MiniAppField(PeopleSteps.RolesField, texts.Resolve("admin.app.person.roles", language), MiniAppFieldKind.Ticks)
                {
                    Values = roles,
                    Required = true,
                    Options = [.. RoleCodes.Assignable.Select(role => new MiniAppOption(role, AdminCards.RoleSign(role) + " " + texts.Resolve(RoleCodes.NameKey(role), language)))],
                    Hint = texts.Resolve("admin.app.person.roles.hint", language),
                },
                new MiniAppField(PeopleSteps.AllObjectsField, texts.Resolve("admin.people.objects.all", language), MiniAppFieldKind.Toggle)
                {
                    Value = all ? "1" : null,
                    Hint = texts.Resolve("admin.people.objects.all.about", language),
                },
                new MiniAppField(PeopleSteps.ObjectsField, texts.Resolve("admin.app.person.objects", language), MiniAppFieldKind.Ticks)
                {
                    Values = [.. sites.Select(static id => id.ToString(CultureInfo.InvariantCulture))],
                    Options = [.. ObjectSteps.Ordered(objects).Where(static site => site.IsActive).Select(static site => new MiniAppOption(site.Id.ToString(CultureInfo.InvariantCulture), site.Name))],
                    Hint = texts.Resolve("admin.app.person.objects.hint", language),
                },
                new MiniAppField(PeopleSteps.LanguageField, texts.Resolve("admin.app.person.language", language), MiniAppFieldKind.Choice)
                {
                    Value = lang,
                    Options = [.. Languages.All.Select(code => new MiniAppOption(code, texts.Resolve("lang." + code, language)))],
                },
        ];

        if (person is not null)
        {
            fields.Add(new MiniAppField(PeopleSteps.UserField, string.Empty, MiniAppFieldKind.Hidden) { Value = person.Id.ToString(CultureInfo.InvariantCulture) });
            if (person.Id != context.Person.Id)
            {
                fields.Add(new MiniAppField(PeopleSteps.ActiveField, texts.Resolve("admin.app.person.active", language), MiniAppFieldKind.Toggle)
                {
                    Value = active ? "1" : null,
                    Hint = texts.Resolve("admin.app.person.active.hint", language),
                });
            }
        }

        MiniAppForm form = new(PeopleSteps.FormId, fields, texts.Resolve("admin.app.form.submit", language))
        {
            Required = texts.Resolve("admin.app.form.required", language),
        };

        return new MiniAppPage(texts.Resolve(person is null ? TitleKey : "admin.app.person.edit.title", language))
        {
            Lead = person is null ? texts.Resolve("admin.app.person.lead", language) : person.FullName,
            Form = form,
            Notes = [texts.Resolve("admin.app.form.note", language)],
        };
    }
}

/// <summary>
/// The object form (plan/18 revision 2026-10-06): the name, the code when the one made from the name will not do,
/// and who works on it. Without <c>?object=</c> it is the new object's, with it an existing one's — its id carried
/// back hidden and the archive switch a field; prefilled the same way as the person form, and answered into the chat
/// the same way.
/// </summary>
internal sealed class ObjectFormPage(IObjectDirectory objects, IUserDirectory users, IDraftAdministration drafts, ITexts texts) : IMiniAppPageProvider
{
    public string Route => AdminRoutes.ObjectForm;

    public string ModuleCode => ModuleCodes.Admin;

    public string TitleKey => "admin.app.object.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Admin];

    public bool OnHome => false;

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        DraftSnapshot? draft = await FormPages.DraftOfAsync(drafts, context, cancellationToken).ConfigureAwait(false);
        FlowDraft values = draft?.Draft ?? new FlowDraft();

        ObjectInfo? site = context.Query.Number("object") is { } id ? objects.FindById(id) : null;
        if (context.Query.Number("object") is not null && site is null)
        {
            return new MiniAppPage(texts.Resolve(TitleKey, language))
            {
                Empty = texts.Resolve("admin.objects.gone", language),
                Links = [MiniAppLink.Close(texts.Resolve("app.back.chat", language))],
            };
        }

        string? name;
        string? code;
        IReadOnlyList<long> foremen;
        bool active = true;
        if (site is null)
        {
            bool onForm = draft?.StepCode == AdminSteps.ObjectForm;
            name = onForm ? values.Get<string>(ObjectSteps.NameKey) : null;
            // Only a code that was typed comes back into the field: the automatic one is the blank's meaning.
            code = onForm && values.Get<bool>(ObjectSteps.CodeTypedKey) ? values.Get<string>(ObjectSteps.CodeKey) : null;
            foremen = onForm ? values.GetList<long>(ObjectSteps.ForemenKey) : [];
        }
        else
        {
            bool onEdit = draft?.StepCode == AdminSteps.ObjectEdit && values.Get<long>(ObjectSteps.SelectedKey) == site.Id;
            name = (onEdit ? values.Get<string>(ObjectSteps.EditNameKey) : null) ?? site.Name;
            code = (onEdit ? values.Get<string>(ObjectSteps.EditCodeKey) : null) ?? site.Code;
            foremen = onEdit ? values.GetList<long>(ObjectSteps.EditForemenKey) : ObjectSteps.Assigned(site, users);
            active = onEdit && values.Has(ObjectSteps.EditActiveKey) ? values.Get<bool>(ObjectSteps.EditActiveKey) : site.IsActive;
        }

        List<MiniAppField> fields =
        [
                new MiniAppField(ObjectSteps.NameField, texts.Resolve("admin.app.object.name", language), MiniAppFieldKind.Text)
                {
                    Value = name,
                    Required = true,
                    Hint = texts.Resolve("admin.app.object.name.hint", language),
                },
                new MiniAppField(ObjectSteps.CodeField, texts.Resolve("admin.app.object.code", language), MiniAppFieldKind.Text)
                {
                    Value = code,
                    Hint = texts.Resolve(site is null ? "admin.app.object.code.hint" : "admin.app.object.code.edit.hint", language),
                },
                new MiniAppField(ObjectSteps.ForemenField, texts.Resolve("admin.app.object.foremen", language), MiniAppFieldKind.Ticks)
                {
                    Values = [.. foremen.Select(static id => id.ToString(CultureInfo.InvariantCulture))],
                    Options =
                    [
                        .. users.All()
                            .Where(static person => person.IsForeman && person.IsActive)
                            .OrderBy(static person => person.FullName, StringComparer.CurrentCulture)
                            .Select(static person => new MiniAppOption(person.Id.ToString(CultureInfo.InvariantCulture), person.AllObjects ? person.FullName + " 🌐" : person.FullName)),
                    ],
                    Hint = texts.Resolve("admin.app.object.foremen.hint", language),
                },
        ];

        if (site is not null)
        {
            fields.Add(new MiniAppField(ObjectSteps.ObjectField, string.Empty, MiniAppFieldKind.Hidden) { Value = site.Id.ToString(CultureInfo.InvariantCulture) });
            fields.Add(new MiniAppField(ObjectSteps.ActiveField, texts.Resolve("admin.app.object.active", language), MiniAppFieldKind.Toggle)
            {
                Value = active ? "1" : null,
                Hint = texts.Resolve("admin.app.object.active.hint", language),
            });
        }

        MiniAppForm form = new(ObjectSteps.FormId, fields, texts.Resolve("admin.app.form.submit", language))
        {
            Required = texts.Resolve("admin.app.form.required", language),
        };

        return new MiniAppPage(texts.Resolve(site is null ? TitleKey : "admin.app.object.edit.title", language))
        {
            Lead = site is null ? texts.Resolve("admin.app.object.lead", language) : site.Name,
            Form = form,
            Notes = [texts.Resolve("admin.app.form.note", language)],
        };
    }
}

/// <summary>
/// The reminder-rule form (plan/18 revision 2026-10-06): the six answers of a rule on one page — a kind a module
/// registered, whom it is for (an object or one foreman), the time, the days, and whether to skip people who have
/// already sent something. Prefilled from the panel's draft when the administrator is looking at a rule's sentence.
/// With <c>?rule=</c> it is an existing rule's: the sentence it is, and its status — running, paused, deleted — which
/// is all a rule can change (the service creates and switches; it does not edit).
/// </summary>
internal sealed class RuleFormPage(ReminderKindRegistry kinds, IReminderRules rules, IUserDirectory users, IObjectDirectory objects, IDraftAdministration drafts, ITexts texts) : IMiniAppPageProvider
{
    public string Route => AdminRoutes.RuleForm;

    public string ModuleCode => ModuleCodes.Admin;

    public string TitleKey => "admin.app.rule.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Admin];

    public bool OnHome => false;

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        DraftSnapshot? draft = await FormPages.DraftOfAsync(drafts, context, cancellationToken).ConfigureAwait(false);
        FlowDraft values = draft?.Draft ?? new FlowDraft();
        if (context.Query.Number("rule") is { } id)
        {
            return await StatusAsync(context, id, draft, cancellationToken).ConfigureAwait(false);
        }

        bool onForm = draft?.StepCode == AdminSteps.RuleForm;

        string scope = (onForm ? values.Get<string>(ReminderSteps.ScopeKey) : null) ?? ReminderScopes.ObjectScope;
        long target = onForm ? values.Get<long>(ReminderSteps.TargetKey) : 0;
        IReadOnlyList<string> days = onForm
            ? [.. values.GetList<long>(ReminderSteps.DaysKey).Select(static day => day.ToString(CultureInfo.InvariantCulture))]
            : ["1", "2", "3", "4", "5"];

        MiniAppForm form = new(
            ReminderSteps.FormId,
            [
                new MiniAppField(ReminderSteps.KindField, texts.Resolve("admin.app.rule.kind", language), MiniAppFieldKind.Choice)
                {
                    Value = onForm ? values.Get<string>(ReminderSteps.KindKey) : kinds.All.Count > 0 ? kinds.All[0].Code : null,
                    Options = [.. kinds.All.Select(kind => new MiniAppOption(kind.Code, texts.Resolve("admin.rules.kind." + kind.Code, language)))],
                    Required = true,
                },
                new MiniAppField(ReminderSteps.ScopeField, texts.Resolve("admin.app.rule.scope", language), MiniAppFieldKind.Choice)
                {
                    Value = scope,
                    Options =
                    [
                        new MiniAppOption(ReminderScopes.ObjectScope, texts.Resolve("admin.rules.scope.object", language)),
                        new MiniAppOption(ReminderScopes.UserScope, texts.Resolve("admin.rules.scope.user", language)),
                    ],
                    Required = true,
                    Hint = texts.Resolve("admin.app.rule.scope.hint", language),
                },
                new MiniAppField(ReminderSteps.ObjectField, texts.Resolve("admin.app.rule.object", language), MiniAppFieldKind.Choice)
                {
                    Value = scope == ReminderScopes.ObjectScope && target != 0 ? target.ToString(CultureInfo.InvariantCulture) : null,
                    Options = [.. ObjectSteps.Ordered(objects).Where(static site => site.IsActive).Select(static site => new MiniAppOption(site.Id.ToString(CultureInfo.InvariantCulture), site.Name))],
                },
                new MiniAppField(ReminderSteps.UserField, texts.Resolve("admin.app.rule.user", language), MiniAppFieldKind.Choice)
                {
                    Value = scope == ReminderScopes.UserScope && target != 0 ? target.ToString(CultureInfo.InvariantCulture) : null,
                    Options =
                    [
                        .. users.All()
                            .Where(static person => person.IsForeman && person.IsActive)
                            .OrderBy(static person => person.FullName, StringComparer.CurrentCulture)
                            .Select(static person => new MiniAppOption(person.Id.ToString(CultureInfo.InvariantCulture), person.FullName)),
                    ],
                },
                new MiniAppField(ReminderSteps.TimeField, texts.Resolve("admin.app.rule.time", language), MiniAppFieldKind.Text)
                {
                    Value = (onForm ? values.Get<string>(ReminderSteps.TimeKey) : null) ?? "16:00",
                    Required = true,
                    Hint = texts.Resolve("admin.app.rule.time.hint", language),
                },
                new MiniAppField(ReminderSteps.DaysField, texts.Resolve("admin.app.rule.days", language), MiniAppFieldKind.Ticks)
                {
                    Values = days,
                    Options = [.. Enumerable.Range(1, 7).Select(day => new MiniAppOption(day.ToString(CultureInfo.InvariantCulture), texts.Resolve("admin.rules.day." + day.ToString(CultureInfo.InvariantCulture), language)))],
                    Required = true,
                },
                new MiniAppField(ReminderSteps.OnlyMissingField, texts.Resolve("admin.rules.only_missing", language), MiniAppFieldKind.Toggle)
                {
                    Value = !onForm || values.Get<bool>(ReminderSteps.OnlyMissingKey) ? "1" : null,
                    Hint = texts.Resolve("admin.app.rule.only_missing.hint", language),
                },
            ],
            texts.Resolve("admin.app.form.submit", language))
        {
            Required = texts.Resolve("admin.app.form.required", language),
        };

        return new MiniAppPage(texts.Resolve(TitleKey, language))
        {
            Lead = texts.Resolve("admin.app.rule.lead", language),
            Form = form,
            Notes = [texts.Resolve("admin.app.form.note", language)],
        };
    }

    /// <summary>An existing rule: its sentence, read-only, and a choice of status — the one the chat is showing when it is.</summary>
    private async Task<MiniAppPage> StatusAsync(MiniAppContext context, long id, DraftSnapshot? draft, CancellationToken cancellationToken)
    {
        string language = context.Language;
        IReadOnlyList<ReminderRule> all = await rules.ListAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        if (all.FirstOrDefault(rule => rule.Id == id) is not { } rule)
        {
            return new MiniAppPage(texts.Resolve(TitleKey, language))
            {
                Empty = texts.Resolve("admin.rules.gone", language),
                Links = [MiniAppLink.Close(texts.Resolve("app.back.chat", language))],
            };
        }

        bool onStatus = draft?.StepCode == AdminSteps.RuleStatus && draft.Draft.Get<long>(ReminderSteps.RuleIdKey) == rule.Id;
        string status = (onStatus ? draft!.Draft.Get<string>(ReminderSteps.StatusKey) : null) ?? rule.Status;
        MiniAppForm form = new(
            ReminderSteps.FormId,
            [
                new MiniAppField(ReminderSteps.RuleField, string.Empty, MiniAppFieldKind.Hidden) { Value = rule.Id.ToString(CultureInfo.InvariantCulture) },
                new MiniAppField(ReminderSteps.StatusField, texts.Resolve("admin.app.rule.status", language), MiniAppFieldKind.Choice)
                {
                    Value = status,
                    Required = true,
                    Options =
                    [
                        new MiniAppOption(ReminderStatuses.Active, texts.Resolve("admin.rules.status.active", language)),
                        new MiniAppOption(ReminderStatuses.Paused, texts.Resolve("admin.rules.status.paused", language)),
                        new MiniAppOption(ReminderStatuses.Deleted, texts.Resolve("admin.rules.status.deleted", language)),
                    ],
                    Hint = texts.Resolve("admin.app.rule.status.hint", language),
                },
            ],
            texts.Resolve("admin.app.form.submit", language))
        {
            Required = texts.Resolve("admin.app.form.required", language),
        };

        return new MiniAppPage(texts.Resolve("admin.app.rule.edit.title", language))
        {
            Lead = RulesPage.Sentence(rule, objects, users, texts, language),
            Form = form,
            Notes = [texts.Resolve("admin.app.form.note", language)],
        };
    }
}

/// <summary>
/// One setting's form (plan/18 revision 2026-10-06): the key named by <c>?key=</c>, its description, and the one
/// control its type calls for — a switch for a bool, a text for everything else, with the type as the hint. The
/// value is checked by the type when it comes back, never here.
/// </summary>
internal sealed class SettingFormPage(ISettings settings, IDraftAdministration drafts, ITexts texts) : IMiniAppPageProvider
{
    public string Route => AdminRoutes.SettingForm;

    public string ModuleCode => ModuleCodes.Admin;

    public string TitleKey => "admin.app.setting.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Admin];

    public bool OnHome => false;

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        SettingDescriptor? setting = context.Query.Text("key") is { } key ? settings.Describe(key) : null;
        if (setting is null)
        {
            return new MiniAppPage(texts.Resolve(TitleKey, language))
            {
                Empty = texts.Resolve("admin.settings.gone", language),
                Links = [MiniAppLink.Close(texts.Resolve("app.back.chat", language))],
            };
        }

        DraftSnapshot? draft = await FormPages.DraftOfAsync(drafts, context, cancellationToken).ConfigureAwait(false);
        bool onEdit = draft?.StepCode == AdminSteps.SettingEdit && draft.Draft.Get<string>(SettingSteps.KeyKey) == setting.Key;
        string? value = (onEdit ? draft!.Draft.Get<string>(SettingSteps.NewValueKey) : null) ?? setting.GlobalValue;
        string description = texts.Resolve(setting.DescriptionKey, language);

        MiniAppField control = setting.ValueType == SettingValueTypes.Bool
            ? new MiniAppField(SettingSteps.ValueField, setting.Key, MiniAppFieldKind.Toggle) { Value = value == "true" ? "1" : null }
            : new MiniAppField(SettingSteps.ValueField, texts.Resolve("admin.app.setting.value", language), MiniAppFieldKind.Text)
            {
                Value = value,
                Required = true,
                Hint = texts.Resolve("admin.app.setting.value.hint", language, setting.ValueType),
            };

        MiniAppForm form = new(
            SettingSteps.FormId,
            [
                new MiniAppField(SettingSteps.KeyField, string.Empty, MiniAppFieldKind.Hidden) { Value = setting.Key },
                control,
            ],
            texts.Resolve("admin.app.form.submit", language))
        {
            Required = texts.Resolve("admin.app.form.required", language),
        };

        return new MiniAppPage(setting.Key)
        {
            Lead = description == setting.DescriptionKey ? texts.Resolve("admin.settings.card.no_description", language) : description,
            Form = form,
            Notes = [texts.Resolve("admin.app.form.note", language)],
        };
    }
}

/// <summary>
/// One module's access form (plan/18 revision 2026-10-06): the global switch and four lists — the objects and the
/// foremen switched on by name, and the ones switched off. A row ticked in neither list follows the default. The
/// whole of a module's access is one page, so the administrator sees it all before changing any of it.
/// </summary>
internal sealed class AccessFormPage(ISettings settings, IUserDirectory users, IObjectDirectory objects, IDraftAdministration drafts, ITexts texts) : IMiniAppPageProvider
{
    public string Route => AdminRoutes.AccessForm;

    public string ModuleCode => ModuleCodes.Admin;

    public string TitleKey => "admin.app.access.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Admin];

    public bool OnHome => false;

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        string? module = context.Query.Text("module");
        if (module is null || !AccessSteps.Switchable.Contains(module, StringComparer.Ordinal))
        {
            return new MiniAppPage(texts.Resolve(TitleKey, language))
            {
                Empty = texts.Resolve("admin.access.hint", language),
                Links = [MiniAppLink.Close(texts.Resolve("app.back.chat", language))],
            };
        }

        DraftSnapshot? draft = await FormPages.DraftOfAsync(drafts, context, cancellationToken).ConfigureAwait(false);
        bool onEdit = draft?.StepCode == AdminSteps.AccessEdit && draft.Draft.Get<string>(AccessSteps.ModuleKey) == module;
        AccessSteps.AccessState state = onEdit
            ? new AccessSteps.AccessState(
                draft!.Draft.Get<bool>(AccessSteps.EditGlobalKey),
                draft.Draft.GetList<long>(AccessSteps.EditObjectsOnKey),
                draft.Draft.GetList<long>(AccessSteps.EditObjectsOffKey),
                draft.Draft.GetList<long>(AccessSteps.EditPeopleOnKey),
                draft.Draft.GetList<long>(AccessSteps.EditPeopleOffKey))
            : AccessSteps.AccessState.Of(settings, module);

        IReadOnlyList<MiniAppOption> sites = [.. ObjectSteps.Ordered(objects).Where(static site => site.IsActive).Select(static site => new MiniAppOption(site.Id.ToString(CultureInfo.InvariantCulture), site.Name))];
        IReadOnlyList<MiniAppOption> foremen =
        [
            .. users.All()
                .Where(static person => person.IsForeman && person.IsActive)
                .OrderBy(static person => person.FullName, StringComparer.CurrentCulture)
                .Select(static person => new MiniAppOption(person.Id.ToString(CultureInfo.InvariantCulture), person.FullName)),
        ];
        string moduleName = texts.Resolve(ModuleCodes.NameKey(module), language);

        MiniAppForm form = new(
            AccessSteps.FormId,
            [
                new MiniAppField(AccessSteps.ModuleField, string.Empty, MiniAppFieldKind.Hidden) { Value = module },
                new MiniAppField(AccessSteps.GlobalField, texts.Resolve("admin.app.access.global", language), MiniAppFieldKind.Toggle)
                {
                    Value = state.Global ? "1" : null,
                    Hint = texts.Resolve("admin.app.access.global.hint", language),
                },
                new MiniAppField(AccessSteps.ObjectsOnField, texts.Resolve("admin.app.access.objects_on", language), MiniAppFieldKind.Ticks) { Values = Keys(state.ObjectsOn), Options = sites },
                new MiniAppField(AccessSteps.ObjectsOffField, texts.Resolve("admin.app.access.objects_off", language), MiniAppFieldKind.Ticks) { Values = Keys(state.ObjectsOff), Options = sites },
                new MiniAppField(AccessSteps.PeopleOnField, texts.Resolve("admin.app.access.people_on", language), MiniAppFieldKind.Ticks) { Values = Keys(state.PeopleOn), Options = foremen, Hint = texts.Resolve("admin.app.access.people.hint", language) },
                new MiniAppField(AccessSteps.PeopleOffField, texts.Resolve("admin.app.access.people_off", language), MiniAppFieldKind.Ticks) { Values = Keys(state.PeopleOff), Options = foremen },
            ],
            texts.Resolve("admin.app.form.submit", language))
        {
            Required = texts.Resolve("admin.app.form.required", language),
        };

        return new MiniAppPage(texts.Resolve(TitleKey, language) + " — " + moduleName)
        {
            Lead = texts.Resolve("admin.app.access.lead", language),
            Form = form,
            Notes = [texts.Resolve("admin.app.form.note", language)],
        };
    }

    private static IReadOnlyList<string> Keys(IReadOnlyList<long> ids) => [.. ids.Select(static id => id.ToString(CultureInfo.InvariantCulture))];
}

internal static class FormPages
{
    /// <summary>
    /// The administrator's own conversation with the bot that signed the page — a private chat, whose id is the
    /// person's Telegram id — when it is the admin panel; anything else is no draft for a form to read.
    /// </summary>
    public static async Task<DraftSnapshot?> DraftOfAsync(IDraftAdministration drafts, MiniAppContext context, CancellationToken cancellationToken)
    {
        if (context.Bot.Length == 0 || context.Person.TelegramUserId is not { } chatId)
        {
            return null;
        }

        DraftSnapshot? draft = await drafts.FindAsync(context.Bot, chatId, cancellationToken).ConfigureAwait(false);
        return draft is { ModuleCode: ModuleCodes.Admin } && draft.FlowCode == AdminFlow.FlowCode ? draft : null;
    }
}
