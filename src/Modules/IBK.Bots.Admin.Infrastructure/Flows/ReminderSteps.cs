using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Reminders;
using IBK.Bots.Core.Ui;

namespace IBK.Bots.Admin.Infrastructure.Flows;

/// <summary>
/// 🔔 Нагадування (plan/18 §4, revised 2026-10-06: everything the panel creates is a Mini App form, and the section
/// has two buttons). A rule is six answers — what kind, about whom, at what time, on which days, and whether to skip
/// people who have already sent something — and they are one page rather than six screens: «➕ Нове правило» opens
/// the form, the answer comes back as the sentence the rule will be, and «✅ Створити» makes it. The kinds the form
/// offers are whatever the modules registered. «📋 Усі правила» is the Mini App's list; a row opens the rule's status
/// form — running, paused, or deleted (a status, so history keeps its shape) — and ✅ here writes it.
/// </summary>
internal static class ReminderSteps
{
    internal const string KindKey = "rm_kind";
    internal const string ScopeKey = "rm_scope";
    internal const string TargetKey = "rm_target";
    internal const string TimeKey = "rm_time";
    internal const string DaysKey = "rm_days";
    internal const string OnlyMissingKey = "rm_only_missing";

    /// <summary>The rule a row opened, and the status its form sent back, shown before it is written.</summary>
    internal const string RuleIdKey = "rm_id";
    internal const string StatusKey = "rm_status";

    /// <summary>The form's id and field keys, shared with <see cref="MiniApp.RuleFormPage"/>.</summary>
    internal const string FormId = "rule";
    internal const string KindField = "kind";
    internal const string ScopeField = "scope";
    internal const string ObjectField = "object";
    internal const string UserField = "user";
    internal const string TimeField = "time";
    internal const string DaysField = "days";
    internal const string OnlyMissingField = "only_missing";
    internal const string RuleField = "rule";
    internal const string StatusField = "status";

    private const string NewAction = "new";
    private const string AllAction = "all";
    private const string CreateAction = "create";
    private const string SaveAction = "save";
    private const string CancelAction = "cancel";
    private const string EditAction = "edit";

    private static readonly string[] NewKeys = [KindKey, ScopeKey, TargetKey, TimeKey, DaysKey, OnlyMissingKey];

    public static IEnumerable<IStep> All(
        AdminService service,
        AdminCards cards,
        IUserDirectory users,
        IObjectDirectory objects,
        ReminderKindRegistry kinds,
        IMiniAppLinks links) =>
    [
        new SectionStep(service, users, objects, kinds, links),
        new FormStep(service, cards, users, objects, kinds, links),
        new StatusStep(service, users, objects, links),
    ];

    /// <summary>
    /// 🔔 Нагадування, the section (owner 2026-10-06: «всього дві кнопки»): «📋 Усі правила» opens the Mini App's list,
    /// where a row opens the rule's status form, and «➕ Нове правило» the form for a new one. Both forms answer
    /// here: one that names a rule is its status, shown before it is written; one that does not is a new rule, shown
    /// as the sentence it will be. No rule is a button in the chat any more.
    /// </summary>
    private sealed record SectionStep(AdminService Service, IUserDirectory Users, IObjectDirectory Objects, ReminderKindRegistry Kinds, IMiniAppLinks Links)
        : UiStep(AdminSteps.Rules, "admin.rules.title", AdminSteps.RuleForm)
    {
        public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

        public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            int count = (await Service.RulesAsync(cancellationToken)).Count(static rule => rule.Status != ReminderStatuses.Deleted);
            ScreenOption? all = Links.KeyboardButton(AllAction, context.Text("admin.rules.all"), AdminRoutes.Rules);
            ScreenOption? create = Links.KeyboardButton(NewAction, context.Text("admin.rules.new"), AdminRoutes.RuleForm);
            List<IReadOnlyList<ScreenOption>> rows = [];
            if (all is not null)
            {
                rows.Add([all]);
            }

            if (create is not null)
            {
                rows.Add([create]);
            }

            return new Screen(
                Where(context, ModuleCodes.Admin, "admin.rules.title"),
                context.Text("admin.rules.what", count.ToString(CultureInfo.InvariantCulture)),
                context.Text("admin.rules.next"))
            {
                Details = all is null ? [context.Text("admin.form.no_app")] : [],
                Keyboard = new ScreenKeyboard(rows),
            };
        }

        public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            if (input.WebAppData is not { } sent)
            {
                return StepResult.Stay(context.Text("admin.rules.hint"));
            }

            if (MiniAppFormAnswer.Parse(sent.Data) is not { } answer || answer.Form != FormId)
            {
                return StepResult.Stay(context.Text("admin.form.unreadable"));
            }

            if (answer.Text(RuleField) is not { } named)
            {
                return Read(context, sent, Kinds, Users, Objects) is { } hint ? StepResult.Stay(hint) : StepResult.Next(AdminSteps.RuleForm);
            }

            // A row's form: the rule it names must exist and not be deleted, the status must be one a rule can have.
            IReadOnlyList<ReminderRule> rules = await Service.RulesAsync(cancellationToken);
            if (!long.TryParse(named, NumberStyles.None, CultureInfo.InvariantCulture, out long id)
                || rules.FirstOrDefault(item => item.Id == id) is not { } rule
                || rule.Status == ReminderStatuses.Deleted)
            {
                return StepResult.Stay(context.Text("admin.rules.gone"));
            }

            if (answer.Text(StatusField) is not { } status || !ReminderStatuses.IsKnown(status))
            {
                return StepResult.Stay(context.Text("admin.form.unreadable"));
            }

            context.Draft.Set(RuleIdKey, rule.Id);
            context.Draft.Set(StatusKey, status);
            return StepResult.Next(AdminSteps.RuleStatus);
        }
    }

    /// <summary>
    /// The rule a row opened and the status its form sent back — running, paused, or deleted — with «✅ Зберегти»
    /// under it; «✏️ Редагувати» opens the form again. Deleting is the status <c>deleted</c>, so history keeps its shape.
    /// </summary>
    private sealed record StatusStep(AdminService Service, IUserDirectory Users, IObjectDirectory Objects, IMiniAppLinks Links)
        : UiStep(AdminSteps.RuleStatus, "admin.rules.title", AdminSteps.Rules)
    {
        public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

        public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            if (await SelectedAsync(context, cancellationToken) is not { } rule)
            {
                return new Screen(context.Text("admin.rules.title"), context.Text("admin.rules.gone"));
            }

            string status = context.Draft.Get<string>(StatusKey) ?? rule.Status;
            ScreenOption? edit = Links.KeyboardButton(EditAction, context.Text("admin.rules.edit"), MiniAppRoutes.With(AdminRoutes.RuleForm, "rule", rule.Id));
            return new Screen(
                Where(context, ModuleCodes.Admin, "admin.rules.title"),
                context.Text("admin.rules.status.what"),
                context.Text("admin.rules.status.next"))
            {
                Details =
                [
                    AdminCards.Rule(context, rule, Objects, Users),
                    context.Text("admin.rules.status.new", context.Text("admin.rules.status." + status)),
                ],
                Monospace = true,
                Inline =
                [
                    [InlineButtons.Step(context.Text("admin.people.edit.save"), SaveAction)],
                    [InlineButtons.Step(context.Text("admin.people.form.cancel"), CancelAction), InlineButtons.Menu(context)],
                ],
                Keyboard = edit is null ? ScreenKeyboard.Pairs([]) : new ScreenKeyboard([[edit]]),
            };
        }

        public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            FlowDraft draft = context.Draft;
            if (await SelectedAsync(context, cancellationToken) is not { } rule)
            {
                ClearStatus(draft);
                return StepResult.Next(AdminSteps.Rules);
            }

            if (input.WebAppData is { } sent)
            {
                if (MiniAppFormAnswer.Parse(sent.Data) is not { } answer
                    || answer.Form != FormId
                    || answer.Text(RuleField) != rule.Id.ToString(CultureInfo.InvariantCulture)
                    || answer.Text(StatusField) is not { } status
                    || !ReminderStatuses.IsKnown(status))
                {
                    return StepResult.Stay(context.Text("admin.form.unreadable"));
                }

                draft.Set(StatusKey, status);
                return StepResult.Redraw();
            }

            switch (input.Button)
            {
                case SaveAction:
                    string wanted = draft.Get<string>(StatusKey) ?? rule.Status;
                    if (wanted != rule.Status)
                    {
                        Result<ReminderRule> changed = await Service.SetRuleStatusAsync(rule.Id, wanted, context.User.Id, cancellationToken);
                        if (!changed.IsSuccess)
                        {
                            return StepResult.Stay(Service.Explain(changed.Error, context.Language));
                        }
                    }

                    ClearStatus(draft);
                    return StepResult.Next(AdminSteps.Rules) with
                    {
                        Hint = context.Text(wanted == ReminderStatuses.Deleted ? "admin.rules.deleted" : "admin.rules.status.saved"),
                    };

                case CancelAction:
                    ClearStatus(draft);
                    return StepResult.Next(AdminSteps.Rules) with { Hint = context.Text("admin.form.cancelled") };

                default:
                    return StepResult.Stay(context.Text("admin.rules.status.hint"));
            }
        }

        private async Task<ReminderRule?> SelectedAsync(FlowContext context, CancellationToken cancellationToken)
        {
            long id = context.Draft.Get<long>(RuleIdKey);
            if (id == 0)
            {
                return null;
            }

            IReadOnlyList<ReminderRule> rules = await Service.RulesAsync(cancellationToken);
            ReminderRule? rule = rules.FirstOrDefault(item => item.Id == id);
            return rule is { Status: not ReminderStatuses.Deleted } ? rule : null;
        }

        private static void ClearStatus(FlowDraft draft)
        {
            draft.Remove(RuleIdKey);
            draft.Remove(StatusKey);
        }
    }

    /// <summary>
    /// The sentence the rule will be, before it is one — what the form sent back, checked: a kind a module registered,
    /// an object or a foreman the directory has, a time, at least one day. «✏️ Редагувати» opens the form again on
    /// these values; «✅ Створити» writes the rule.
    /// </summary>
    private sealed record FormStep(AdminService Service, AdminCards Cards, IUserDirectory Users, IObjectDirectory Objects, ReminderKindRegistry Kinds, IMiniAppLinks Links)
        : UiStep(AdminSteps.RuleForm, "admin.rules.new.title", AdminSteps.Rules)
    {
        public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            ScreenOption? edit = Links.KeyboardButton(EditAction, context.Text("admin.rules.edit"), AdminRoutes.RuleForm);
            return Task.FromResult(new Screen(
                Where(context, ModuleCodes.Admin, "admin.rules.new.title"),
                context.Text("confirm.what"),
                context.Text("admin.rules.confirm.next"))
            {
                Details = [Summary(context, Cards, Users, Objects)],
                Monospace = true,
                Inline =
                [
                    [InlineButtons.Step(context.Text("admin.rules.create"), CreateAction)],
                    [InlineButtons.Step(context.Text("admin.people.form.cancel"), CancelAction), InlineButtons.Menu(context)],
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
                return Read(context, sent, Kinds, Users, Objects) is { } hint ? StepResult.Stay(hint) : StepResult.Redraw();
            }

            switch (input.Button)
            {
                case CreateAction:
                    return await CreateAsync(context, cancellationToken);

                case CancelAction:
                    Clear(draft);
                    return StepResult.Next(AdminSteps.Rules) with { Hint = context.Text("admin.form.cancelled") };

                default:
                    return StepResult.Stay(context.Text("admin.rules.confirm.hint"));
            }
        }

        private async Task<StepResult> CreateAsync(FlowContext context, CancellationToken cancellationToken)
        {
            FlowDraft draft = context.Draft;
            if (!TimeOnly.TryParseExact(
                    draft.Get<string>(TimeKey) ?? string.Empty,
                    "HH\\:mm",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out TimeOnly at))
            {
                return StepResult.Stay(context.Text("admin.rules.time.hint"));
            }

            string kind = draft.Get<string>(KindKey) ?? string.Empty;
            Result<ReminderRule> created = await Service.CreateRuleAsync(
                new NewReminderRule(
                    ModuleOf(kind),
                    kind,
                    draft.Get<string>(ScopeKey) ?? ReminderScopes.ObjectScope,
                    draft.Get<long>(TargetKey),
                    at,
                    [.. draft.GetList<long>(DaysKey).Select(static day => (int)day).Order()],
                    draft.Get<bool>(OnlyMissingKey)),
                context.User.Id,
                cancellationToken);
            if (!created.IsSuccess)
            {
                return StepResult.Stay(Service.Explain(created.Error, context.Language));
            }

            Clear(draft);
            return StepResult.Next(AdminSteps.Rules) with { Hint = context.Text("admin.rules.created") };
        }

        /// <summary>The module a kind belongs to, read off its code — <c>staffing_missing</c> is staffing's.</summary>
        private static string ModuleOf(string kind)
        {
            int underscore = kind.IndexOf('_', StringComparison.Ordinal);
            return underscore <= 0 ? ModuleCodes.Core : kind[..underscore];
        }
    }

    /// <summary>
    /// The form's answer, read into the draft; the hint when it is refused. The section and the check screen read it
    /// the same way, because the form is opened from both.
    /// </summary>
    internal static string? Read(FlowContext context, IncomingWebAppData sent, ReminderKindRegistry kinds, IUserDirectory users, IObjectDirectory objects)
    {
        // A form that names a rule is that rule's status, opened from the list — never a new rule's answer.
        if (MiniAppFormAnswer.Parse(sent.Data) is not { } answer || answer.Form != FormId || answer.Text(RuleField) is not null)
        {
            return context.Text("admin.form.unreadable");
        }

        if (answer.Text(KindField) is not { } kind || !kinds.IsKnown(kind))
        {
            return context.Text("admin.rules.kind.hint");
        }

        string scope = answer.Text(ScopeField) ?? ReminderScopes.ObjectScope;
        if (!ReminderScopes.IsKnown(scope))
        {
            return context.Text("admin.rules.scope.hint");
        }

        string? chosen = answer.Text(scope == ReminderScopes.ObjectScope ? ObjectField : UserField);
        if (!long.TryParse(chosen, NumberStyles.None, CultureInfo.InvariantCulture, out long target)
            || (scope == ReminderScopes.ObjectScope
                ? objects.FindById(target) is not { IsActive: true }
                : users.FindById(target) is not { IsForeman: true, IsActive: true }))
        {
            return context.Text("admin.rules.target.hint");
        }

        if (!TimeOnly.TryParseExact(answer.Text(TimeField) ?? string.Empty, "HH\\:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly at))
        {
            return context.Text("admin.rules.time.hint");
        }

        List<long> days = [];
        foreach (string item in answer.List(DaysField))
        {
            if (!int.TryParse(item, NumberStyles.None, CultureInfo.InvariantCulture, out int day) || day is < 1 or > 7 || days.Contains(day))
            {
                return context.Text("admin.rules.days.hint");
            }

            days.Add(day);
        }

        if (days.Count == 0)
        {
            return context.Text("admin.rules.days.hint");
        }

        FlowDraft draft = context.Draft;
        draft.Set(KindKey, kind);
        draft.Set(ScopeKey, scope);
        draft.Set(TargetKey, target);
        draft.Set(TimeKey, at.ToString("HH\\:mm", CultureInfo.InvariantCulture));
        draft.SetList(DaysKey, days.Order());
        draft.Set(OnlyMissingKey, answer.Flag(OnlyMissingField));
        return null;
    }

    /// <summary>"Прорабам об'єкта X щодня о 16:00 у будні, якщо табель не подано" — one line, in the reader's words.</summary>
    internal static string Summary(FlowContext context, AdminCards cards, IUserDirectory users, IObjectDirectory objects)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(cards);

        string scope = context.Draft.Get<string>(ScopeKey) ?? ReminderScopes.ObjectScope;
        long target = context.Draft.Get<long>(TargetKey);
        string name = scope == ReminderScopes.ObjectScope
            ? objects.FindById(target)?.Name ?? string.Empty
            : users.All().FirstOrDefault(person => person.Id == target)?.FullName ?? string.Empty;

        return context.Text(
            scope == ReminderScopes.ObjectScope ? "admin.rules.summary.object" : "admin.rules.summary.user",
            name,
            context.Draft.Get<string>(TimeKey) ?? string.Empty,
            AdminCards.Days(context, [.. context.Draft.GetList<long>(DaysKey).Select(static day => (int)day)]),
            context.Text(context.Draft.Get<bool>(OnlyMissingKey) ? "admin.rules.only_missing" : "admin.rules.always"));
    }

    private static void Clear(FlowDraft draft)
    {
        foreach (string key in NewKeys)
        {
            draft.Remove(key);
        }
    }
}
