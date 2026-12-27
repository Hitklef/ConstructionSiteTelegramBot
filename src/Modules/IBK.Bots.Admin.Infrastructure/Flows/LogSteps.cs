using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Data.Logging;
using IBK.Bots.Core.Ui;

namespace IBK.Bots.Admin.Infrastructure.Flows;

/// <summary>
/// 📜 Логи (plan/18 §4, revised 2026-10-06). This is the only place the log is read from, because there are no files:
/// the platform writes everything into <c>core.app_log</c> and an administrator finds it either by the code a person
/// quoted — «🔎 За кодом», in the chat — or by looking at what has gone wrong lately — «📋 Журнал», the Mini App's
/// page with the last week's warnings and errors, which replaced the chat's 🕘 Останні.
/// <para>
/// The chain behind a code is not rebuilt here either — <c>reports.core_incident</c> is the report part 19 already
/// ships, reachable from 📊 Звіти with the code as its one answer, so the screen names it rather than duplicating it.
/// </para>
/// </summary>
internal static class LogSteps
{
    private const string ByCodeAction = "by_code";
    private const string AllAction = "all";

    public static IEnumerable<IStep> All(
        AdminCards cards,
        AppLogStore logs,
        IIncidentService incidents,
        IMiniAppLinks links) =>
    [
        new MenuStep(links),
        new ByCodeStep(cards, incidents, logs),
    ];

    /// <summary>📜 Логи, the section: «📋 Журнал» opens the Mini App's page, «🔎 За кодом» asks for a code.</summary>
    private sealed record MenuStep(IMiniAppLinks Links)
        : UiStep(AdminSteps.Logs, "admin.logs.title", AdminSteps.LogCode)
    {
        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            ScreenOption? all = Links.KeyboardButton(AllAction, context.Text("admin.logs.all"), AdminRoutes.Logs);
            List<IReadOnlyList<ScreenOption>> rows = [];
            if (all is not null)
            {
                rows.Add([all]);
            }

            rows.Add([context.Option(ByCodeAction, "admin.logs.by_code")]);
            return Task.FromResult(new Screen(
                Where(context, ModuleCodes.Admin, "admin.logs.title"),
                context.Text("admin.logs.what"),
                context.Text("admin.logs.next"))
            {
                Details = all is null ? [context.Text("admin.form.no_app")] : [],
                Keyboard = new ScreenKeyboard(rows),
            });
        }

        public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            return Task.FromResult(input.Button == ByCodeAction
                ? StepResult.Next(AdminSteps.LogCode)
                : StepResult.Stay(context.Text("admin.logs.hint")));
        }
    }

    /// <summary>
    /// 🔎 За кодом: the person quoted <c>EX-3F7K</c>, and this is the record behind it. The alphabet is decoded by
    /// <see cref="IncidentCode"/> — the one implementation of it in the platform — and the id it gives is what the
    /// log is asked for.
    /// </summary>
    private sealed record ByCodeStep(AdminCards Cards, IIncidentService Incidents, AppLogStore Logs)
        : UiStep(AdminSteps.LogCode, "admin.logs.by_code.title", AdminSteps.Logs)
    {
        public override StepInput Accepts => StepInput.Text;

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            return Task.FromResult(new Screen(
                Where(context, ModuleCodes.Admin, "admin.logs.by_code.title"),
                context.Text("admin.logs.by_code.what"),
                context.Text("admin.logs.by_code.next")));
        }

        public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            string typed = (input.Text ?? string.Empty).Trim();
            if (IncidentCode.Decode(typed) is not { } id)
            {
                return StepResult.Stay(context.Text("admin.logs.by_code.hint"));
            }

            AppLogRow? row = await Logs.FindAsync(id, cancellationToken);
            if (row is null)
            {
                return StepResult.Stay(context.Text("admin.logs.by_code.none"));
            }

            List<string> details = [.. AdminCards.LogRecord(context, row)];
            if (row.CorrelationId is { } correlation)
            {
                IReadOnlyList<AppLogRow> chain = await Logs.FindByCorrelationAsync(correlation, 20, cancellationToken);
                if (chain.Count > 1)
                {
                    details.Add(string.Empty);
                    details.Add(context.Text("admin.logs.chain", chain.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                    details.AddRange(chain.Select(AdminCards.LogLine));
                }
            }

            return StepResult.Redraw(string.Join('\n', details));
        }
    }

    /// <summary>The Mini App's own logs page, when there is one to link to (plan/20 §1).</summary>
    internal static string? Page(IMiniAppLinks links) => links.Page(AdminRoutes.Logs);
}

/// <summary>The panel's Mini App routes (plan/18 §5), named once for the links and the pages both.</summary>
public static class AdminRoutes
{
    public const string Logs = "admin/logs";
    public const string People = "admin/people";
    public const string Objects = "admin/objects";

    /// <summary>The lists the sections open (2026-10-06): a row opens the record's form.</summary>
    public const string Rules = "admin/rules";
    public const string Settings = "admin/settings";
    public const string Access = "admin/access";

    /// <summary>The person form (2026-10-06): a new person without a query, an existing one with <c>?user=</c>.</summary>
    public const string PersonForm = "admin/person";

    /// <summary>The object form (2026-10-06): a new object without a query, an existing one with <c>?object=</c>.</summary>
    public const string ObjectForm = "admin/object";

    /// <summary>
    /// The reminder-rule form (2026-10-06): a new rule, prefilled from the panel's draft when there is one; with
    /// <c>?rule=</c>, an existing rule's status — running, paused, deleted — which is all a rule can change.
    /// </summary>
    public const string RuleForm = "admin/rule";

    /// <summary>One setting's form (2026-10-06): <c>?key=</c> names it; the control is the key's type.</summary>
    public const string SettingForm = "admin/setting";

    /// <summary>One module's access form (2026-10-06): <c>?module=</c> names it.</summary>
    public const string AccessForm = "admin/module";
}
