using System.Globalization;
using IBK.Bots.Admin.Infrastructure.Flows;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Data.Logging;

namespace IBK.Bots.Admin.Infrastructure.MiniApp;

/// <summary>
/// The panel's lists (plan/18 §4/§5; since 2026-10-06 every list the panel has, because the chat lists nothing as
/// buttons any more). Each is a page model and not markup — the shell of part 20 renders it — and each is gated on
/// the <c>admin</c> role, which is also the whole of the answer to "a foreman opening /app/admin/logs gets 403": the
/// catalogue refuses the page before this code is reached. A row of a list that can be changed opens its record's
/// form (<see cref="MiniAppTable.RowRoutes"/>), which answers into the chat.
/// </summary>
internal sealed class LogsPage(AppLogStore logs, ITexts texts, IClock clock) : IMiniAppPageProvider
{
    /// <summary>How far back the page looks when the address does not say.</summary>
    private const int DefaultDays = 7;

    public string Route => AdminRoutes.Logs;

    public string ModuleCode => ModuleCodes.Admin;

    public string TitleKey => "admin.app.logs.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Admin];

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        DateTimeOffset now = clock.UtcNow;
        int days = (int)Math.Clamp(context.Query.Number("days") ?? DefaultDays, 1, 90);
        int page = context.Query.Page();
        // The address speaks the platform's severities; the column stores Serilog's. 2 is ⚠️ and above by default.
        ErrorLevel severity = (ErrorLevel)Math.Clamp(context.Query.Number("level") ?? (long)ErrorLevel.Notice, 0, 4);

        IReadOnlyList<AppLogRow> rows = await logs.SearchAsync(
            new AppLogQuery(
                now.AddDays(-days),
                now.AddMinutes(1),
                AppLogRow.StoredLevelOf(severity),
                context.Query.Text("module"),
                context.Query.Number("user"),
                context.Query.Number("object"),
                context.Query.Text("q"),
                Limit: PageSize,
                Offset: (page - 1) * PageSize),
            cancellationToken)
            .ConfigureAwait(false);

        string language = context.Language;
        return new MiniAppPage(texts.Resolve(TitleKey, language))
        {
            Lead = texts.Resolve("admin.app.logs.lead", language, days.ToString(CultureInfo.InvariantCulture)),
            Table = new MiniAppTable(
                [
                    new ReportColumn("at", texts.Resolve("admin.app.logs.at", language), ReportColumnFormats.DateTime),
                    new ReportColumn("level", texts.Resolve("admin.app.logs.level", language), ReportColumnFormats.Text),
                    new ReportColumn("module", texts.Resolve("admin.app.logs.module", language), ReportColumnFormats.Text),
                    new ReportColumn("code", texts.Resolve("admin.app.logs.code", language), ReportColumnFormats.Text),
                    new ReportColumn("message", texts.Resolve("admin.app.logs.message", language), ReportColumnFormats.Text),
                ],
                [
                    .. rows.Select(row => (IReadOnlyList<ReportCell>)
                    [
                        new ReportCell(AdminCards.Moment(row.At), row.At),
                        new ReportCell(AppLogRow.SeverityOf(row.Level).ToString(), row.Level),
                        new ReportCell(row.ModuleCode ?? ModuleCodes.Core, row.ModuleCode ?? ModuleCodes.Core),
                        new ReportCell(IncidentCodeOf(row), IncidentCodeOf(row)),
                        new ReportCell(row.Message, row.Message),
                    ]),
                ])
            {
                Page = page,
                // One more page is offered whenever this one filled up; the store caps a query rather than counting.
                Pages = rows.Count < PageSize ? page : page + 1,
            },
            Empty = texts.Resolve("admin.app.logs.empty", language),
            Links = [MiniAppLink.Close(texts.Resolve("app.back.chat", language))],
        };
    }

    /// <summary>The code a person would have quoted — the same alphabet 🔎 За кодом reads back.</summary>
    private static string IncidentCodeOf(AppLogRow row) =>
        Core.Abstractions.Incidents.IncidentCode.For(row.ModuleCode, row.Id);

    /// <summary>Rows per page; a phone scrolls, but a log does not end.</summary>
    private const int PageSize = 100;
}

/// <summary>Everybody the bot serves, with their phone and their objects; a row opens the person's form.</summary>
internal sealed class PeoplePage(IUserDirectory users, IObjectDirectory objects, ITexts texts) : IMiniAppPageProvider
{
    public string Route => AdminRoutes.People;

    public string ModuleCode => ModuleCodes.Admin;

    public string TitleKey => "admin.app.people.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Admin];

    public Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        IReadOnlyList<UserInfo> all = PeopleSteps.Ordered(users);

        return Task.FromResult(new MiniAppPage(texts.Resolve(TitleKey, language))
        {
            Lead = texts.Resolve("admin.app.people.lead", language, all.Count.ToString(CultureInfo.InvariantCulture)),
            Table = new MiniAppTable(
                [
                    new ReportColumn("name", texts.Resolve("admin.app.people.name", language), ReportColumnFormats.Text),
                    new ReportColumn("phone", texts.Resolve("admin.app.people.phone", language), ReportColumnFormats.Text),
                    new ReportColumn("role", texts.Resolve("admin.app.people.role", language), ReportColumnFormats.Text),
                    new ReportColumn("state", texts.Resolve("admin.app.people.state", language), ReportColumnFormats.Text),
                    new ReportColumn("objects", texts.Resolve("admin.app.people.objects", language), ReportColumnFormats.Text),
                ],
                [
                    .. all.Select(person => (IReadOnlyList<ReportCell>)
                    [
                        new ReportCell(person.FullName, person.FullName),
                        new ReportCell(person.Phone ?? string.Empty, person.Phone),
                        new ReportCell(Roles(person, texts, language), string.Join(",", person.Roles)),
                        new ReportCell(State(person, texts, language), person.IsActive),
                        new ReportCell(Sites(person, objects, texts, language), person.AllObjects ? int.MaxValue : person.ObjectIds.Count),
                    ]),
                ])
            {
                RowRoutes = [.. all.Select(static person => (string?)MiniAppRoutes.With(AdminRoutes.PersonForm, "user", person.Id))],
            },
            Empty = texts.Resolve("admin.app.people.empty", language),
            Links = [MiniAppLink.Close(texts.Resolve("app.back.chat", language))],
        });
    }

    /// <summary>Every role somebody holds — several since 2026-09-28 — in the platform's order.</summary>
    private static string Roles(UserInfo person, ITexts texts, string language) =>
        string.Join(", ", person.Roles.Select(role => AdminCards.RoleSign(role) + " " + texts.Resolve(RoleCodes.NameKey(role), language)));

    private static string State(UserInfo person, ITexts texts, string language) =>
        texts.Resolve(
            !person.IsActive ? "admin.app.people.disabled"
            : person.TelegramUserId is null ? "admin.app.people.invited"
            : "admin.app.people.working",
            language);

    private static string Sites(UserInfo person, IObjectDirectory objects, ITexts texts, string language) =>
        person.AllObjects
            ? texts.Resolve("admin.people.card.all_objects", language)
            : string.Join(", ", person.ObjectIds.Select(objects.FindById).Where(static item => item is not null).Select(static item => item!.Name));
}

/// <summary>Every object, with who is on it; a row opens the object's form.</summary>
internal sealed class ObjectsPage(IObjectDirectory objects, IUserDirectory users, ITexts texts) : IMiniAppPageProvider
{
    public string Route => AdminRoutes.Objects;

    public string ModuleCode => ModuleCodes.Admin;

    public string TitleKey => "admin.app.objects.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Admin];

    public Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        IReadOnlyList<ObjectInfo> all = ObjectSteps.Ordered(objects);

        return Task.FromResult(new MiniAppPage(texts.Resolve(TitleKey, language))
        {
            Lead = texts.Resolve("admin.app.objects.lead", language, all.Count.ToString(CultureInfo.InvariantCulture)),
            Table = new MiniAppTable(
                [
                    new ReportColumn("name", texts.Resolve("admin.app.objects.name", language), ReportColumnFormats.Text),
                    new ReportColumn("code", texts.Resolve("admin.app.objects.code", language), ReportColumnFormats.Text),
                    new ReportColumn("state", texts.Resolve("admin.app.objects.state", language), ReportColumnFormats.Text),
                    new ReportColumn("foremen", texts.Resolve("admin.app.objects.foremen", language), ReportColumnFormats.Text),
                ],
                [
                    .. all.Select(site => (IReadOnlyList<ReportCell>)
                    [
                        new ReportCell(site.Name, site.Name),
                        new ReportCell(site.Code, site.Code),
                        new ReportCell(
                            texts.Resolve(site.IsActive ? "admin.app.objects.active" : "admin.app.objects.archived", language),
                            site.IsActive),
                        new ReportCell(Foremen(site, users), site.Id),
                    ]),
                ])
            {
                RowRoutes = [.. all.Select(static site => (string?)MiniAppRoutes.With(AdminRoutes.ObjectForm, "object", site.Id))],
            },
            Empty = texts.Resolve("admin.app.objects.empty", language),
            Links = [MiniAppLink.Close(texts.Resolve("app.back.chat", language))],
        });
    }

    private static string Foremen(ObjectInfo site, IUserDirectory users) =>
        string.Join(
            ", ",
            users.All()
                .Where(person => person.IsForeman && person.IsActive && person.IsAssignedTo(site.Id))
                .Select(static person => person.FullName));
}

/// <summary>Every reminder rule that is not deleted, as the sentence it is; a row opens the rule's status form.</summary>
internal sealed class RulesPage(IReminderRules rules, IUserDirectory users, IObjectDirectory objects, ITexts texts) : IMiniAppPageProvider
{
    public string Route => AdminRoutes.Rules;

    public string ModuleCode => ModuleCodes.Admin;

    public string TitleKey => "admin.app.rules.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Admin];

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        IReadOnlyList<ReminderRule> all =
        [
            .. (await rules.ListAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
                .OrderBy(static rule => rule.TimeLocal)
                .ThenBy(static rule => rule.Id),
        ];

        return new MiniAppPage(texts.Resolve(TitleKey, language))
        {
            Lead = texts.Resolve("admin.app.rules.lead", language, all.Count.ToString(CultureInfo.InvariantCulture)),
            Table = new MiniAppTable(
                [
                    new ReportColumn("state", texts.Resolve("admin.app.rules.state", language), ReportColumnFormats.Text),
                    new ReportColumn("kind", texts.Resolve("admin.app.rule.kind", language), ReportColumnFormats.Text),
                    new ReportColumn("target", texts.Resolve("admin.app.rules.target", language), ReportColumnFormats.Text),
                    new ReportColumn("time", texts.Resolve("admin.app.rule.time", language), ReportColumnFormats.Text),
                    new ReportColumn("days", texts.Resolve("admin.app.rule.days", language), ReportColumnFormats.Text),
                ],
                [
                    .. all.Select(rule => (IReadOnlyList<ReportCell>)
                    [
                        new ReportCell(texts.Resolve("admin.rules.status." + rule.Status, language), rule.Status),
                        new ReportCell(texts.Resolve("admin.rules.kind." + rule.Kind, language), rule.Kind),
                        new ReportCell(Target(rule, objects, users), rule.ScopeId),
                        new ReportCell(rule.TimeLocal.ToString("HH\\:mm", CultureInfo.InvariantCulture), rule.TimeLocal.ToString("HH\\:mm", CultureInfo.InvariantCulture)),
                        new ReportCell(Days(rule.DaysOfWeek, texts, language), rule.DaysOfWeek.Count),
                    ]),
                ])
            {
                RowRoutes = [.. all.Select(static rule => (string?)MiniAppRoutes.With(AdminRoutes.RuleForm, "rule", rule.Id))],
            },
            Empty = texts.Resolve("admin.app.rules.empty", language),
            Links = [MiniAppLink.Close(texts.Resolve("app.back.chat", language))],
        };
    }

    /// <summary>"Прорабам об'єкта X о 16:00 у будні" — the rule as one line, for the form that changes its status.</summary>
    internal static string Sentence(ReminderRule rule, IObjectDirectory objects, IUserDirectory users, ITexts texts, string language) =>
        texts.Resolve(
            "admin.rules.line",
            language,
            rule.Status == ReminderStatuses.Active ? "✅" : "⏸",
            texts.Resolve("admin.rules.kind." + rule.Kind, language),
            Target(rule, objects, users),
            rule.TimeLocal.ToString("HH\\:mm", CultureInfo.InvariantCulture),
            Days(rule.DaysOfWeek, texts, language));

    private static string Target(ReminderRule rule, IObjectDirectory objects, IUserDirectory users) =>
        rule.ScopeType == ReminderScopes.ObjectScope
            ? objects.FindById(rule.ScopeId)?.Name ?? rule.ScopeId.ToString(CultureInfo.InvariantCulture)
            : users.FindById(rule.ScopeId)?.FullName ?? rule.ScopeId.ToString(CultureInfo.InvariantCulture);

    /// <summary>The days as people say them — the chat's <see cref="AdminCards.Days"/>, read through <see cref="ITexts"/>.</summary>
    private static string Days(IReadOnlyList<int> days, ITexts texts, string language)
    {
        if (days.Count == 0 || days.Count == 7)
        {
            return texts.Resolve("admin.rules.days.every", language);
        }

        if (days.Count == 5 && days.All(static day => day is >= 1 and <= 5))
        {
            return texts.Resolve("admin.rules.days.weekdays", language);
        }

        return string.Join(" ", days.Order().Select(day => texts.Resolve("admin.rules.day." + day.ToString(CultureInfo.InvariantCulture), language)));
    }
}

/// <summary>Every key in the catalogue with what it resolves to; a row opens the key's form.</summary>
internal sealed class SettingsPage(ISettings settings, ITexts texts) : IMiniAppPageProvider
{
    public string Route => AdminRoutes.Settings;

    public string ModuleCode => ModuleCodes.Admin;

    public string TitleKey => "admin.app.settings.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Admin];

    public Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        IReadOnlyList<SettingDescriptor> all = SettingSteps.Ordered(settings);
        string none = texts.Resolve("admin.none", language);

        return Task.FromResult(new MiniAppPage(texts.Resolve(TitleKey, language))
        {
            Lead = texts.Resolve("admin.app.settings.lead", language, all.Count.ToString(CultureInfo.InvariantCulture)),
            Table = new MiniAppTable(
                [
                    new ReportColumn("module", texts.Resolve("admin.app.logs.module", language), ReportColumnFormats.Text),
                    new ReportColumn("key", texts.Resolve("admin.app.setting.key", language), ReportColumnFormats.Text),
                    new ReportColumn("value", texts.Resolve("admin.app.setting.value", language), ReportColumnFormats.Text),
                    new ReportColumn("overrides", texts.Resolve("admin.app.settings.overrides", language), ReportColumnFormats.Number),
                    new ReportColumn("about", texts.Resolve("admin.app.settings.about", language), ReportColumnFormats.Text),
                ],
                [
                    .. all.Select(setting => (IReadOnlyList<ReportCell>)
                    [
                        new ReportCell(setting.ModuleCode ?? ModuleCodes.Core, setting.ModuleCode ?? ModuleCodes.Core),
                        new ReportCell(setting.Key, setting.Key),
                        new ReportCell(setting.GlobalValue ?? none, setting.GlobalValue),
                        new ReportCell(setting.Overrides.Count.ToString(CultureInfo.InvariantCulture), setting.Overrides.Count),
                        new ReportCell(About(setting, texts, language), setting.ValueType),
                    ]),
                ])
            {
                RowRoutes = [.. all.Select(setting => (string?)(AdminRoutes.SettingForm + "?key=" + Uri.EscapeDataString(setting.Key)))],
            },
            Empty = texts.Resolve("admin.app.settings.empty", language),
            Links = [MiniAppLink.Close(texts.Resolve("app.back.chat", language))],
        });
    }

    /// <summary>The key's description in the reader's language; a key without one says so rather than showing its resource key.</summary>
    private static string About(SettingDescriptor setting, ITexts texts, string language)
    {
        string description = texts.Resolve(setting.DescriptionKey, language);
        return description == setting.DescriptionKey ? texts.Resolve("admin.settings.card.no_description", language) : description;
    }
}

/// <summary>The modules that have an access switch, with the switch and the overrides counted; a row opens the module's form.</summary>
internal sealed class AccessPage(ISettings settings, IUserDirectory users, IObjectDirectory objects, ITexts texts) : IMiniAppPageProvider
{
    public string Route => AdminRoutes.Access;

    public string ModuleCode => ModuleCodes.Admin;

    public string TitleKey => "admin.app.access.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Admin];

    public Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        IReadOnlyList<string> modules = AccessSteps.Switchable;

        return Task.FromResult(new MiniAppPage(texts.Resolve(TitleKey, language))
        {
            Lead = texts.Resolve("admin.app.access.list.lead", language),
            Table = new MiniAppTable(
                [
                    new ReportColumn("module", texts.Resolve("admin.app.access.module", language), ReportColumnFormats.Text),
                    new ReportColumn("global", texts.Resolve("admin.app.access.global", language), ReportColumnFormats.Text),
                    new ReportColumn("objects_on", texts.Resolve("admin.app.access.objects_on", language), ReportColumnFormats.Text),
                    new ReportColumn("objects_off", texts.Resolve("admin.app.access.objects_off", language), ReportColumnFormats.Text),
                    new ReportColumn("people_on", texts.Resolve("admin.app.access.people_on", language), ReportColumnFormats.Text),
                    new ReportColumn("people_off", texts.Resolve("admin.app.access.people_off", language), ReportColumnFormats.Text),
                ],
                [
                    .. modules.Select(module =>
                    {
                        AccessSteps.AccessState state = AccessSteps.AccessState.Of(settings, module);
                        return (IReadOnlyList<ReportCell>)
                        [
                            new ReportCell(texts.Resolve(ModuleCodes.NameKey(module), language), module),
                            new ReportCell(texts.Resolve(state.Global ? "admin.app.access.on" : "admin.app.access.off", language), state.Global),
                            new ReportCell(Sites(state.ObjectsOn), state.ObjectsOn.Count),
                            new ReportCell(Sites(state.ObjectsOff), state.ObjectsOff.Count),
                            new ReportCell(People(state.PeopleOn), state.PeopleOn.Count),
                            new ReportCell(People(state.PeopleOff), state.PeopleOff.Count),
                        ];
                    }),
                ])
            {
                RowRoutes = [.. modules.Select(static module => (string?)(AdminRoutes.AccessForm + "?module=" + module))],
            },
            Links = [MiniAppLink.Close(texts.Resolve("app.back.chat", language))],
        });
    }

    private string Sites(IReadOnlyList<long> ids) =>
        string.Join(", ", ids.Select(objects.FindById).Where(static site => site is not null).Select(static site => site!.Name).Order(StringComparer.CurrentCulture));

    private string People(IReadOnlyList<long> ids) =>
        string.Join(", ", ids.Select(users.FindById).Where(static person => person is not null).Select(static person => person!.FullName).Order(StringComparer.CurrentCulture));
}
