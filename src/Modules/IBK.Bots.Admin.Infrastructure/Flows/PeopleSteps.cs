using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Ui;

namespace IBK.Bots.Admin.Infrastructure.Flows;

/// <summary>
/// 👷 Люди (plan/18 §4, owner's decisions of 2026-09-28 and 2026-10-06): the people the bot serves. A new person comes
/// in one of two ways, both on the keyboard at once — «📇 Обрати в Telegram», Telegram's own picker, which brings the
/// account and the name and needs no phone; or «✏️ Ручний ввід», the Mini App form with every field — and either way
/// ends on the same card in the chat, with the roles ticked there and «✏️ Редагувати · ❌ Відмінити · ✅ Створити»
/// under it. Nothing is typed into the chat any more (owner: «все зайве прибираймо»). An existing person is changed
/// the same way: «✏️ Редагувати» on the card opens the form already filled, and what comes back is shown once more
/// before it is saved.
/// <para>
/// A person is never deleted: switching somebody off leaves everything they ever sent where it is. An administrator
/// edits their own card like anybody's, except the two things that would lock them out: their own admin role and ⏸.
/// </para>
/// </summary>
internal static class PeopleSteps
{
    internal const string SelectedKey = "pe_id";

    // The new person's form: what the picker or the Mini App form filled in.
    internal const string NameKey = "pe_name";
    internal const string PhoneKey = "pe_phone";
    internal const string TelegramKey = "pe_tg";
    internal const string UsernameKey = "pe_tg_name";
    internal const string RolesKey = "pe_roles";
    internal const string ObjectsKey = "pe_objects";
    internal const string AllObjectsKey = "pe_all";
    internal const string LanguageKey = "pe_lang";

    // An existing person's values as the form sent them back, shown before they are written.
    internal const string EditNameKey = "pe_edit_name";
    internal const string EditPhoneKey = "pe_edit_phone";
    internal const string EditRolesKey = "pe_edit_roles";
    internal const string EditObjectsKey = "pe_edit_objects";
    internal const string EditAllKey = "pe_edit_all";
    internal const string EditLanguageKey = "pe_edit_lang";
    internal const string EditActiveKey = "pe_edit_active";

    /// <summary>The edit came from a row of the list, not from the card: ◀️ from the card it ends on is the section.</summary>
    internal const string FromListKey = "pe_from_list";

    /// <summary>The form's id and field keys, shared with <see cref="MiniApp.PersonFormPage"/>.</summary>
    internal const string FormId = "person";
    internal const string NameField = "name";
    internal const string PhoneField = "phone";
    internal const string RolesField = "roles";
    internal const string ObjectsField = "objects";
    internal const string AllObjectsField = "all";
    internal const string LanguageField = "lang";
    internal const string UserField = "user";
    internal const string ActiveField = "active";

    private const string NewAction = "new";
    private const string AllAction = "all";
    private const string InviteAction = "invite";
    private const string MonitorAction = "monitor";
    private const string SaveAction = "save";
    private const string CancelAction = "cancel";
    private const string PickAction = "pick";
    private const string FormAction = "form";
    private const string EditAction = "edit";

    /// <summary>A role's tick: <c>role_&lt;code&gt;</c>.</summary>
    private const string RolePrefix = "role_";

    private static readonly string[] NewKeys = [NameKey, PhoneKey, TelegramKey, UsernameKey, RolesKey, ObjectsKey, AllObjectsKey, LanguageKey];
    private static readonly string[] EditKeys = [EditNameKey, EditPhoneKey, EditRolesKey, EditObjectsKey, EditAllKey, EditLanguageKey, EditActiveKey];

    public static IEnumerable<IStep> All(
        AdminService service,
        IUserDirectory users,
        IObjectDirectory objects,
        ITelegramTransports transports,
        IMiniAppLinks links) =>
    [
        new SectionStep(users, objects, links),
        new CardStep(service, users, objects, transports, links),
        new EditStep(service, users, objects, links),
        new FormStep(service, users, objects, links),
    ];

    /// <summary>
    /// 👥 Люди, the section (owner 2026-10-06: «всього дві кнопки»): «📋 Усі люди» opens the Mini App's list, where a
    /// row opens the person's form, and «➕ Нова людина» the screen with the two ways in. Nobody is listed as a button
    /// any more. The form a row opened answers here: with the person's id it is their edit, shown before it is written.
    /// </summary>
    private sealed record SectionStep(IUserDirectory Users, IObjectDirectory Objects, IMiniAppLinks Links)
        : UiStep(AdminSteps.People, "admin.people.title", AdminSteps.PersonForm)
    {
        public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            ScreenOption? all = Links.KeyboardButton(AllAction, context.Text("admin.people.all"), AdminRoutes.People);
            List<IReadOnlyList<ScreenOption>> rows = [];
            if (all is not null)
            {
                rows.Add([all]);
            }

            rows.Add([context.Option(NewAction, "admin.people.new")]);
            return Task.FromResult(new Screen(
                Where(context, ModuleCodes.Admin, "admin.people.title"),
                context.Text("admin.people.what", Users.All().Count.ToString(CultureInfo.InvariantCulture)),
                context.Text("admin.people.next"))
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
                // An empty form: whatever an earlier one left in the draft is not this person.
                Clear(context.Draft, NewKeys);
                return Task.FromResult(StepResult.Next(AdminSteps.PersonForm));
            }

            return Task.FromResult(StepResult.Stay(context.Text("admin.people.hint")));
        }

        /// <summary>A form that came from the list: somebody's edit when it names them, a new person otherwise.</summary>
        private StepResult FromForm(FlowContext context, IncomingWebAppData sent)
        {
            FlowDraft draft = context.Draft;
            if (MiniAppFormAnswer.Parse(sent.Data) is not { } answer || answer.Form != FormId)
            {
                return StepResult.Stay(context.Text("admin.form.unreadable"));
            }

            if (answer.Text(UserField) is { } named)
            {
                if (!long.TryParse(named, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || Users.FindById(id) is not { } person)
                {
                    return StepResult.Stay(context.Text("admin.people.gone"));
                }

                if (ReadForm(context, sent, Users, Objects, except: person.Id, accountKnown: person.TelegramUserId is not null) is not { } read)
                {
                    return StepResult.Stay(context.Text("admin.form.unreadable"));
                }

                if (read.Error is { } error)
                {
                    return StepResult.Stay(error);
                }

                draft.Set(SelectedKey, person.Id);
                draft.Set(FromListKey, true);
                Keep(draft, read, person);
                return StepResult.Next(AdminSteps.PersonEdit);
            }

            Clear(draft, NewKeys);
            if (ReadForm(context, sent, Users, Objects, except: null, accountKnown: false) is not { } fresh)
            {
                return StepResult.Stay(context.Text("admin.form.unreadable"));
            }

            if (fresh.Error is { } refused)
            {
                return StepResult.Stay(refused);
            }

            draft.Set(NameKey, fresh.Name!);
            draft.Set(PhoneKey, fresh.Phone!);
            draft.SetList(RolesKey, fresh.Roles);
            draft.SetList(ObjectsKey, fresh.Objects);
            draft.Set(AllObjectsKey, fresh.AllObjects);
            draft.Set(LanguageKey, fresh.Language);
            return StepResult.Next(AdminSteps.PersonForm) with { Hint = context.Text("admin.people.form.form_filled") };
        }
    }

    /// <summary>
    /// One person, and what may be done to them. The fields are changed through the form («✏️ Редагувати» on the
    /// bottom keyboard opens it filled from the card; owner 2026-10-06: «все має йти через форму») — ⏸/▶️ too, a
    /// switch on the form since the lists moved to the Mini App; under the card stay only the things that are not
    /// fields — the invitation and the monitoring link.
    /// </summary>
    private sealed record CardStep(
        AdminService Service,
        IUserDirectory Users,
        IObjectDirectory Objects,
        ITelegramTransports Transports,
        IMiniAppLinks Links)
        : UiStep(AdminSteps.PersonCard, "admin.people.title", AdminSteps.People)
    {
        public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

        public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            if (Selected(context, Users) is not { } person)
            {
                return AdminCards.Gone(context, "admin.people.gone");
            }

            Invite? invite = person.TelegramUserId is null
                ? await Service.OutstandingInviteAsync(person.Id, cancellationToken)
                : null;

            List<ScreenButton> actions = [];

            // An invitation only means something for somebody who has not started the bot.
            if (person.TelegramUserId is null)
            {
                actions.Add(InlineButtons.Step(context.Text(invite is null ? "admin.people.invite" : "admin.people.invite.again"), InviteAction));
            }

            // And the monitoring-group link for an administrator who has: an expired link, or one made in SQL.
            if (person.IsAdmin && person.TelegramUserId is not null)
            {
                actions.Add(InlineButtons.Step(context.Text("admin.people.monitor"), MonitorAction));
            }

            List<string> details = [.. AdminCards.Person(context, person, Objects, invite)];
            ScreenOption? edit = Links.KeyboardButton(EditAction, context.Text("admin.people.edit"), MiniAppRoutes.With(AdminRoutes.PersonForm, "user", person.Id));
            if (edit is null)
            {
                details.Add(context.Text("admin.form.no_app"));
            }

            return new Screen(
                Where(context, ModuleCodes.Admin, "admin.people.title"),
                person.FullName,
                context.Text("admin.people.card.next"))
            {
                Details = details,
                Monospace = true,
                Inline = [.. InlineButtons.Pairs(actions), InlineButtons.Navigation(context)],
                Keyboard = edit is null ? ScreenKeyboard.Pairs([]) : new ScreenKeyboard([[edit]]),
            };
        }

        public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            if (Selected(context, Users) is not { } person)
            {
                return StepResult.Next(AdminSteps.People);
            }

            if (input.WebAppData is { } sent)
            {
                return FromForm(context, person, sent);
            }

            switch (input.Button)
            {
                case InviteAction:
                    Result<Invite> issued = await Service.InviteAsync(person.Id, context.User.Id, cancellationToken);
                    if (!issued.IsSuccess)
                    {
                        return StepResult.Stay(Service.Explain(issued.Error, context.Language));
                    }

                    // The link is shown rather than sent: Telegram cannot write to somebody who has never started
                    // the bot, so what the platform can do is give the administrator something to pass on.
                    string? username = Transports.Find(context.Bot)?.Username;
                    return StepResult.Redraw(username is null
                        ? context.Text("admin.people.invite.no_username")
                        : context.Text("admin.people.invite.ready", AdminCards.Link(username, issued.Value!)));

                case MonitorAction when person.IsAdmin && person.TelegramUserId is not null:
                    await Service.ResendMonitoringLinkAsync(person.Id, cancellationToken);
                    return StepResult.Stay(context.Text("admin.people.monitor.queued"));

                default:
                    return StepResult.Stay(context.Text("admin.people.card.hint"));
            }
        }

        /// <summary>The form came back for this person: checked field by field, then shown once more before it is written.</summary>
        private StepResult FromForm(FlowContext context, UserInfo person, IncomingWebAppData sent)
        {
            FlowDraft draft = context.Draft;
            if (ReadForm(context, sent, Users, Objects, except: person.Id, accountKnown: person.TelegramUserId is not null) is not { } read)
            {
                return StepResult.Stay(context.Text("admin.form.unreadable"));
            }

            if (read.Error is { } error)
            {
                return StepResult.Stay(error);
            }

            draft.Remove(FromListKey);
            Keep(draft, read, person);
            return StepResult.Next(AdminSteps.PersonEdit);
        }
    }

    /// <summary>
    /// What the form sent back for somebody who exists, before it is written: the card as it would become, with
    /// «✅ Зберегти» under it and «✏️ Редагувати» to open the form again on these values. Saving goes through the
    /// administration service one change at a time — the name, the phone, the language, the roles, the objects —
    /// each with its own audit, and stops at the first refusal with the service's own sentence.
    /// </summary>
    private sealed record EditStep(AdminService Service, IUserDirectory Users, IObjectDirectory Objects, IMiniAppLinks Links)
        : UiStep(AdminSteps.PersonEdit, "admin.people.edit.title", AdminSteps.PersonCard)
    {
        public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            if (Selected(context, Users) is not { } person)
            {
                return Task.FromResult(AdminCards.Gone(context, "admin.people.gone"));
            }

            FlowDraft draft = context.Draft;
            IReadOnlyList<string> roles = draft.GetList<string>(EditRolesKey);
            string empty = context.Text("admin.form.empty");
            List<string> details =
            [
                context.Text("admin.people.form.name", draft.Get<string>(EditNameKey) ?? person.FullName),
                context.Text("admin.people.form.phone", draft.Get<string>(EditPhoneKey) ?? (person.TelegramUserId is null ? empty : context.Text("admin.people.form.phone.optional"))),
                context.Text("admin.people.form.roles", roles.Count == 0 ? empty : AdminCards.Roles(context, roles)),
                context.Text("admin.people.form.objects", AdminCards.Sites(context, draft.Get<bool>(EditAllKey), draft.GetList<long>(EditObjectsKey), Objects)),
                context.Text("admin.people.card.language", AdminCards.Language(context, draft.Get<string>(EditLanguageKey) ?? person.Language)),
                context.Text(Active(draft, person) ? "admin.people.card.active" : "admin.people.card.disabled"),
            ];

            ScreenOption? edit = Links.KeyboardButton(EditAction, context.Text("admin.people.edit"), MiniAppRoutes.With(AdminRoutes.PersonForm, "user", person.Id));
            return Task.FromResult(new Screen(
                Where(context, ModuleCodes.Admin, "admin.people.edit.title"),
                context.Text("admin.people.edit.what", person.FullName),
                context.Text("admin.people.edit.next"))
            {
                Details = details,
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

            if (Selected(context, Users) is not { } person)
            {
                return StepResult.Next(AdminSteps.People);
            }

            FlowDraft draft = context.Draft;
            if (input.WebAppData is { } sent)
            {
                // The form again, on the values shown: the same reading as the card's.
                if (ReadForm(context, sent, Users, Objects, except: person.Id, accountKnown: person.TelegramUserId is not null) is not { } read)
                {
                    return StepResult.Stay(context.Text("admin.form.unreadable"));
                }

                if (read.Error is { } error)
                {
                    return StepResult.Stay(error);
                }

                Keep(draft, read, person);
                return StepResult.Redraw();
            }

            switch (input.Button)
            {
                case SaveAction:
                    return await SaveAsync(context, person, cancellationToken);

                case CancelAction:
                    Clear(draft, EditKeys);
                    return ToCard(draft) with { Hint = context.Text("admin.form.cancelled") };

                default:
                    return StepResult.Stay(context.Text("admin.people.edit.hint"));
            }
        }

        private async Task<StepResult> SaveAsync(FlowContext context, UserInfo person, CancellationToken cancellationToken)
        {
            FlowDraft draft = context.Draft;
            long actor = context.User.Id;

            if (draft.Get<string>(EditNameKey) is { } name && name != person.FullName)
            {
                Result<UserInfo> renamed = await Service.RenamePersonAsync(person.Id, name, actor, cancellationToken);
                if (!renamed.IsSuccess)
                {
                    return StepResult.Stay(Service.Explain(renamed.Error, context.Language));
                }
            }

            if (draft.Get<string>(EditPhoneKey) is { } phone && phone != person.Phone)
            {
                Result<UserInfo> changed = await Service.ChangePhoneAsync(person.Id, phone, actor, cancellationToken);
                if (!changed.IsSuccess)
                {
                    return StepResult.Stay(Service.Explain(changed.Error, context.Language));
                }
            }

            string spoken = context.Language;
            if (draft.Get<string>(EditLanguageKey) is { } language && language != person.Language)
            {
                Result<UserInfo> switched = await Service.SetLanguageAsync(person.Id, language, actor, cancellationToken);
                if (!switched.IsSuccess)
                {
                    return StepResult.Stay(Service.Explain(switched.Error, context.Language));
                }

                // One's own language: the «✅ Збережено» already speaks the new one.
                if (person.Id == context.User.Id)
                {
                    spoken = language;
                }
            }

            IReadOnlyList<string> roles = draft.GetList<string>(EditRolesKey);
            if (roles.Count > 0 && !roles.Order(StringComparer.Ordinal).SequenceEqual(person.Roles.Order(StringComparer.Ordinal)))
            {
                Result<UserInfo> saved = await Service.SetRolesAsync(person.Id, roles, actor, cancellationToken);
                if (!saved.IsSuccess)
                {
                    return StepResult.Stay(Service.Explain(saved.Error, context.Language));
                }
            }

            IReadOnlyList<long> objects = draft.GetList<long>(EditObjectsKey);
            bool all = draft.Get<bool>(EditAllKey);
            if (all != person.AllObjects || !objects.Order().SequenceEqual(person.ObjectIds.Order()))
            {
                Result<UserInfo> assigned = await Service.SetObjectsAsync(person.Id, objects, all, actor, cancellationToken);
                if (!assigned.IsSuccess)
                {
                    return StepResult.Stay(Service.Explain(assigned.Error, context.Language));
                }
            }

            // ⏸/▶️ from the form (2026-10-06); one's own card is never switched off, the service refuses it anyway.
            if (person.Id != context.User.Id && Active(draft, person) != person.IsActive)
            {
                Result<UserInfo> switched = await Service.SetPersonActiveAsync(person.Id, Active(draft, person), actor, cancellationToken);
                if (!switched.IsSuccess)
                {
                    return StepResult.Stay(Service.Explain(switched.Error, context.Language));
                }
            }

            Clear(draft, EditKeys);
            return ToCard(draft) with { Hint = context.Texts.Resolve("admin.people.saved", spoken) };
        }
    }

    /// <summary>
    /// ➕ Нова людина. Two ways in, both on the bottom keyboard: Telegram's picker (<c>request_users</c>: the account
    /// and the name Telegram shows, so the person is bound the moment they are saved and needs no phone) and the
    /// Mini App form with every field. Either fills the same card; the roles are ticked on it, «✏️ Редагувати» opens
    /// the form on what the card has, and nothing is written until ✅ Створити — then through the administration
    /// service, which refuses a taken phone or account in its own words.
    /// </summary>
    private sealed record FormStep(AdminService Service, IUserDirectory Users, IObjectDirectory Objects, IMiniAppLinks Links)
        : UiStep(AdminSteps.PersonForm, "admin.people.new.title", AdminSteps.PersonCard)
    {
        public override StepInput Accepts => StepInput.Buttons | StepInput.SharedUser | StepInput.WebAppData;

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            FlowDraft draft = context.Draft;
            bool filled = draft.Has(NameKey) || Account(draft) is not null;
            ScreenOption? form = Links.KeyboardButton(FormAction, context.Text("admin.people.form.manual"), AdminRoutes.PersonForm);
            ScreenOption? edit = Links.KeyboardButton(EditAction, context.Text("admin.people.edit"), AdminRoutes.PersonForm);

            if (!filled)
            {
                // The empty screen: the picker first (it is the keyboard's request_users button), the form beside it.
                List<IReadOnlyList<ScreenOption>> rows = [[context.Option(PickAction, "admin.people.form.pick")]];
                if (form is not null)
                {
                    rows.Add([form]);
                }

                return Task.FromResult(new Screen(
                    Where(context, ModuleCodes.Admin, "admin.people.new.title"),
                    context.Text(form is null ? "admin.people.form.ask.pick_only" : "admin.people.form.ask"),
                    context.Text("admin.people.form.ask.next"))
                {
                    Details = form is null ? [context.Text("admin.form.no_app")] : [],
                    Keyboard = new ScreenKeyboard(rows) { RequestUser = true },
                });
            }

            string? name = draft.Get<string>(NameKey);
            string? phone = draft.Get<string>(PhoneKey);
            IReadOnlyList<string> roles = draft.GetList<string>(RolesKey);
            string empty = context.Text("admin.form.empty");
            long? account = Account(draft);
            List<string> details =
            [
                context.Text("admin.people.form.name", name ?? empty),
                context.Text("admin.people.form.phone", phone ?? (account is null ? empty : context.Text("admin.people.form.phone.optional"))),
                context.Text(
                    account is null ? "admin.people.form.telegram.invite" : "admin.people.form.telegram.contact",
                    draft.Get<string>(UsernameKey) is { Length: > 0 } username ? "@" + username : string.Empty),
                context.Text("admin.people.form.roles", roles.Count == 0 ? empty : AdminCards.Roles(context, roles)),
            ];

            if (WorksOnSites(roles))
            {
                details.Add(context.Text(
                    "admin.people.form.objects",
                    AdminCards.Sites(context, AllObjects(draft, roles), draft.GetList<long>(ObjectsKey), Objects)));
            }

            details.Add(context.Text("admin.people.card.language", AdminCards.Language(context, draft.Get<string>(LanguageKey) ?? Languages.Default)));

            List<IReadOnlyList<ScreenButton>> inline =
            [
                .. InlineButtons.Pairs(RoleCodes.Assignable.Select(role =>
                    InlineButtons.Step(Tick(roles.Contains(role)) + AdminCards.Role(context, role), RolePrefix + role))),
                [InlineButtons.Step(context.Text("admin.people.form.create"), SaveAction)],
                [InlineButtons.Step(context.Text("admin.people.form.cancel"), CancelAction), InlineButtons.Menu(context)],
            ];

            return Task.FromResult(new Screen(
                Where(context, ModuleCodes.Admin, "admin.people.new.title"),
                context.Text("admin.people.form.what"),
                context.Text("admin.people.form.next"))
            {
                Details = details,
                Monospace = true,
                Inline = inline,
                Keyboard = edit is null ? ScreenKeyboard.Pairs([]) : new ScreenKeyboard([[edit]]),
            });
        }

        public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            if (input.SharedUsers is { Count: > 0 } shared)
            {
                return FromSharedUser(context, shared[0]);
            }

            if (input.WebAppData is { } sent)
            {
                return FromForm(context, sent);
            }

            FlowDraft draft = context.Draft;
            switch (input.Button)
            {
                case SaveAction:
                    return await SaveAsync(context, cancellationToken);

                case CancelAction:
                    // Nothing was written; the owner's words: "відхилити і повернутися на меню адміна".
                    Clear(draft, NewKeys);
                    return StepResult.Next(AdminSteps.Back) with { Hint = context.Text("admin.form.cancelled") };

                case { } button when Role(button) is { } role:
                    draft.SetList(RolesKey, Toggled(draft.GetList<string>(RolesKey), role));
                    return StepResult.Redraw();

                default:
                    return StepResult.Stay(context.Text(draft.Has(NameKey) || Account(draft) is not null
                        ? "admin.people.form.hint"
                        : "admin.people.form.ask.hint"));
            }
        }

        /// <summary>
        /// A person chosen in Telegram's picker: the account, and the name as Telegram shows it. No phone comes with
        /// it — Telegram gives a bot nobody's number but the sender's own — and none is needed: the account is the
        /// binding, and the number can be added in the form if the office wants it.
        /// </summary>
        private StepResult FromSharedUser(FlowContext context, IncomingSharedUser shared)
        {
            FlowDraft draft = context.Draft;
            if (Users.FindByTelegramUserId(shared.TelegramUserId) is { } bound)
            {
                return StepResult.Stay(context.Text("admin.people.form.telegram_taken", bound.FullName));
            }

            if (Names.Clean($"{shared.FirstName} {shared.LastName}") is { } name)
            {
                draft.Set(NameKey, name);
            }

            draft.Set(TelegramKey, shared.TelegramUserId);
            if (shared.Username is { Length: > 0 } username)
            {
                draft.Set(UsernameKey, username);
            }
            else
            {
                draft.Remove(UsernameKey);
            }

            return StepResult.Redraw(context.Text("admin.people.form.user_filled"));
        }

        /// <summary>The Mini App form came back: every field checked as if typed, then the card shows it.</summary>
        private StepResult FromForm(FlowContext context, IncomingWebAppData sent)
        {
            FlowDraft draft = context.Draft;
            if (ReadForm(context, sent, Users, Objects, except: null, accountKnown: Account(draft) is not null) is not { } read)
            {
                return StepResult.Stay(context.Text("admin.form.unreadable"));
            }

            if (read.Error is { } error)
            {
                return StepResult.Stay(error);
            }

            draft.Set(NameKey, read.Name!);
            if (read.Phone is { } phone)
            {
                draft.Set(PhoneKey, phone);
            }
            else
            {
                draft.Remove(PhoneKey);
            }

            draft.SetList(RolesKey, read.Roles);
            draft.SetList(ObjectsKey, read.Objects);
            draft.Set(AllObjectsKey, read.AllObjects);
            draft.Set(LanguageKey, read.Language);
            return StepResult.Redraw(context.Text("admin.people.form.form_filled"));
        }

        private async Task<StepResult> SaveAsync(FlowContext context, CancellationToken cancellationToken)
        {
            FlowDraft draft = context.Draft;
            if (draft.Get<string>(NameKey) is not { } name)
            {
                return StepResult.Stay(context.Text("admin.people.form.need_name"));
            }

            // The phone is the identity a contact binds to: needed unless the account is known already.
            string? phone = draft.Get<string>(PhoneKey);
            if (phone is null && Account(draft) is null)
            {
                return StepResult.Stay(context.Text("admin.people.form.need_phone"));
            }

            IReadOnlyList<string> roles = draft.GetList<string>(RolesKey);
            if (roles.Count == 0)
            {
                return StepResult.Stay(context.Text("admin.people.form.need_role"));
            }

            bool sites = WorksOnSites(roles);
            long? telegramId = Account(draft);
            NewUser person = new(
                name,
                phone,
                ObjectIds: sites ? draft.GetList<long>(ObjectsKey) : [],
                Language: draft.Get<string>(LanguageKey) ?? Languages.Default,
                TelegramUserId: telegramId)
            {
                Roles = roles,
                AllObjects = sites && AllObjects(draft, roles),
                TelegramUsername = draft.Get<string>(UsernameKey),
            };

            Result<UserInfo> created = await Service.CreatePersonAsync(person, context.User.Id, cancellationToken);
            if (!created.TryGet(out UserInfo? made))
            {
                return StepResult.Stay(Service.Explain(created.Error, context.Language));
            }

            Clear(draft, NewKeys);

            // The card of the person just made, reached as if from the list: ◀️ from it is the list, not the form.
            draft.Set(SelectedKey, made.Id);
            return StepResult.Open(AdminSteps.PersonCard, from: AdminSteps.People) with
            {
                Hint = context.Text(telegramId is null ? "admin.people.created.invite" : "admin.people.created.bound"),
            };
        }

        /// <summary>
        /// «Усі об'єкти» as the card shows it: what the form chose, once it answered; before that, the default —
        /// every object for an estimator who is not also a foreman (the office reviews every site), none otherwise.
        /// </summary>
        private static bool AllObjects(FlowDraft draft, IReadOnlyList<string> roles) =>
            draft.Has(AllObjectsKey)
                ? draft.Get<bool>(AllObjectsKey)
                : roles.Contains(RoleCodes.Office, StringComparer.Ordinal) && !roles.Contains(RoleCodes.Foreman, StringComparer.Ordinal);
    }

    /// <summary>What the person form sent back, checked; <see cref="Error"/> is the sentence for the card when it is refused.</summary>
    private sealed record FormReading(string? Name, string? Phone, IReadOnlyList<string> Roles, IReadOnlyList<long> Objects, bool AllObjects, string Language, bool? Active, string? Error = null)
    {
        public static FormReading Refused(string error) => new(null, null, [], [], false, Languages.Default, null, error);
    }

    /// <summary>What the form sent for somebody who exists, into the edit keys, for the check screen to show.</summary>
    private static void Keep(FlowDraft draft, FormReading read, UserInfo person)
    {
        draft.Set(EditNameKey, read.Name!);
        if (read.Phone is { } phone)
        {
            draft.Set(EditPhoneKey, phone);
        }
        else
        {
            draft.Remove(EditPhoneKey);
        }

        draft.SetList(EditRolesKey, read.Roles);
        draft.SetList(EditObjectsKey, read.Objects);
        draft.Set(EditAllKey, read.AllObjects);
        draft.Set(EditLanguageKey, read.Language);
        draft.Set(EditActiveKey, read.Active ?? person.IsActive);
    }

    /// <summary>
    /// From the check screen to the person's card: back along the path when the card is on it, or — when a row of the
    /// list opened the form — as if the card had been opened from the section, so ◀️ from it is the section and not
    /// the check screen just left.
    /// </summary>
    private static StepResult ToCard(FlowDraft draft)
    {
        bool fromList = draft.Get<bool>(FromListKey);
        draft.Remove(FromListKey);
        return fromList ? StepResult.Open(AdminSteps.PersonCard, from: AdminSteps.People) : StepResult.Next(AdminSteps.PersonCard);
    }

    /// <summary>Whether the check screen says the person works: the form's switch, or the row when the form had none.</summary>
    private static bool Active(FlowDraft draft, UserInfo person) =>
        draft.Has(EditActiveKey) ? draft.Get<bool>(EditActiveKey) : person.IsActive;

    /// <summary>
    /// The form's answer as the chat would have taken it typed: a name of the panel's length, an E.164 phone that
    /// nobody else has, roles the panel offers, objects the directory has, a language the bot speaks. Null when what
    /// came back is not this form at all.
    /// </summary>
    private static FormReading? ReadForm(FlowContext context, IncomingWebAppData sent, IUserDirectory users, IObjectDirectory objects, long? except, bool accountKnown)
    {
        if (MiniAppFormAnswer.Parse(sent.Data) is not { } answer || answer.Form != FormId)
        {
            return null;
        }

        // Whose form this is must be whose screen this is: somebody else's edit on this card, or anybody's edit on the
        // new person's screen, is a form opened for another screen — not an answer to this one.
        if (answer.Text(UserField) != except?.ToString(CultureInfo.InvariantCulture))
        {
            return null;
        }

        if (Names.Clean(answer.Text(NameField)) is not { } name)
        {
            return FormReading.Refused(context.Text("admin.people.new.name.hint"));
        }

        string? phone = null;
        if (answer.Text(PhoneField) is { } typed)
        {
            if (!PhoneNumber.TryNormalise(typed, out string normalised))
            {
                return FormReading.Refused(context.Text("admin.people.phone.hint"));
            }

            if (users.FindByPhone(normalised) is { } owner && owner.Id != except)
            {
                return FormReading.Refused(context.Text("admin.people.form.phone_taken", owner.FullName));
            }

            phone = normalised;
        }
        else if (!accountKnown)
        {
            return FormReading.Refused(context.Text("admin.people.form.need_phone"));
        }

        List<string> roles = [.. RoleCodes.All.Where(role => answer.List(RolesField).Contains(role, StringComparer.Ordinal))];
        if (roles.Count == 0 || roles.Any(role => !RoleCodes.Assignable.Contains(role, StringComparer.Ordinal)))
        {
            return FormReading.Refused(context.Text("admin.people.form.need_role"));
        }

        List<long> sites = [];
        foreach (string item in answer.List(ObjectsField))
        {
            if (!long.TryParse(item, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || objects.FindById(id) is null)
            {
                return FormReading.Refused(context.Text("admin.form.unreadable"));
            }

            sites.Add(id);
        }

        bool all = answer.Flag(AllObjectsField);
        if (!WorksOnSites(roles))
        {
            sites.Clear();
            all = false;
        }

        string language = answer.Text(LanguageField) ?? Languages.Default;
        if (!Languages.IsSupported(language))
        {
            return FormReading.Refused(context.Text("admin.form.unreadable"));
        }

        return new FormReading(name, phone, roles, sites, all, language, answer.Has(ActiveField) ? answer.Flag(ActiveField) : null);
    }

    /// <summary>The Telegram account the picker brought, if one did.</summary>
    internal static long? Account(FlowDraft draft) => draft.Get<long>(TelegramKey) is var id and not 0 ? id : null;

    /// <summary>The roles that work on sites, and so have objects; an administrator alone has none.</summary>
    internal static bool WorksOnSites(IReadOnlyList<string> roles) =>
        roles.Contains(RoleCodes.Foreman, StringComparer.Ordinal) || roles.Contains(RoleCodes.Office, StringComparer.Ordinal);

    private static void Clear(FlowDraft draft, IEnumerable<string> keys)
    {
        foreach (string key in keys)
        {
            draft.Remove(key);
        }
    }

    /// <summary>The mark in front of a tickable caption.</summary>
    private static string Tick(bool on) => on ? "✅ " : "▫️ ";

    /// <summary>The role a <c>role_&lt;code&gt;</c> press means, when it is one the panel offers.</summary>
    private static string? Role(string? button) =>
        button is { } action
        && action.StartsWith(RolePrefix, StringComparison.Ordinal)
        && action[RolePrefix.Length..] is { } code
        && RoleCodes.Assignable.Contains(code, StringComparer.Ordinal)
            ? code
            : null;

    /// <summary>The list with the role added, or taken out when it was there — in the platform's order of roles.</summary>
    private static List<string> Toggled(IReadOnlyList<string> roles, string role)
    {
        HashSet<string> set = new(roles, StringComparer.Ordinal);
        if (!set.Remove(role))
        {
            set.Add(role);
        }

        return [.. RoleCodes.All.Where(set.Contains)];
    }

    internal static UserInfo? Selected(FlowContext context, IUserDirectory users)
    {
        long id = context.Draft.Get<long>(SelectedKey);
        return id == 0 ? null : users.FindById(id);
    }

    /// <summary>People as the panel lists them: working first, then those still to join, then the switched-off.</summary>
    internal static IReadOnlyList<UserInfo> Ordered(IUserDirectory users) =>
        [.. users.All()
            .OrderByDescending(static person => person.IsActive)
            .ThenBy(static person => person.TelegramUserId is null)
            .ThenBy(static person => person.FullName, StringComparer.CurrentCulture)];
}
