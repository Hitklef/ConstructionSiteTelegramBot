using System.Globalization;
using IBK.Bots.Admin.Infrastructure;
using IBK.Bots.Admin.Infrastructure.Flows;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Approvals;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Ui;
using IBK.Bots.Expenses.Infrastructure;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure;
using IBK.Bots.Office.Infrastructure;
using IBK.Bots.Office.Infrastructure.Callbacks;
using IBK.Bots.Staffing.Infrastructure;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// The whole system in one process, composed the way the Host composes it — all five modules on one bot, three
/// roles — and walked the way people will walk it on the first day. The module suites prove each module on its
/// own; this proves that they fit: every menu button opens the flow it names, the office's sub-menu carries the
/// other modules' operations, the administrator's panel opens every section, and the paths no module test walks
/// (the settings card, the resource-sheet import with a real file, the object picker past one page) work.
/// </summary>
public sealed class WholeSystemSmokeTests
{
    /// <summary>A foreman sees his three modules, and each button opens that module's flow rather than a hint.</summary>
    [DatabaseFact]
    public async Task AForemanReachesEachOfHisModulesFromTheMenuAsync()
    {
        await using Stack stack = await Stack.StartAsync(nameof(AForemanReachesEachOfHisModulesFromTheMenuAsync));

        await stack.SendAsync("/start", Stack.ForemanAccount);
        IReadOnlyList<string> menu = stack.Buttons(Stack.ForemanAccount);
        Assert.Equal(
            [stack.Text(ExpensesTexts.Menu), stack.Text(StaffingTexts.Menu), stack.Text(MaterialsTexts.Menu), stack.Text("menu.help")],
            menu);

        foreach ((string caption, string module, string flow) in new[]
                 {
                     (ExpensesTexts.Menu, ModuleCodes.Expenses, new ExpensesModule().MenuEntry.EntryFlowCode),
                     (StaffingTexts.Menu, ModuleCodes.Staffing, new StaffingModule().MenuEntry.EntryFlowCode),
                     (MaterialsTexts.Menu, ModuleCodes.Materials, new MaterialsModule().MenuEntry.EntryFlowCode),
                 })
        {
            await stack.SendAsync(stack.Text(caption), Stack.ForemanAccount);

            // Inside the flow: a draft on its first real step, and the two navigation buttons under the screen.
            DraftState draft = Assert.IsType<DraftState>(await stack.DraftAsync(Stack.ForemanAccount));
            Assert.Equal(module, draft.ModuleCode);
            Assert.Equal(flow, draft.FlowCode);
            Assert.Contains(stack.Text(ScreenRenderer.MenuKey), stack.Buttons(Stack.ForemanAccount));
            Assert.DoesNotContain(stack.Text("menu.what", stack.Foreman.FullName), stack.Last(Stack.ForemanAccount), StringComparison.Ordinal);

            await stack.SendAsync(stack.Text(ScreenRenderer.MenuKey), Stack.ForemanAccount);
            Assert.Null(await stack.DraftAsync(Stack.ForemanAccount));
        }
    }

    /// <summary>
    /// The office's sub-menu is assembled from what the other modules registered (plan/09 §4), and the one
    /// operation no module test drives with a real file — 📄 the resource sheet — imports a workbook end to end,
    /// and refuses one longer than <c>limits.xlsx_max_rows</c> whole rather than importing its head.
    /// </summary>
    [DatabaseFact]
    public async Task TheOfficeImportsAResourceSheetThroughTheMaterialsOperationAsync()
    {
        await using Stack stack = await Stack.StartAsync(nameof(TheOfficeImportsAResourceSheetThroughTheMaterialsOperationAsync));

        await stack.SendAsync("/start", Stack.OfficeAccount);
        Assert.Contains(stack.Text(OfficeTexts.Menu), stack.Buttons(Stack.OfficeAccount));
        await stack.SendAsync(stack.Text(OfficeTexts.Menu), Stack.OfficeAccount);
        Assert.Equal(
            [
                stack.Text("office.menu.queue"),
                stack.Text("materials.op.import_sheet"),
                stack.Text("materials.op.import_act"),
                stack.Text("materials.op.report"),
            ],
            [.. stack.Buttons(Stack.OfficeAccount).Where(caption => caption != stack.Text(ScreenRenderer.BackKey) && caption != stack.Text(ScreenRenderer.MenuKey))]);

        // One object, so the picker fills itself in and the first screen asks for the file.
        await stack.SendAsync(stack.Text("materials.op.import_sheet"), Stack.OfficeAccount);
        Assert.Contains(stack.Text("materials.import.what", stack.Site.Name), stack.Last(Stack.OfficeAccount), StringComparison.Ordinal);

        string[][] estimate =
        [
            ["№ поз.", "Найменування", "Од. вим.", "К-сть", "Ціна за одиницю"],
            ["1", "Цемент М500", "мішок", "120", "230"],
            ["2", "Пісок річковий", "т", "12", "1 200"],
            ["3", "Профіль CD 60х27", "шт", "300", "89"],
        ];
        await stack.DocumentAsync(estimate, Stack.OfficeAccount);
        await stack.DrainAsync();

        Assert.Equal(1, await stack.CountAsync("SELECT count(*) FROM materials.resource_versions WHERE is_current"));
        Assert.Equal(3, await stack.CountAsync("SELECT count(*) FROM materials.resource_items"));
        Assert.Contains(stack.Messages(Stack.OfficeAccount), message => message.Contains(stack.Text("materials.import.first"), StringComparison.Ordinal));

        // A corrected sheet is a second version, and the office reads what it changed: one line added, one renamed
        // with a new quantity, one gone, and the section row that was skipped — the report plan/15 §4 promises.
        string[][] corrected =
        [
            ["№ поз.", "Найменування", "Од. вим.", "К-сть", "Ціна за одиницю"],
            ["Розділ 1. Оздоблення", "", "", "", ""],
            ["1", "Цемент М500", "мішок", "120", "230"],
            ["2", "Пісок кар'єрний", "т", "14", "1 200"],
            ["4", "Гіпсокартон 12,5", "лист", "60", "310"],
        ];
        await stack.SendAsync(stack.Text(OfficeTexts.Menu), Stack.OfficeAccount);
        await stack.SendAsync(stack.Text("materials.op.import_sheet"), Stack.OfficeAccount);
        await stack.DocumentAsync(corrected, Stack.OfficeAccount);
        await stack.DrainAsync();

        Assert.Equal(2, await stack.CountAsync("SELECT count(*) FROM materials.resource_versions"));
        Assert.Equal(1, await stack.CountAsync("SELECT count(*) FROM materials.resource_versions WHERE is_current AND version_no = 2"));
        string report = Assert.Single(stack.Messages(Stack.OfficeAccount), message => message.Contains(stack.Text("materials.import.done", stack.Site.Name, "2", "3"), StringComparison.Ordinal));
        Assert.Contains(stack.Text("materials.import.added", "4. Гіпсокартон 12,5"), report, StringComparison.Ordinal);
        Assert.Contains("2. Пісок річковий → Пісок кар'єрний, 12 → 14", report, StringComparison.Ordinal);
        Assert.Contains(stack.Text("materials.import.vanished", "3. Профіль CD 60х27"), report, StringComparison.Ordinal);
        Assert.Contains(stack.Text("materials.import.skipped", "1", "0"), report, StringComparison.Ordinal);

        // The same sheet again, as a library writes it — absolute targets, shared strings under another case. It is
        // read (until 2026-09-28 it was refused: «The workbook has no sheet at xl/xl/worksheets/sheet1.xml»), and a
        // version that changed nothing says so instead of calling itself the first.
        await stack.SendAsync(stack.Text(OfficeTexts.Menu), Stack.OfficeAccount);
        await stack.SendAsync(stack.Text("materials.op.import_sheet"), Stack.OfficeAccount);
        await stack.DocumentAsync(corrected, Stack.OfficeAccount, WorkbookLayout.Library);
        await stack.DrainAsync();

        string same = Assert.Single(stack.Messages(Stack.OfficeAccount), message => message.Contains(stack.Text("materials.import.done", stack.Site.Name, "3", "3"), StringComparison.Ordinal));
        Assert.Contains(stack.Text("materials.import.same"), same, StringComparison.Ordinal);
        Assert.DoesNotContain(stack.Text("materials.import.first"), same, StringComparison.Ordinal);

        // A file that is not a workbook, and a workbook that is not an estimate: both are refused in the person's
        // words, and the screen waits for the right file. Until 2026-09-28 the person read the English exception.
        await stack.SendAsync(stack.Text(OfficeTexts.Menu), Stack.OfficeAccount);
        await stack.SendAsync(stack.Text("materials.op.import_sheet"), Stack.OfficeAccount);
        await stack.NotAWorkbookAsync("це не таблиця"u8.ToArray(), Stack.OfficeAccount);
        Assert.Contains(stack.Text("materials.import.failed", stack.Text("materials.import.not_xlsx")), stack.Last(Stack.OfficeAccount), StringComparison.Ordinal);
        await stack.DocumentAsync([["Дата", "Сума"], ["01.09", "100"]], Stack.OfficeAccount);
        Assert.Contains(stack.Text("materials.import.failed", stack.Text("materials.import.no_header")), stack.Last(Stack.OfficeAccount), StringComparison.Ordinal);
        await stack.DocumentAsync([["Найменування", "К-сть"], ["Цемент", "0"]], Stack.OfficeAccount);
        Assert.Contains(stack.Text("materials.import.failed", stack.Text("materials.import.no_positions")), stack.Last(Stack.OfficeAccount), StringComparison.Ordinal);
        Assert.Equal(3, await stack.CountAsync("SELECT count(*) FROM materials.resource_versions"));

        // The ceiling is the administrator's to set; a sheet over it is refused on the screen and nothing is written.
        await stack.Platform.SettingsAdministration.SetGlobalAsync("limits.xlsx_max_rows", "2", actorUserId: null);
        await stack.Platform.ReloadAsync();
        await stack.SendAsync(stack.Text(ScreenRenderer.MenuKey), Stack.OfficeAccount);
        await stack.SendAsync(stack.Text(OfficeTexts.Menu), Stack.OfficeAccount);
        await stack.SendAsync(stack.Text("materials.op.import_sheet"), Stack.OfficeAccount);
        await stack.DocumentAsync(estimate, Stack.OfficeAccount);

        Assert.Contains(stack.Text("materials.import.too_long", "2"), stack.Last(Stack.OfficeAccount), StringComparison.Ordinal);
        Assert.Equal(3, await stack.CountAsync("SELECT count(*) FROM materials.resource_versions"));
    }

    /// <summary>
    /// A module's report, asked for and answered through the platform's wizard by the office: the foreman hands in
    /// a timesheet, the office opens 📈 Звіти from its sub-menu, picks «Табель за день», answers the one date
    /// question — a kind of screen no Core report asks, so no wizard test had shown it — and reads the names back.
    /// Part 21's third review: the staffing functions were proved by SQL and the wizard by Core's own reports, and
    /// the two had never met.
    /// </summary>
    [DatabaseFact]
    public async Task TheOfficeRunsTheStaffingDayReportThroughTheWizardAsync()
    {
        await using Stack stack = await Stack.StartAsync(nameof(TheOfficeRunsTheStaffingDayReportThroughTheWizardAsync));
        DateOnly today = Formats.Today(stack.Platform.Clock!);

        // The foreman's timesheet for today: one object, so the picker fills itself in; the date; the names; ✅.
        await stack.SendAsync("/start", Stack.ForemanAccount);
        await stack.SendAsync(stack.Text(StaffingTexts.Menu), Stack.ForemanAccount);
        await stack.SendAsync(stack.Text("date.today", Formats.Day(today)), Stack.ForemanAccount);
        await stack.SendAsync("Петренко П., Іваненко І., Коваль О.", Stack.ForemanAccount);
        await stack.SendAsync(stack.Text("confirm.yes"), Stack.ForemanAccount);
        Assert.Equal(1, await stack.CountAsync("SELECT count(*) FROM staffing.reports WHERE status = 'current'"));

        // The estimator's own menu no longer carries the engine (owner, 2026-10-13: four buttons for the estimator); the
        // administrator — who is also an estimator — reaches 📈 Звіти from ⚙️ Адмін, and the list is still the office's.
        await stack.SendAsync("/start", Stack.OfficeAccount);
        await stack.SendAsync(stack.Text(OfficeTexts.Menu), Stack.OfficeAccount);
        Assert.DoesNotContain(stack.Text("report.menu"), stack.Buttons(Stack.OfficeAccount));
        await stack.SendAsync("/start", Stack.AdminAccount);
        await stack.SendAsync(stack.Text(AdminTexts.Menu), Stack.AdminAccount);
        await stack.SendAsync(stack.Text("report.menu"), Stack.AdminAccount);
        Assert.Contains(stack.Text("staffing.report.by_day"), stack.Buttons(Stack.AdminAccount));
        await stack.SendAsync(stack.Text("staffing.report.by_day"), Stack.AdminAccount);
        Assert.Contains(stack.Text("report.date.what"), stack.Last(Stack.AdminAccount), StringComparison.Ordinal);
        await stack.SendAsync(stack.Text("date.today", Formats.Day(today)), Stack.AdminAccount);
        Assert.Contains(stack.Text("report.objects.what"), stack.Last(Stack.AdminAccount), StringComparison.Ordinal);
        await stack.SendAsync(stack.Text("report.all"), Stack.AdminAccount);
        Assert.Contains(stack.Text("report.summary.what"), stack.Last(Stack.AdminAccount), StringComparison.Ordinal);
        Assert.Contains(Formats.FullDay(today), stack.Last(Stack.AdminAccount), StringComparison.Ordinal);
        await stack.SendAsync(stack.Text("report.run"), Stack.AdminAccount);

        // The answer names the object and carries the three names the foreman typed; the run is recorded as done.
        string answer = Assert.Single(stack.Messages(Stack.AdminAccount), message => message.Contains(stack.Text("report.rows", "1"), StringComparison.Ordinal));
        Assert.Contains(stack.Site.Name, answer, StringComparison.Ordinal);
        Assert.Contains("Петренко П.", answer, StringComparison.Ordinal);
        Assert.Contains("Коваль О.", answer, StringComparison.Ordinal);
        Assert.Equal(1, await stack.CountAsync("SELECT count(*) FROM core.report_runs WHERE status = 'done'"));
    }

    /// <summary>
    /// The administrator's panel opens every section, and ⚙️ Налаштування — never driven through the conversation by
    /// a module test until part 21's review — shows a key with the description it has since that review, and flips
    /// it from the card.
    /// </summary>
    [DatabaseFact]
    public async Task TheAdministratorOpensEverySectionAndChangesASettingFromItsCardAsync()
    {
        await using Stack stack = await Stack.StartAsync(nameof(TheAdministratorOpensEverySectionAndChangesASettingFromItsCardAsync));

        await stack.SendAsync("/start", Stack.AdminAccount);
        Assert.Contains(stack.Text(AdminTexts.Menu), stack.Buttons(Stack.AdminAccount));
        Assert.DoesNotContain(stack.Text(OfficeTexts.Menu), stack.Buttons(Stack.AdminAccount));

        foreach (string section in new[] { "admin.menu.objects", "admin.menu.people", "admin.menu.access", "admin.menu.rules", "admin.menu.logs", "admin.menu.status", "admin.menu.settings" })
        {
            await stack.SendAsync(stack.Text(ScreenRenderer.MenuKey), Stack.AdminAccount);
            await stack.SendAsync(stack.Text(AdminTexts.Menu), Stack.AdminAccount);
            Assert.Contains(stack.Text(section), stack.Buttons(Stack.AdminAccount));
            await stack.SendAsync(stack.Text(section), Stack.AdminAccount);

            // A section is a step of its own, not the panel again with a hint under it.
            DraftState draft = Assert.IsType<DraftState>(await stack.DraftAsync(Stack.AdminAccount));
            Assert.Equal(AdminFlow.FlowCode, draft.FlowCode);
            Assert.NotEqual(AdminFlow.MenuStepCode, draft.StepCode);
            Assert.DoesNotContain(stack.Text("admin.menu.hint"), stack.Last(Stack.AdminAccount), StringComparison.Ordinal);
        }

        // Since 2026-10-06 the keys are the Mini App's list, a row opens the key's form, and the form answers into the
        // section: the value is shown beside the current one, ✅ writes it, and the key's card is where it lands.
        const string key = "notify.admin_direct_errors";
        await stack.SendAsync(stack.Text(ScreenRenderer.MenuKey), Stack.AdminAccount);
        await stack.SendAsync(stack.Text(AdminTexts.Menu), Stack.AdminAccount);
        await stack.SendAsync(stack.Text("admin.menu.settings"), Stack.AdminAccount);
        Assert.Contains(stack.Text("admin.settings.all"), stack.Buttons(Stack.AdminAccount));
        Assert.DoesNotContain(key, stack.Buttons(Stack.AdminAccount));

        await stack.FormAsync(new { key, value = true }, "setting", Stack.AdminAccount);
        Assert.Contains(stack.Text("admin.settings.edit.new", "true"), stack.Last(Stack.AdminAccount), StringComparison.Ordinal);
        await stack.PressAsync(stack.Text("admin.people.edit.save"), Stack.AdminAccount);
        await stack.Platform.ReloadAsync();
        Assert.Equal("true", stack.Platform.Settings.Describe(key)!.GlobalValue);
        Assert.Contains(stack.Text($"setting.{key}.description"), stack.Last(Stack.AdminAccount), StringComparison.Ordinal);
        Assert.DoesNotContain(stack.Text("admin.settings.card.no_description"), stack.Last(Stack.AdminAccount), StringComparison.Ordinal);
        Assert.Contains(stack.Text("admin.settings.edit"), stack.Buttons(Stack.AdminAccount));
    }

    /// <summary>
    /// Owner's request 2026-09-28, walked through the whole system from one account: on his own card («👤 Мій профіль»)
    /// the administrator ticks the foreman and the estimator beside his admin role — which stays locked — and «🌐 Усі
    /// об'єкти»; then he asks for materials on a site nobody ever assigned him to, and approves that request from the
    /// estimator's queue. Every screen on the way reaches Telegram: none has both keyboards.
    /// </summary>
    [DatabaseFact]
    public async Task TheAdministratorTriesTheBotAsAForemanAndAsTheEstimatorAsync()
    {
        await using Stack stack = await Stack.StartAsync(nameof(TheAdministratorTriesTheBotAsAForemanAndAsTheEstimatorAsync));
        ObjectInfo other = (await stack.Platform.Objects.CreateAsync(new NewObject("VOL", "Волошка"), actorUserId: null)).Value;
        await stack.Platform.ReloadAsync();

        await stack.SendAsync("/start", Stack.AdminAccount);
        Assert.DoesNotContain(stack.Text(OfficeTexts.Menu), stack.Buttons(Stack.AdminAccount));
        await stack.SendAsync(stack.Text(AdminTexts.Menu), Stack.AdminAccount);
        await stack.SendAsync(stack.Text("admin.menu.me"), Stack.AdminAccount);

        // Since 2026-10-06 the card is changed through the Mini App form: «✏️ Редагувати» on the bottom keyboard opens
        // it, and what it sends back is shown once more and saved with ✅.
        Assert.Contains(stack.Text("admin.people.edit"), stack.Buttons(Stack.AdminAccount));
        await stack.FormAsync(new
        {
            name = stack.Admin.FullName,
            phone = stack.Admin.Phone,
            roles = new[] { RoleCodes.Foreman, RoleCodes.Office, RoleCodes.Admin },
            all = true,
            objects = Array.Empty<string>(),
            lang = Languages.Default,
            user = stack.Admin.Id.ToString(CultureInfo.InvariantCulture),
        }, "person", Stack.AdminAccount);
        Assert.Contains(stack.Text("admin.people.edit.what", stack.Admin.FullName), stack.Last(Stack.AdminAccount), StringComparison.Ordinal);
        await stack.PressAsync(stack.Text("admin.people.edit.save"), Stack.AdminAccount);

        UserInfo admin = stack.Platform.UserDirectory.FindById(stack.Admin.Id)!;
        Assert.Equal([RoleCodes.Foreman, RoleCodes.Office, RoleCodes.Admin], admin.Roles);
        Assert.True(admin.AllObjects && admin.CanUseObject(other.Id) && !admin.IsAssignedTo(other.Id));

        // The estimator's 📥 is on his menu now, beside the foreman's modules and the panel.
        await stack.PressAsync(stack.Text(ScreenRenderer.MenuKey), Stack.AdminAccount);
        Assert.Contains(stack.Text(OfficeTexts.Menu), stack.Buttons(Stack.AdminAccount));
        Assert.Contains(stack.Text(MaterialsTexts.Menu), stack.Buttons(Stack.AdminAccount));
        Assert.Contains(stack.Text(AdminTexts.Menu), stack.Buttons(Stack.AdminAccount));

        // As a foreman: 📦 → Волошка, which the picker offers although nobody assigned it → ➕ → the text → ✅.
        await stack.SendAsync(stack.Text(MaterialsTexts.Menu), Stack.AdminAccount);
        Assert.Contains(stack.Buttons(Stack.AdminAccount), caption => caption.Contains(stack.Site.Name, StringComparison.Ordinal));
        await stack.SendAsync(stack.Buttons(Stack.AdminAccount).First(caption => caption.Contains(other.Name, StringComparison.Ordinal)), Stack.AdminAccount);
        await stack.SendAsync(stack.Text("materials.action.new"), Stack.AdminAccount);
        await stack.FormAsync(new { sheet = "", off = "цемент М500 10 мішок" }, "mt_request_pick", Stack.AdminAccount);
        Assert.Contains(stack.Text("confirm.what"), stack.Last(Stack.AdminAccount), StringComparison.Ordinal);
        await stack.SendAsync(stack.Text("confirm.yes"), Stack.AdminAccount);
        await stack.DrainAsync();

        IApprovals approvals = stack.Platform.Services.GetRequiredService<IApprovals>();
        Approval waiting = Assert.Single(await approvals.PendingForRoleAsync(RoleCodes.Office));
        Assert.Equal((admin.Id, (long?)other.Id), (waiting.RequestedBy, waiting.ObjectId));

        // As the estimator: 📥 → 📥 Черга → the request → 📅 Дата доставки → «без дати» (plan/15 §10: the date is
        // the approval, and «без дати» orders it with the date to follow).
        await stack.SendAsync("/start", Stack.AdminAccount);
        await stack.SendAsync(stack.Text(OfficeTexts.Menu), Stack.AdminAccount);
        await stack.SendAsync(stack.Text("office.menu.queue"), Stack.AdminAccount);
        Assert.Contains(stack.Inline(Stack.AdminAccount), button => button.CallbackData == OfficeCallbacks.Open(waiting.Id));
        await stack.TapAsync(OfficeCallbacks.Open(waiting.Id), Stack.AdminAccount);
        Assert.Contains("VOL-00001", stack.Last(Stack.AdminAccount), StringComparison.Ordinal);
        await stack.TapAsync(ApprovalCallbacks.Approve(waiting.Id), Stack.AdminAccount);
        await stack.SendAsync(stack.Text("materials.ordered.date.skip"), Stack.AdminAccount);
        await stack.DrainAsync();

        Approval decided = (await approvals.FindAsync(waiting.Id))!;
        Assert.Equal((ApprovalStatuses.Approved, (long?)admin.Id), (decided.Status, decided.DecidedBy));
        Request request = (await stack.Platform.Services.GetRequiredService<IRequestStore>().FindAsync(waiting.SubjectId))!;
        Assert.Equal(("VOL-00001", admin.Id, RequestStatuses.Ordered), (request.PublicId, request.CreatedBy, request.Status));
        Assert.Empty(stack.Telegram.Invalid);
    }

    /// <summary>
    /// UI_KIT §4: ten objects a page and «▾ Ще…» for the rest. Until part 21's review the picker showed the first
    /// ten and no way to the eleventh, and <c>objects.per_page</c> was read by nobody.
    /// </summary>
    [DatabaseFact]
    public async Task AForemanWithManyObjectsTurnsThePagesOfThePickerAsync()
    {
        await using Stack stack = await Stack.StartAsync(nameof(AForemanWithManyObjectsTurnsThePagesOfThePickerAsync));
        IReadOnlyList<ObjectInfo> sites = await stack.AssignObjectsAsync(Stack.BusyForemanAccount, 12);
        IReadOnlyList<string> ordered = [.. sites.Select(static site => site.Name).Order(StringComparer.CurrentCulture)];

        await stack.SendAsync("/start", Stack.BusyForemanAccount);
        await stack.SendAsync(stack.Text(MaterialsTexts.Menu), Stack.BusyForemanAccount);

        IReadOnlyList<string> first = stack.Buttons(Stack.BusyForemanAccount);
        Assert.Equal(ordered.Take(ObjectStep.PageSize), first.Take(ObjectStep.PageSize));
        Assert.Contains(stack.Text("object.more", "1", "2"), first);
        Assert.DoesNotContain(ordered[11], first);

        await stack.SendAsync(stack.Text("object.more", "1", "2"), Stack.BusyForemanAccount);
        IReadOnlyList<string> second = stack.Buttons(Stack.BusyForemanAccount);
        Assert.Equal(ordered.Skip(ObjectStep.PageSize), second.Take(2));
        Assert.Contains(stack.Text("object.more", "2", "2"), second);

        // Round again, then a smaller page from the setting.
        await stack.SendAsync(stack.Text("object.more", "2", "2"), Stack.BusyForemanAccount);
        Assert.Equal(ordered.Take(ObjectStep.PageSize), stack.Buttons(Stack.BusyForemanAccount).Take(ObjectStep.PageSize));

        await stack.SendAsync(stack.Text("object.more", "1", "2"), Stack.BusyForemanAccount);
        await stack.SendAsync(ordered[11], Stack.BusyForemanAccount);
        DraftState draft = Assert.IsType<DraftState>(await stack.DraftAsync(Stack.BusyForemanAccount));
        Assert.Equal(sites.Single(site => site.Name == ordered[11]).Id, draft.Draft.ObjectId);

        await stack.Platform.SettingsAdministration.SetGlobalAsync(ObjectStep.PerPageSetting, "4", actorUserId: null);
        await stack.Platform.ReloadAsync();
        await stack.SendAsync(stack.Text(ScreenRenderer.MenuKey), Stack.BusyForemanAccount);
        await stack.SendAsync(stack.Text(MaterialsTexts.Menu), Stack.BusyForemanAccount);
        Assert.Contains(stack.Text("object.more", "1", "3"), stack.Buttons(Stack.BusyForemanAccount));
    }
}
