using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Data.Logging;
using IBK.Bots.Core.Localization;

namespace IBK.Bots.Admin.Infrastructure;

/// <summary>
/// What the panel's screens read like. Every date on them is Kyiv's, every list is in the Mini App since 2026-10-06,
/// and every card answers the same question first: what is this, then what is true of it, then what may be done.
/// </summary>
public sealed class AdminCards
{
    /// <summary>The screen shown when the thing a card is about has gone while somebody was looking at it.</summary>
    public static Screen Gone(FlowContext context, string key)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new Screen(context.Text("admin.menu.title"), context.Text(key))
        {
            Keyboard = ScreenKeyboard.Pairs([]),
        };
    }

    /// <summary>
    /// One object's card: its code, whether it is working, and who is on it — the foremen assigned to it by name.
    /// Somebody with «усі об'єкти» may work here too and is not listed: every site would list them.
    /// </summary>
    public static IReadOnlyList<string> Site(FlowContext context, ObjectInfo site, IUserDirectory users)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(users);

        IReadOnlyList<string> foremen =
        [
            .. users.All()
                .Where(person => person.IsForeman && person.IsAssignedTo(site.Id) && person.IsActive)
                .OrderBy(static person => person.FullName, StringComparer.CurrentCulture)
                .Select(static person => person.FullName),
        ];

        return
        [
            context.Text("admin.objects.card.code", site.Code),
            context.Text(site.IsActive ? "admin.objects.card.active" : "admin.objects.card.archived"),
            context.Text(
                "admin.objects.card.foremen",
                foremen.Count == 0 ? context.Text("admin.none") : string.Join(", ", foremen)),
        ];
    }

    /// <summary>One person's card: what they are, where they work, and whether the bot can reach them.</summary>
    public static IReadOnlyList<string> Person(
        FlowContext context,
        UserInfo person,
        IObjectDirectory objects,
        Invite? invite)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(person);
        ArgumentNullException.ThrowIfNull(objects);

        List<string> lines =
        [
            context.Text("admin.people.card.phone", person.Phone ?? context.Text("admin.form.empty")),
            context.Text("admin.people.card.roles", person.Roles.Count == 0 ? context.Text("admin.none") : Roles(context, person.Roles)),
            context.Text(person.IsActive ? "admin.people.card.active" : "admin.people.card.disabled"),
            context.Text("admin.people.card.objects", Sites(context, person.AllObjects, person.ObjectIds, objects)),
            context.Text("admin.people.card.language", Language(context, person.Language)),
        ];

        if (person.TelegramUserId is null)
        {
            lines.Add(invite is null
                ? context.Text("admin.people.card.not_invited")
                : context.Text("admin.people.card.invited", Day(invite.CreatedAt)));
        }
        else
        {
            lines.Add(context.Text("admin.people.card.bound"));
        }

        // Their own card: what the platform will not let them do to themselves, said before they try.
        if (person.Id == context.User.Id)
        {
            lines.Add(context.Text("admin.people.card.self"));
        }

        return lines;
    }

    /// <summary>A language as Help's switch names it: its flag and its own name — «🇬🇧 English».</summary>
    public static string Language(FlowContext context, string languageCode)
    {
        ArgumentNullException.ThrowIfNull(context);

        string flag = languageCode switch
        {
            Languages.English => "🇬🇧",
            Languages.Russian => "🇷🇺",
            _ => "🇺🇦",
        };
        return flag + " " + context.Text("lang." + (Languages.IsSupported(languageCode) ? languageCode : Languages.Default));
    }

    /// <summary>A role as the panel names it: its sign and its name — «👷 Прораб», «🧮 Кошторисник».</summary>
    public static string Role(FlowContext context, string roleCode)
    {
        ArgumentNullException.ThrowIfNull(context);
        return RoleSign(roleCode) + " " + context.Text(RoleCodes.NameKey(roleCode));
    }

    /// <summary>Several roles, in the platform's order, as one line.</summary>
    public static string Roles(FlowContext context, IEnumerable<string> roleCodes)
    {
        ArgumentNullException.ThrowIfNull(roleCodes);
        HashSet<string> held = new(roleCodes, StringComparer.Ordinal);
        return string.Join(", ", RoleCodes.All.Where(held.Contains).Select(role => Role(context, role)));
    }

    /// <summary>The sign in front of a role's name; one per role, so a list of them is read at a glance.</summary>
    public static string RoleSign(string roleCode) => roleCode switch
    {
        RoleCodes.Foreman => "👷",
        RoleCodes.Office => "🧮",
        RoleCodes.Admin => "⚙️",
        _ => "🎭",
    };

    /// <summary>Where somebody works: «🌐 усі (і нові)», the names of their objects, or «нема».</summary>
    public static string Sites(FlowContext context, bool allObjects, IReadOnlyList<long> objectIds, IObjectDirectory objects)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(objectIds);
        ArgumentNullException.ThrowIfNull(objects);

        if (allObjects)
        {
            return context.Text("admin.people.card.all_objects");
        }

        IReadOnlyList<string> names =
        [
            .. objectIds
                .Select(objects.FindById)
                .Where(static item => item is not null)
                .Select(static item => item!.Name)
                .OrderBy(static name => name, StringComparer.CurrentCulture),
        ];
        return names.Count == 0 ? context.Text("admin.none") : string.Join(", ", names);
    }

    /// <summary><c>t.me/&lt;bot&gt;?start=inv_&lt;code&gt;</c> — the one shape Telegram turns into a working Start.</summary>
    public static string Link(string botUsername, Invite invite)
    {
        ArgumentNullException.ThrowIfNull(invite);
        return $"https://t.me/{botUsername}?start={invite.Payload}";
    }

    /// <summary>One reminder rule as its line in the list: when, to whom, and whether it is running.</summary>
    public static string Rule(FlowContext context, ReminderRule rule, IObjectDirectory objects, IUserDirectory users)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(users);

        string target = rule.ScopeType == ReminderScopes.ObjectScope
            ? objects.FindById(rule.ScopeId)?.Name ?? rule.ScopeId.ToString(CultureInfo.InvariantCulture)
            : users.All().FirstOrDefault(person => person.Id == rule.ScopeId)?.FullName
              ?? rule.ScopeId.ToString(CultureInfo.InvariantCulture);

        return context.Text(
            "admin.rules.line",
            rule.Status == ReminderStatuses.Active ? "✅" : "⏸",
            context.Text("admin.rules.kind." + rule.Kind),
            target,
            rule.TimeLocal.ToString("HH\\:mm", CultureInfo.InvariantCulture),
            Days(context, rule.DaysOfWeek));
    }

    /// <summary>The days a rule covers, as people say them: «будні», «щодня», or the short names.</summary>
    public static string Days(FlowContext context, IReadOnlyList<int> days)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(days);

        if (days.Count == 0 || days.Count == 7)
        {
            return context.Text("admin.rules.days.every");
        }

        if (days.Count == 5 && days.All(static day => day is >= 1 and <= 5))
        {
            return context.Text("admin.rules.days.weekdays");
        }

        return string.Join(" ", days.Order().Select(day => context.Text("admin.rules.day." + day.ToString(CultureInfo.InvariantCulture))));
    }

    /// <summary>One log line as the 🕘 Останні list shows it: when, how bad, which module, and what happened.</summary>
    public static string LogLine(AppLogRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return $"{Moment(row.At)} {Level(row.Level)} {row.ModuleCode ?? ModuleCodes.Core} · {Trim(row.Message)}";
    }

    /// <summary>The whole of one record, as 🔎 За кодом answers.</summary>
    public static IReadOnlyList<string> LogRecord(FlowContext context, AppLogRow row)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(row);

        List<string> lines =
        [
            context.Text("admin.logs.at", Moment(row.At)),
            context.Text("admin.logs.level", Level(row.Level)),
            context.Text("admin.logs.module", row.ModuleCode ?? ModuleCodes.Core),
            context.Text("admin.logs.message", Trim(row.Message)),
        ];

        if (row.EventCode is { Length: > 0 } code)
        {
            lines.Add(context.Text("admin.logs.event", code));
        }

        if (row.Exception is { Length: > 0 } exception)
        {
            // The first line only: a stack trace on a phone is not information, it is a wall.
            int end = exception.IndexOf('\n', StringComparison.Ordinal);
            lines.Add(context.Text("admin.logs.exception", end < 0 ? exception : exception[..end]));
        }

        return lines;
    }

    /// <summary>The status screen, in the order somebody reads it: am I alive, is anything stuck, what does it cost.</summary>
    public static IReadOnlyList<string> Status(FlowContext context, StatusSnapshot status)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(status);

        List<string> lines =
        [
            context.Text(status.IsReady ? "admin.status.ready" : "admin.status.not_ready", status.NotReadyReason ?? string.Empty),
            context.Text(
                "admin.status.jobs",
                status.ScheduledJobs.ToString(CultureInfo.InvariantCulture),
                status.FailedJobs.ToString(CultureInfo.InvariantCulture),
                status.NextJobAt is { } next ? Moment(next) : context.Text("admin.none")),
            context.Text("admin.status.outbox", status.PendingMessages.ToString(CultureInfo.InvariantCulture)),
            context.Text("admin.status.approvals", status.OpenApprovals.ToString(CultureInfo.InvariantCulture)),
            context.Text("admin.status.errors", status.ErrorsToday.ToString(CultureInfo.InvariantCulture)),
            context.Text("admin.status.ai", status.AiSpendThisMonth.ToString("0.00", CultureInfo.InvariantCulture)),
            context.Text("admin.status.drafts", status.Drafts.Count.ToString(CultureInfo.InvariantCulture)),
        ];

        if (status.Degraded.Count > 0)
        {
            lines.Add(context.Text("admin.status.degraded", string.Join(", ", status.Degraded.Select(static item => item.Code))));
        }

        return lines;
    }

    /// <summary>A day as this platform writes days: Kyiv's, and short.</summary>
    public static string Day(DateTimeOffset moment) => Formats.Local(moment).ToString("dd.MM", CultureInfo.InvariantCulture);

    /// <summary>An instant, Kyiv time; the only clock any screen in this system shows (plan/05 §4).</summary>
    public static string Moment(DateTimeOffset moment) =>
        Formats.Local(moment).ToString("dd.MM HH:mm", CultureInfo.InvariantCulture);

    /// <summary>The severity of a row, as an icon. The stored number is Serilog's, so it is mapped, never cast.</summary>
    private static string Level(int level) =>
        AppLogRow.SeverityOf(level) switch
        {
            ErrorLevel.Critical => "🛑",
            ErrorLevel.Error => "❌",
            ErrorLevel.Notice => "⚠️",
            _ => "ℹ️",
        };

    /// <summary>A message long enough to be a paragraph is not a list item.</summary>
    private static string Trim(string message) =>
        message.Length <= 160 ? message : message[..159] + "…";

}
