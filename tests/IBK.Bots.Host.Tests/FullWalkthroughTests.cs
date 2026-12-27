using System.Globalization;
using IBK.Bots.Admin.Infrastructure;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Approvals;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Modules;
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
/// The bot walked from end to end, the way the owner asked on 2026-10-15 («повний прогін бота з усіма його модулями,
/// під усіма ролями і всіма операціями адміна»): the whole system in one process, every module, every role, every
/// section and operation of the administrator, and the Mini App's pages for each role. The smoke suite proves that
/// the modules fit; this walks the day's work through them in order, as people would, and reads what each person
/// was told. Fakes stand in for Telegram, the Claude CLI and the reading of a photographed note; the database, the
/// engine, the jobs, the outbox and the pages are the real ones.
/// </summary>
public sealed class FullWalkthroughTests
{
    private const string TwoItems = """
        {"items":[{"name":"Цемент М500 2 мішки","price":480,"currency":"UAH"},{"name":"Цвяхи","price":120,"currency":"UAH"}],
         "vendor":null,"expense_date":null,"receipt_total":null,"confidence":0.95,"missing_fields":[],
         "clarification_message":null,"clarification_example":null}
        """;

    private static readonly string[] EveryDay = ["1", "2", "3", "4", "5", "6", "7"];

    /// <summary>The foreman's day: an expense by text, a timesheet, a request for materials, its status, and the help.</summary>
    [DatabaseFact]
    public async Task TheForemanRecordsAnExpenseATimesheetAndARequestAsync()
    {
        await using Stack walk = await Stack.StartAsync(nameof(TheForemanRecordsAnExpenseATimesheetAndARequestAsync));
        const long foremanChat = Stack.ForemanAccount;
        DateOnly today = Formats.Today(walk.Platform.Clock!);

        await walk.SendAsync("/start", foremanChat);
        Assert.Equal(
            [walk.Text(ExpensesTexts.Menu), walk.Text(StaffingTexts.Menu), walk.Text(MaterialsTexts.Menu), walk.Text("menu.help")],
            walk.Buttons(foremanChat));

        // 💸 Витрати: the words, the acknowledgement, the job that asks the model, the card, ✅ — two records written.
        walk.Model.Respond(TwoItems);
        await walk.SendAsync(walk.Text(ExpensesTexts.Menu), foremanChat);
        await walk.SendAsync(walk.Text("expenses.kind.text"), foremanChat);
        await walk.SendAsync("цемент 2 мішки 480, цвяхи 120", foremanChat);
        Assert.Contains(walk.Messages(foremanChat), message => message.Contains(walk.Text("expenses.ack.text"), StringComparison.Ordinal));
        Assert.True(await walk.RunJobsAsync() >= 1, "no job ran");
        Assert.Contains(walk.Text("expenses.card.check"), walk.Last(foremanChat), StringComparison.Ordinal);
        Assert.Contains("Цемент М500 2 мішки", walk.Last(foremanChat), StringComparison.Ordinal);
        InlineButton write = Assert.Single(walk.Inline(foremanChat), button => button.Caption == walk.Text("expenses.btn.write"));
        await walk.TapAsync(write.CallbackData, foremanChat);
        Assert.Equal(2, await walk.CountAsync("SELECT count(*) FROM expenses.records WHERE status = 'written'"));

        // 📋 Мої записи lists today's with its total.
        await walk.SendAsync(walk.Text("expenses.kind.records"), foremanChat);
        Assert.Contains(walk.Text("expenses.records.what"), walk.Last(foremanChat), StringComparison.Ordinal);
        Assert.Contains(walk.Text("expenses.records.total", Formats.Money(60_000, Languages.Default)), walk.Last(foremanChat), StringComparison.Ordinal);

        // 👷 Табель: the day, the names, ✅ — one current report.
        await walk.SendAsync("/start", foremanChat);
        await walk.SendAsync(walk.Text(StaffingTexts.Menu), foremanChat);
        await walk.SendAsync(walk.Text("date.today", Formats.Day(today)), foremanChat);
        await walk.SendAsync("Петренко П., Іваненко І., Коваль О.", foremanChat);
        await walk.SendAsync(walk.Text("confirm.yes"), foremanChat);
        Assert.Equal(1, await walk.CountAsync("SELECT count(*) FROM staffing.reports WHERE status = 'current'"));

        // 📦 Матеріали: ➕ a request from the list — in words, as the list's «не у відомості» box sends them (plan/15 §16;
        // the app is published on this stack, so a typed message is answered with the button) — ✅ — one approval
        // waiting for the office; 📋 Стан заявок names it.
        await walk.SendAsync("/start", foremanChat);
        await walk.SendAsync(walk.Text(MaterialsTexts.Menu), foremanChat);
        await walk.SendAsync(walk.Text("materials.action.new"), foremanChat);
        await walk.SendAsync("цемент М500 10 мішок. пісок 2 т", foremanChat);
        Assert.Contains(walk.Text("materials.items.use_list"), walk.Last(foremanChat), StringComparison.Ordinal);
        await walk.FormAsync(new { sheet = "", off = "цемент М500 10 мішок\nпісок 2 т" }, "mt_request_pick", foremanChat);
        Assert.Contains(walk.Text("confirm.what"), walk.Last(foremanChat), StringComparison.Ordinal);
        await walk.SendAsync(walk.Text("confirm.yes"), foremanChat);
        await walk.DrainAsync();
        IApprovals approvals = walk.Platform.Services.GetRequiredService<IApprovals>();
        Approval waiting = Assert.Single(await approvals.PendingForRoleAsync(RoleCodes.Office));
        Assert.Equal(ApprovalKinds.RequestApproval, waiting.Kind);

        await walk.SendAsync("/start", foremanChat);
        await walk.SendAsync(walk.Text(MaterialsTexts.Menu), foremanChat);
        await walk.SendAsync(walk.Text("materials.action.statuses"), foremanChat);
        Assert.Contains("SON-00001", walk.Last(foremanChat), StringComparison.Ordinal);

        // ❓ and back to the menu; nothing the bot sent was a message Telegram would refuse.
        await walk.SendAsync("/start", foremanChat);
        await walk.SendAsync(walk.Text("menu.help"), foremanChat);
        Assert.NotEqual(string.Empty, walk.Last(foremanChat));
        Assert.Empty(walk.Telegram.Invalid);
    }

    /// <summary>
    /// The estimator's day: the resource sheet, the queue with the foreman's request approved with a date, the
    /// photographed delivery note posted from the card, the act, the report on the phone and as a file, the digest.
    /// </summary>
    [DatabaseFact]
    public async Task TheEstimatorApprovesPostsActsAndReportsAsync()
    {
        await using Stack walk = await Stack.StartAsync(nameof(TheEstimatorApprovesPostsActsAndReportsAsync));
        const long foremanChat = Stack.ForemanAccount;
        const long officeChat = Stack.OfficeAccount;
        DateOnly today = Formats.Today(walk.Platform.Clock!);
        IApprovals approvals = walk.Platform.Services.GetRequiredService<IApprovals>();
        IRequestStore requests = walk.Platform.Services.GetRequiredService<IRequestStore>();

        // 📖 Відомість: the estimate as a file, through the office's own menu.
        await walk.SendAsync("/start", officeChat);
        await walk.SendAsync(walk.Text(OfficeTexts.Menu), officeChat);
        Assert.Equal(
            [walk.Text("office.menu.queue"), walk.Text("materials.op.import_sheet"), walk.Text("materials.op.import_act"), walk.Text("materials.op.report")],
            [.. walk.Buttons(officeChat).Where(caption => caption != walk.Text(ScreenRenderer.BackKey) && caption != walk.Text(ScreenRenderer.MenuKey))]);
        await walk.SendAsync(walk.Text("materials.op.import_sheet"), officeChat);
        await walk.DocumentAsync(
            [
                ["№ поз.", "Найменування", "Од. вим.", "К-сть", "Ціна за одиницю"],
                ["1", "Цемент М500", "мішок", "100", "230"],
                ["2", "Пісок річковий", "т", "12", "1 200"],
            ],
            officeChat);
        await walk.DrainAsync();
        Assert.Equal(2, await walk.CountAsync("SELECT count(*) FROM materials.resource_items"));

        // The foreman asks for two positions of the sheet — picked from the list, by their ids.
        IReadOnlyDictionary<string, ResourceItem> sheet = await walk.Platform.Services.GetRequiredService<IResourceStore>().FindAsync(walk.Site.Id, ["1", "2"]);
        await walk.SendAsync("/start", foremanChat);
        await walk.SendAsync(walk.Text(MaterialsTexts.Menu), foremanChat);
        await walk.SendAsync(walk.Text("materials.action.new"), foremanChat);
        await walk.FormAsync(new { sheet = $"{sheet["1"].Id}:40;{sheet["2"].Id}:5", off = "" }, "mt_request_pick", foremanChat);
        await walk.SendAsync(walk.Text("confirm.yes"), foremanChat);
        await walk.DrainAsync();
        Approval waiting = Assert.Single(await approvals.PendingForRoleAsync(RoleCodes.Office));

        // 📥 Черга → the request → ✅ → the date: approved and ordered for the day after tomorrow; the foreman hears it.
        int heard = walk.Messages(foremanChat).Count;
        await walk.SendAsync("/start", officeChat);
        await walk.SendAsync(walk.Text(OfficeTexts.Menu), officeChat);
        await walk.SendAsync(walk.Text("office.menu.queue"), officeChat);
        Assert.Contains(walk.Text("office.queue.waiting", "1"), walk.Last(officeChat), StringComparison.Ordinal);
        Assert.Contains(walk.Inline(officeChat), button => button.CallbackData == OfficeCallbacks.Open(waiting.Id));
        await walk.TapAsync(OfficeCallbacks.Open(waiting.Id), officeChat);
        Assert.Contains("SON-00001", walk.Last(officeChat), StringComparison.Ordinal);
        await walk.TapAsync(ApprovalCallbacks.Approve(waiting.Id), officeChat);
        await walk.SendAsync(Formats.Day(today.AddDays(2)), officeChat);
        await walk.DrainAsync();
        Request request = (await requests.FindAsync(waiting.SubjectId))!;
        Assert.Equal(RequestStatuses.Ordered, request.Status);
        Assert.All(request.Items, item => Assert.Equal(today.AddDays(2), item.ExpectedDate));
        Assert.True(walk.Messages(foremanChat).Count > heard, "the foreman was not told of the decision");

        // 📄 Накладна: the foreman photographs the note for that request; the reading job; the estimator's card; ✅ posts.
        walk.Reader.Reads("РН-7", today, "Будпостач", 9_200_00, ("Цемент М500", "мішок", 40, 230_00, 9_200_00));
        await walk.SendAsync("/start", foremanChat);
        await walk.SendAsync(walk.Text(MaterialsTexts.Menu), foremanChat);
        await walk.SendAsync(walk.Text("materials.action.invoice"), foremanChat);
        await walk.SendAsync(walk.Buttons(foremanChat).First(caption => caption.Contains("SON-00001", StringComparison.Ordinal)), foremanChat);
        // With the app published the chat asks how (plan/16 §11): the photograph, as before.
        await walk.SendAsync(walk.Text("materials.invoice.way.photo"), foremanChat);
        await walk.PhotoAsync("note-1", foremanChat);
        await walk.SendAsync(walk.Text("materials.invoice.photo.send", "1"), foremanChat);
        Assert.True(await walk.RunJobsAsync() >= 1, "the recognition job did not run");
        Approval review = Assert.Single(await approvals.PendingForRoleAsync(RoleCodes.Office));
        Assert.Equal(ApprovalKinds.InvoiceReview, review.Kind);
        Assert.Contains(walk.Messages(officeChat), message => message.Contains("РН-7", StringComparison.Ordinal));
        await walk.TapAsync(ApprovalCallbacks.Approve(review.Id), officeChat);
        await walk.DrainAsync();
        Assert.Equal(1, await walk.CountAsync("SELECT count(*) FROM materials.deliveries WHERE status = 'posted'"));
        Assert.Equal(40m, (decimal)(await walk.ScalarAsync($"SELECT qty_delivered FROM materials.v_request_items WHERE id = {request.Items[0].Id.ToString(CultureInfo.InvariantCulture)}"))!);

        // 📑 Акт: the number, the day, the file.
        await walk.SendAsync("/start", officeChat);
        await walk.SendAsync(walk.Text(OfficeTexts.Menu), officeChat);
        await walk.SendAsync(walk.Text("materials.op.import_act"), officeChat);
        Assert.Contains(walk.Text("materials.act.no.what", walk.Site.Name), walk.Last(officeChat), StringComparison.Ordinal);
        await walk.SendAsync("Акт №1", officeChat);
        await walk.SendAsync(Formats.Day(today), officeChat);
        await walk.DocumentAsync([["№ поз.", "Найменування", "Од. вим.", "К-сть"], ["1", "Цемент М500", "мішок", "30"]], officeChat);
        await walk.DrainAsync();
        Assert.Equal(1, await walk.CountAsync("SELECT count(*) FROM materials.acts"));

        // 📊 Звіти: the button opens the Mini App; its list has the materials report; the report page draws the
        // workbook and the file page is the workbook — with the act's thirty bags on it.
        await walk.SendAsync("/start", officeChat);
        await walk.SendAsync(walk.Text(OfficeTexts.Menu), officeChat);
        Assert.StartsWith("https://bot.test/app/" + MiniAppRoutes.ReportsList + "?", walk.WebAppOf(walk.Text("materials.op.report"), officeChat), StringComparison.Ordinal);
        MiniAppPage list = await walk.PageAsync(MiniAppRoutes.ReportsList, officeChat);
        Assert.Contains(list.Links, link => link.Route == "materials/report");
        MiniAppPage report = await walk.PageAsync("materials/report", officeChat);
        Assert.Equal(walk.Text("materials.report.workbook.title"), report.Title);
        Assert.Contains(report.Sections, section => section.Title == walk.Text("materials.report.sheet.acts"));
        MiniAppLink download = Assert.Single(report.Links, static link => link.IsDownload);
        MiniAppPage file = await walk.PageAsync("materials/report/xlsx", officeChat, ("object", walk.Site.Id.ToString(CultureInfo.InvariantCulture)));
        Assert.NotNull(file.File);
        Assert.Equal(download.FileName, file.File.Name);
        Assert.True(file.File.Content.Length > 1000);

        // The evening digest reaches the office and is one event of the module.
        walk.Platform.Clock!.Advance(TimeSpan.FromHours(14));
        await walk.RunJobAsync(OfficeJobs.Digest);
        Assert.Contains(walk.Platform.Monitoring.Messages, message => message.Definition.Code == OfficeEvents.Digest);
        Assert.Empty(walk.Telegram.Invalid);
    }

    /// <summary>
    /// The administrator's day: every section of the panel done, not only opened — an object and a person created
    /// from their forms, the person invited, the own card given every role, a reminder rule that then reminds, the
    /// journal, the status, a setting — and every operation on the panel: the limit, a manual delivery, closing a
    /// request, the engine's reports and the materials report as a file.
    /// </summary>
    [DatabaseFact]
    public async Task TheAdministratorRunsEverySectionAndOperationAsync()
    {
        await using Stack walk = await Stack.StartAsync(nameof(TheAdministratorRunsEverySectionAndOperationAsync));
        const long adminChat = Stack.AdminAccount;
        const long foremanChat = Stack.ForemanAccount;
        IApprovals approvals = walk.Platform.Services.GetRequiredService<IApprovals>();
        IRequestStore requests = walk.Platform.Services.GetRequiredService<IRequestStore>();

        async Task MenuAsync()
        {
            await walk.SendAsync("/start", adminChat);
            await walk.SendAsync(walk.Text(AdminTexts.Menu), adminChat);
        }

        async Task SectionAsync(string key)
        {
            await MenuAsync();
            await walk.SendAsync(walk.Text(key), adminChat);
        }

        // The panel: every section, and every operation of the other modules the administrator is offered.
        await MenuAsync();
        foreach (string caption in new[]
                 {
                     "admin.menu.objects", "admin.menu.people", "admin.menu.me", "admin.menu.access", "admin.menu.rules", "admin.menu.logs",
                     "report.menu", "materials.op.report", "materials.op.manual_delivery", "materials.op.close_request", "materials.op.request_limit",
                     "admin.menu.status", "admin.menu.settings",
                 })
        {
            Assert.Contains(walk.Text(caption), walk.Buttons(adminChat));
        }

        // 🏗 Об'єкти: ➕ → the form → ✅ creates, with a code of its own and the foreman on it.
        await SectionAsync("admin.menu.objects");
        await walk.SendAsync(walk.Text("admin.objects.new"), adminChat);
        await walk.FormAsync(new { name = "Вишневий", code = "", foremen = new[] { walk.Foreman.Id.ToString(CultureInfo.InvariantCulture) } }, "object", adminChat);
        Assert.Contains(walk.Text("admin.objects.form.code.auto", "VYS"), walk.Last(adminChat), StringComparison.Ordinal);
        await walk.PressAsync(walk.Text("admin.objects.form.create"), adminChat);
        ObjectInfo made = walk.Platform.ObjectDirectory.FindByName("Вишневий")!;
        Assert.NotNull(made);

        // 👷 Люди: ➕ → the form → ✅ creates → 🔁 invites: the link is on the card.
        await SectionAsync("admin.menu.people");
        await walk.SendAsync(walk.Text("admin.people.new"), adminChat);
        await walk.FormAsync(
            new { name = "Олег Новак", phone = "067 222 33 44", roles = new[] { RoleCodes.Foreman }, all = false, objects = new[] { made.Id.ToString(CultureInfo.InvariantCulture) }, lang = "uk" },
            "person",
            adminChat);
        await walk.PressAsync(walk.Text("admin.people.form.create"), adminChat);
        UserInfo oleg = walk.Platform.UserDirectory.FindByPhone("+380672223344")!;
        Assert.Equal([RoleCodes.Foreman], oleg.Roles);
        Assert.Equal([made.Id], oleg.ObjectIds);
        await walk.PressAsync(walk.Text("admin.people.invite"), adminChat);
        Assert.Contains("start=inv_", walk.Last(adminChat), StringComparison.Ordinal);
        Assert.Equal(1, await walk.CountAsync("SELECT count(*) FROM core.invites"));

        // 👤 Мій профіль: every role and every object for the owner's one account.
        await SectionAsync("admin.menu.me");
        await walk.FormAsync(
            new
            {
                name = walk.Admin.FullName,
                phone = walk.Admin.Phone,
                roles = new[] { RoleCodes.Foreman, RoleCodes.Office, RoleCodes.Admin },
                all = true,
                objects = Array.Empty<string>(),
                lang = Languages.Default,
                user = walk.Admin.Id.ToString(CultureInfo.InvariantCulture),
            },
            "person",
            adminChat);
        await walk.PressAsync(walk.Text("admin.people.edit.save"), adminChat);
        UserInfo admin = walk.Platform.UserDirectory.FindById(walk.Admin.Id)!;
        Assert.Equal([RoleCodes.Foreman, RoleCodes.Office, RoleCodes.Admin], admin.Roles);
        Assert.True(admin.AllObjects);

        // 🔔 Нагадування: a rule from the form, and at its hour the evaluator reminds the foreman who sent nothing.
        await SectionAsync("admin.menu.rules");
        await walk.FormAsync(
            new { kind = "staffing_missing", scope = "object", @object = walk.Site.Id.ToString(CultureInfo.InvariantCulture), user = "", time = "18:00", days = EveryDay, only_missing = true },
            "rule",
            adminChat);
        await walk.PressAsync(walk.Text("admin.rules.create"), adminChat);
        Assert.Single(await walk.Platform.Reminders.ListAsync());
        DateOnly today = Formats.Today(walk.Platform.Clock!);
        walk.Platform.Clock!.Set(Formats.FromKyiv(today, new TimeOnly(18, 1)));
        await walk.RemindAsync();
        Assert.Contains(walk.Messages(foremanChat), message => message.Contains(walk.Text("staffing.reminder.missing", Formats.Day(today), walk.Site.Name), StringComparison.Ordinal));

        // 📜 Логи: the journal's screen, a code asked for, and a code nobody has answered as none.
        await SectionAsync("admin.menu.logs");
        await walk.SendAsync(walk.Text("admin.logs.by_code"), adminChat);
        Assert.Contains(walk.Text("admin.logs.by_code.what"), walk.Last(adminChat), StringComparison.Ordinal);
        await walk.SendAsync("ZZ-0000", adminChat);
        Assert.Contains(walk.Text("admin.logs.by_code.none"), walk.Last(adminChat), StringComparison.Ordinal);

        // 📡 Стан: the platform as it is, read on the screen.
        await SectionAsync("admin.menu.status");
        Assert.Contains(walk.Text("admin.status.what"), walk.Last(adminChat), StringComparison.Ordinal);

        // ⚙️ Налаштування: a key from its form, written, its card shown.
        const string key = "notify.admin_direct_errors";
        await SectionAsync("admin.menu.settings");
        await walk.FormAsync(new { key, value = true }, "setting", adminChat);
        await walk.PressAsync(walk.Text("admin.people.edit.save"), adminChat);
        await walk.Platform.ReloadAsync();
        Assert.Equal("true", walk.Platform.Settings.Describe(key)!.GlobalValue);

        // 🔐 Доступи: the staffing module off on both of the foreman's objects (the second is the one created above), and
        // his menu loses it — off on one of two would leave it, because the other object still serves it.
        await SectionAsync("admin.menu.access");
        await walk.FormAsync(
            new { module = ModuleCodes.Staffing, global = true, objects_on = Array.Empty<string>(), objects_off = new[] { walk.Site.Id.ToString(CultureInfo.InvariantCulture), made.Id.ToString(CultureInfo.InvariantCulture) }, people_on = Array.Empty<string>(), people_off = Array.Empty<string>() },
            "access",
            adminChat);
        await walk.PressAsync(walk.Text("admin.people.edit.save"), adminChat);
        Assert.Contains(walk.Text("admin.access.saved"), walk.Last(adminChat), StringComparison.Ordinal);
        await walk.Platform.ReloadAsync();
        Assert.Equal(2, await walk.CountAsync($"SELECT count(*) FROM core.setting_overrides WHERE key = '{MainMenuComposer.AccessSetting(ModuleCodes.Staffing)}'"));
        await walk.SendAsync("/start", foremanChat);
        Assert.DoesNotContain(walk.Text(StaffingTexts.Menu), walk.Buttons(foremanChat));

        // 💰 Ліміт заявки: the object (the administrator now sees two), the sum.
        await MenuAsync();
        await walk.SendAsync(walk.Text("materials.op.request_limit"), adminChat);
        await walk.SendAsync(walk.Buttons(adminChat).First(caption => caption.Contains(walk.Site.Name, StringComparison.Ordinal)), adminChat);
        await walk.SendAsync("50 000 грн", adminChat);
        Assert.Contains(walk.Messages(adminChat), message => message.Contains(walk.Text("materials.limit.done", walk.Site.Name, Formats.Money(5_000_000, Languages.Default)), StringComparison.Ordinal));

        // A request of the foreman's — on two objects now, so the picker asks — approved by the office, for the two
        // operations that need one.
        await walk.SendAsync(walk.Text(MaterialsTexts.Menu), foremanChat);
        await walk.SendAsync(walk.Buttons(foremanChat).First(caption => caption.Contains(walk.Site.Name, StringComparison.Ordinal)), foremanChat);
        await walk.SendAsync(walk.Text("materials.action.new"), foremanChat);
        await walk.FormAsync(new { sheet = "", off = "цемент М500 20 мішок" }, "mt_request_pick", foremanChat);
        await walk.SendAsync(walk.Text("confirm.yes"), foremanChat);
        await walk.DrainAsync();
        Approval waiting = Assert.Single(await approvals.PendingForRoleAsync(RoleCodes.Office));
        Assert.True((await approvals.DecideAsync(waiting.Id, new ApprovalDecision(ItemVerdicts.Approve), walk.Office.Id)).IsSuccess);
        Request request = (await requests.FindAsync(waiting.SubjectId))!;

        // 🚚 Поставка вручну: the line, the quantity, the price, the paper, the day — posted and counted.
        await MenuAsync();
        await walk.SendAsync(walk.Text("materials.op.manual_delivery"), adminChat);
        await walk.SendAsync(walk.Buttons(adminChat).First(caption => caption.Contains(walk.Site.Name, StringComparison.Ordinal)), adminChat);
        await walk.SendAsync(walk.Buttons(adminChat).First(caption => caption.Contains("Цемент", StringComparison.Ordinal)), adminChat);
        await walk.SendAsync("12", adminChat);
        await walk.SendAsync("152,50", adminChat);
        await walk.SendAsync("Будпостач, РН-1", adminChat);
        await walk.SendAsync(walk.Text("materials.manual.date.today", Formats.Day(today)), adminChat);
        await walk.DrainAsync();
        Assert.Equal(1, await walk.CountAsync("SELECT count(*) FROM materials.deliveries WHERE status = 'posted' AND source = 'office_manual'"));
        Assert.Equal(12m, (decimal)(await walk.ScalarAsync($"SELECT qty_delivered FROM materials.v_request_items WHERE id = {request.Items[0].Id.ToString(CultureInfo.InvariantCulture)}"))!);

        // 🔒 Закрити заявку: the request, the reason, 🔒 — done, the shortfall on the record.
        await MenuAsync();
        await walk.SendAsync(walk.Text("materials.op.close_request"), adminChat);
        await walk.SendAsync(walk.Buttons(adminChat).First(caption => caption.Contains(walk.Site.Name, StringComparison.Ordinal)), adminChat);
        await walk.SendAsync(Assert.Single(walk.Buttons(adminChat), caption => caption.StartsWith(request.PublicId, StringComparison.Ordinal)), adminChat);
        await walk.SendAsync("решту не потрібно", adminChat);
        Assert.Contains(walk.Text("materials.close.confirm", request.PublicId), walk.Last(adminChat), StringComparison.Ordinal);
        await walk.SendAsync(walk.Text("materials.close.btn"), adminChat);
        Assert.Equal(RequestStatuses.Done, (await requests.FindAsync(request.Id))!.Status);

        // 📈 Звіти: the engine's wizard lists the modules' reports for the administrator.
        await MenuAsync();
        await walk.SendAsync(walk.Text("report.menu"), adminChat);
        Assert.Contains(walk.Text("staffing.report.by_day"), walk.Buttons(adminChat));

        // 📊 Звіти from the panel is the chat flow: the object, and the workbook as a file in the chat.
        await MenuAsync();
        await walk.SendAsync(walk.Text("materials.op.report"), adminChat);
        await walk.SendAsync(walk.Buttons(adminChat).First(caption => caption.Contains(walk.Site.Name, StringComparison.Ordinal)), adminChat);
        SentDocument sent = Assert.Single(walk.Documents(adminChat));
        Assert.EndsWith(".xlsx", sent.Document.FileName, StringComparison.Ordinal);
        Assert.Empty(walk.Telegram.Invalid);
    }

    /// <summary>A stranger is asked for a contact and nothing else; the Mini App's home shows each role its own pages.</summary>
    [DatabaseFact]
    public async Task AStrangerIsAskedForAContactAndEachRoleSeesItsPagesAsync()
    {
        await using Stack walk = await Stack.StartAsync(nameof(AStrangerIsAskedForAContactAndEachRoleSeesItsPagesAsync));
        const long stranger = 999_001;

        await walk.SendAsync("/start", stranger);
        Assert.Contains(walk.Text("onboarding.contact.what"), walk.Last(stranger), StringComparison.Ordinal);
        Assert.DoesNotContain(walk.Text(MaterialsTexts.Menu), walk.Buttons(stranger));
        await walk.SendAsync(walk.Text(MaterialsTexts.Menu), stranger);
        Assert.Null(await walk.DraftAsync(stranger));

        // The foreman: his requests; no admin list, and an empty list of reports. The estimator: the reports. The
        // administrator: the panel's lists.
        MiniAppPage foreman = await walk.PageAsync(MiniAppRoutes.Home, Stack.ForemanAccount);
        Assert.Contains(foreman.Links, link => link.Route == MiniAppRoutes.Requests);
        Assert.DoesNotContain(foreman.Links, link => link.Route.StartsWith("admin/", StringComparison.Ordinal));
        MiniAppPage foremansReports = await walk.PageAsync(MiniAppRoutes.ReportsList, Stack.ForemanAccount);
        Assert.Equal(walk.Text("app.reports.nothing"), foremansReports.Empty);

        MiniAppPage office = await walk.PageAsync(MiniAppRoutes.Home, Stack.OfficeAccount);
        Assert.Contains(office.Links, link => link.Route == MiniAppRoutes.ReportsList);
        MiniAppPage officesReports = await walk.PageAsync(MiniAppRoutes.ReportsList, Stack.OfficeAccount);
        Assert.Contains(officesReports.Links, link => link.Route == "materials/report");

        MiniAppPage admin = await walk.PageAsync(MiniAppRoutes.Home, Stack.AdminAccount);
        Assert.Contains(admin.Links, link => link.Route == "admin/people");
        Assert.Contains(admin.Links, link => link.Route == "admin/objects");
        Assert.DoesNotContain(admin.Links, link => link.Route == MiniAppRoutes.Report);
    }
}
