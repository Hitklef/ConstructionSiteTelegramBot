using IBK.Bots.Admin.Infrastructure;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Modules;
using IBK.Bots.Expenses.Infrastructure;
using IBK.Bots.Materials.Infrastructure;
using IBK.Bots.Office.Infrastructure;
using IBK.Bots.Staffing.Infrastructure;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// Who sees which menu (owner, 2026-10-15): a foreman sees every foreman module unless an access switch says
/// otherwise; the estimator sees «📥 Перевірка» and nothing else; the administrator sees «⚙️ Адмін» alone while
/// that is their one role, and the other roles' menus only once those roles are theirs — the panel is not to be
/// overloaded. And a switch on an object narrows the foremen of that object, never the administrator, who reaches
/// every module for every object.
/// </summary>
public sealed class MenusByRoleTests
{
    [DatabaseFact]
    public async Task EachRoleSeesItsOwnMenuAndNothingElseAsync()
    {
        await using Stack walk = await Stack.StartAsync(nameof(EachRoleSeesItsOwnMenuAndNothingElseAsync));
        string[] foremen = [walk.Text(ExpensesTexts.Menu), walk.Text(StaffingTexts.Menu), walk.Text(MaterialsTexts.Menu)];

        // The foreman: the three modules and the help; no panel, no queue.
        await walk.SendAsync("/start", Stack.ForemanAccount);
        Assert.Equal([.. foremen, walk.Text("menu.help")], walk.Buttons(Stack.ForemanAccount));

        // The estimator: the queue and the help, nothing of the foreman's.
        await walk.SendAsync("/start", Stack.OfficeAccount);
        Assert.Equal([walk.Text(OfficeTexts.Menu), walk.Text("menu.help")], walk.Buttons(Stack.OfficeAccount));

        // The administrator with that one role: the panel and the help.
        await walk.SendAsync("/start", Stack.AdminAccount);
        Assert.Equal([walk.Text(AdminTexts.Menu), walk.Text("menu.help")], walk.Buttons(Stack.AdminAccount));

        // Given the foreman's role: the foreman's modules in front of the panel, still no queue.
        Assert.True((await walk.Platform.Users.SetRolesAsync(walk.Admin.Id, [RoleCodes.Admin, RoleCodes.Foreman], actorUserId: null)).IsSuccess);
        await walk.Platform.ReloadAsync();
        await walk.SendAsync("/start", Stack.AdminAccount);
        Assert.Equal([.. foremen, walk.Text(AdminTexts.Menu), walk.Text("menu.help")], walk.Buttons(Stack.AdminAccount));

        // Given the estimator's role as well: the queue joins, between the modules and the panel.
        Assert.True((await walk.Platform.Users.SetRolesAsync(walk.Admin.Id, [RoleCodes.Admin, RoleCodes.Foreman, RoleCodes.Office], actorUserId: null)).IsSuccess);
        await walk.Platform.ReloadAsync();
        await walk.SendAsync("/start", Stack.AdminAccount);
        Assert.Equal([.. foremen, walk.Text(OfficeTexts.Menu), walk.Text(AdminTexts.Menu), walk.Text("menu.help")], walk.Buttons(Stack.AdminAccount));

        // The estimator's role alone on the administrator's account: the queue and the panel, no modules.
        Assert.True((await walk.Platform.Users.SetRolesAsync(walk.Admin.Id, [RoleCodes.Admin, RoleCodes.Office], actorUserId: null)).IsSuccess);
        await walk.Platform.ReloadAsync();
        await walk.SendAsync("/start", Stack.AdminAccount);
        Assert.Equal([walk.Text(OfficeTexts.Menu), walk.Text(AdminTexts.Menu), walk.Text("menu.help")], walk.Buttons(Stack.AdminAccount));
    }

    [DatabaseFact]
    public async Task AnObjectSwitchNarrowsTheForemenOfTheObjectAndNeverTheAdministratorAsync()
    {
        await using Stack walk = await Stack.StartAsync(nameof(AnObjectSwitchNarrowsTheForemenOfTheObjectAndNeverTheAdministratorAsync));
        string key = MainMenuComposer.AccessSetting(ModuleCodes.Staffing);
        Assert.True((await walk.Platform.Users.SetRolesAsync(walk.Admin.Id, [RoleCodes.Admin, RoleCodes.Foreman], actorUserId: null)).IsSuccess);

        // Staffing switched off on the one site: the foreman of that site loses the module.
        Assert.True((await walk.Platform.SettingsAdministration.SetOverrideAsync(key, SettingScopes.ObjectScope, walk.Site.Id, "false", actorUserId: null)).IsSuccess);
        await walk.Platform.ReloadAsync();
        await walk.SendAsync("/start", Stack.ForemanAccount);
        Assert.DoesNotContain(walk.Text(StaffingTexts.Menu), walk.Buttons(Stack.ForemanAccount));

        // The administrator, a foreman on that same site and nowhere else, keeps the module — and the site itself:
        // one object, so the picker fills it in and the flow is on the site the switch is about.
        await walk.SendAsync("/start", Stack.AdminAccount);
        Assert.Contains(walk.Text(StaffingTexts.Menu), walk.Buttons(Stack.AdminAccount));
        await walk.SendAsync(walk.Text(StaffingTexts.Menu), Stack.AdminAccount);
        DraftState draft = Assert.IsType<DraftState>(await walk.DraftAsync(Stack.AdminAccount));
        Assert.Equal((ModuleCodes.Staffing, (long?)walk.Site.Id), (draft.ModuleCode, draft.Draft.ObjectId));
        await walk.SendAsync(walk.Text(ScreenRenderer.MenuKey), Stack.AdminAccount);

        // With every object: the same, on a second site switched off too.
        ObjectInfo other = (await walk.Platform.Objects.CreateAsync(new NewObject("VOL", "Волошка"), actorUserId: null)).Value;
        Assert.True((await walk.Platform.SettingsAdministration.SetOverrideAsync(key, SettingScopes.ObjectScope, other.Id, "false", actorUserId: null)).IsSuccess);
        Assert.True((await walk.Platform.Users.SetAllObjectsAsync(walk.Admin.Id, true, actorUserId: null)).IsSuccess);
        await walk.Platform.ReloadAsync();
        await walk.SendAsync("/start", Stack.AdminAccount);
        Assert.Contains(walk.Text(StaffingTexts.Menu), walk.Buttons(Stack.AdminAccount));
        await walk.SendAsync(walk.Text(StaffingTexts.Menu), Stack.AdminAccount);
        Assert.Contains(walk.Buttons(Stack.AdminAccount), caption => caption.Contains(other.Name, StringComparison.Ordinal));
        Assert.Contains(walk.Buttons(Stack.AdminAccount), caption => caption.Contains(walk.Site.Name, StringComparison.Ordinal));
        await walk.SendAsync(walk.Text(ScreenRenderer.MenuKey), Stack.AdminAccount);

        // The global switch is another matter: off for everyone is off for the administrator too.
        Assert.True((await walk.Platform.SettingsAdministration.SetGlobalAsync(key, "false", actorUserId: null)).IsSuccess);
        await walk.Platform.ReloadAsync();
        await walk.SendAsync("/start", Stack.AdminAccount);
        Assert.DoesNotContain(walk.Text(StaffingTexts.Menu), walk.Buttons(Stack.AdminAccount));
    }
}
