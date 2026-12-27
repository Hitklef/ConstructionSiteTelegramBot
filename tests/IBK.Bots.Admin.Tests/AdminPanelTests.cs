using System.Globalization;
using IBK.Bots.Admin.Infrastructure;
using IBK.Bots.Admin.Infrastructure.Callbacks;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Data.Logging;
using IBK.Bots.Core.Jobs;
using IBK.Bots.Core.Modules;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Admin.Tests;

/// <summary>
/// The panel as an administrator uses it (plan/18 §7). Every test here goes through the real engine and the real
/// administration services, because the module's whole job is to put those in front of somebody — a test that
/// called the service directly would be testing part 05 again.
/// </summary>
public sealed class AdminPanelTests
{
    /// <summary>⚙️ is on the menu for an administrator, with its eight sections and the reports engine beside them.</summary>
    [DatabaseFact]
    public async Task TheAdministratorSeesThePanelAndItsSectionsAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(TheAdministratorSeesThePanelAndItsSectionsAsync));

        await harness.SendAsync("/start");
        Assert.Contains(harness.Text(AdminTexts.Menu), harness.Buttons);

        await harness.OpenAsync();
        Assert.Contains(harness.Text("admin.menu.objects"), harness.Buttons);
        Assert.Contains(harness.Text("admin.menu.people"), harness.Buttons);
        Assert.Contains(harness.Text("admin.menu.access"), harness.Buttons);
        Assert.Contains(harness.Text("admin.menu.rules"), harness.Buttons);
        Assert.Contains(harness.Text("admin.menu.logs"), harness.Buttons);
        Assert.Contains(harness.Text("admin.menu.status"), harness.Buttons);
        Assert.Contains(harness.Text("admin.menu.settings"), harness.Buttons);

        // Another module's operation is here without this module knowing that module exists: it is found through the
        // registry (plan/18 §4, the same arrangement part 17 uses). In the running binary this is 📊 Звіти.
        Assert.Contains(harness.Text(AdminHarness.BorrowedOperation.Caption), harness.Buttons);
    }

    /// <summary>plan/18 §7: a foreman does not see the panel, and pressing its buttons does nothing.</summary>
    [DatabaseFact]
    public async Task AForemanNeverSeesThePanelOrItsButtonsAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(AForemanNeverSeesThePanelOrItsButtonsAsync));

        await harness.SendAsAsync("/start", AdminHarness.ForemanAccount);
        IReadOnlyList<string> foremanMenu =
        [
            .. harness.Telegram.Sent
                .Last(static message => message.ChatId == AdminHarness.ForemanAccount)
                .Message.ReplyKeyboard!.Rows.SelectMany(static row => row),
        ];
        Assert.DoesNotContain(harness.Text(AdminTexts.Menu), foremanMenu);

        // And a forged press of a panel button changes nothing and says so.
        int before = harness.MessagesTo(AdminHarness.ForemanAccount).Count;
        string? toast = await harness.TapAsAsync(AdminCallbacks.Reset(harness.Admin.Id), AdminHarness.ForemanAccount);
        Assert.Equal(harness.Platform.Texts.Resolve("callback.expired", harness.Foreman.Language), toast);
        Assert.Equal(before, harness.MessagesTo(AdminHarness.ForemanAccount).Count);
    }

    /// <summary>
    /// Owner's request 2026-09-28, done the 2026-10-06 way: the administrator uses the bot as a foreman and as the
    /// estimator too. His own card is changed through the form — «✏️ Редагувати» on the bottom keyboard opens the Mini
    /// App page for him, what it sends back is shown once more, and ✅ writes the roles and «🌐 Усі об'єкти» — and the
    /// platform then has him in all three roles, and a foreman's object picker offers every site, the one never
    /// assigned to him included. His own admin role cannot be dropped.
    /// </summary>
    [DatabaseFact]
    public async Task TheAdministratorTakesTheOtherRolesAndEveryObjectAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(TheAdministratorTakesTheOtherRolesAndEveryObjectAsync));
        string self = harness.Admin.Id.ToString(CultureInfo.InvariantCulture);
        ObjectInfo second = (await harness.Platform.Objects.CreateAsync(new NewObject("VOL", "Волошка"), actorUserId: null)).Value!;
        await harness.ReloadAsync();

        await harness.OpenAsync();
        await harness.SendAsync(harness.Text("admin.menu.me"));
        Assert.Contains(harness.Text("admin.people.card.self"), harness.Last, StringComparison.Ordinal);

        // The bottom keyboard: the form button, pointing at the page for this very person.
        Assert.Contains(harness.Text("admin.people.edit"), harness.Buttons);
        Assert.Equal($"https://bot.test/app/admin/person?user={harness.Admin.Id}", harness.WebAppOf(harness.Text("admin.people.edit")));

        // The form answers without his admin role: refused by the service, nothing written.
        await harness.SendFormAsync("person", new { name = harness.Admin.FullName, phone = harness.Admin.Phone, roles = new[] { RoleCodes.Foreman }, all = false, objects = Array.Empty<string>(), lang = "uk", user = self });
        await harness.PressAsync(harness.Text("admin.people.edit.save"));
        Assert.Contains(harness.Text("admin.error.users.cannot_drop_own_admin"), harness.Last, StringComparison.Ordinal);
        await harness.ReloadAsync();
        Assert.Equal([RoleCodes.Admin], harness.Admin.Roles);

        // The form again, from the screen that shows the refused values: all three roles and «усі».
        await harness.SendFormAsync("person", new { name = harness.Admin.FullName, phone = harness.Admin.Phone, roles = new[] { RoleCodes.Admin, RoleCodes.Office, RoleCodes.Foreman }, all = true, objects = Array.Empty<string>(), lang = "uk", user = self });
        Assert.Contains(harness.Text("admin.people.card.all_objects"), harness.Last, StringComparison.Ordinal);
        await harness.PressAsync(harness.Text("admin.people.edit.save"));
        await harness.ReloadAsync();
        Assert.Equal([RoleCodes.Foreman, RoleCodes.Office, RoleCodes.Admin], harness.Admin.Roles);
        Assert.True(harness.Admin.AllObjects);
        Assert.Contains(harness.Text("admin.people.saved"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.card.all_objects"), harness.Last, StringComparison.Ordinal);

        // As a foreman now: the picker has both sites, although only Соняшник was ever assigned.
        await harness.PressAsync(harness.Text(ScreenRenderer.MenuKey));
        await harness.SendAsync(harness.Platform.Texts.Resolve("staffing.menu", harness.Admin.Language));
        Assert.Contains(harness.Site.Name, harness.Buttons);
        Assert.Contains(second.Name, harness.Buttons);
        Assert.Empty(harness.Telegram.Invalid);
    }

    /// <summary>
    /// Owner's request 2026-09-28: the administrator sets up everything on his own card except the two things that would
    /// lock him out. «👤 Мій профіль» opens it straight from the panel; the name, the number — he stays bound, because the
    /// bot knows him by his account — and the language come back from the form together, and a language chosen there
    /// is the one the card it returns to is already written in, bottom keyboard included. ◀️ from it is the panel.
    /// </summary>
    [DatabaseFact]
    public async Task TheAdministratorSetsUpTheirOwnCardFromMyProfileAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(TheAdministratorSetsUpTheirOwnCardFromMyProfileAsync));
        string self = harness.Admin.Id.ToString(CultureInfo.InvariantCulture);

        await harness.OpenAsync();
        Assert.Contains(harness.Text("admin.menu.me"), harness.Buttons);
        await harness.SendAsync(harness.Text("admin.menu.me"));
        Assert.Contains(harness.Admin.FullName, harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.card.self"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.card.language", "🇺🇦 " + harness.Text("lang.uk")), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.edit"), harness.Buttons);

        // A number that is not one is refused before anything is shown; the form is to be sent again.
        await harness.SendFormAsync("person", new { name = "Марія Власниця", phone = "не номер", roles = new[] { RoleCodes.Admin }, all = false, objects = Array.Empty<string>(), lang = "en", user = self });
        Assert.Contains(harness.Text("admin.people.phone.hint"), harness.Last, StringComparison.Ordinal);

        // The name, the number — a new SIM — and the language, in one answer; checked on the screen, then written.
        await harness.SendFormAsync("person", new { name = "Марія Власниця", phone = "093 999 88 77", roles = new[] { RoleCodes.Admin }, all = false, objects = new[] { harness.Site.Id.ToString(CultureInfo.InvariantCulture) }, lang = "en", user = self });
        Assert.Contains(harness.Text("admin.people.form.name", "Марія Власниця"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.form.phone", "+380939998877"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.card.language", "🇬🇧 English"), harness.Last, StringComparison.Ordinal);
        await harness.ReloadAsync();
        Assert.Equal("Марія Адмін", harness.Admin.FullName);

        await harness.PressAsync(harness.Text("admin.people.edit.save"));
        await harness.ReloadAsync();
        Assert.Equal(("Марія Власниця", "+380939998877", (long?)AdminHarness.Account, Languages.English), (harness.Admin.FullName, harness.Admin.Phone, harness.Admin.TelegramUserId, harness.Admin.Language));

        // What comes back is in English — the «✅», the card and the bottom keyboard.
        Assert.Contains(harness.Text("admin.people.saved"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.card.phone", "+380939998877"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.card.language", "🇬🇧 English"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.edit"), harness.Buttons);
        Assert.Contains(harness.Text(ScreenRenderer.BackKey), harness.Buttons);

        // ◀️: the panel he came from, in English too.
        await harness.PressAsync(harness.Text(ScreenRenderer.BackKey));
        Assert.Contains(harness.Text("admin.menu.what"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.menu.me"), harness.Buttons);

        // Three changes of his own, each written down as his: the name, the number, the language.
        Assert.Equal(3, await harness.CountAsync(
            $"SELECT count(*) FROM core.audit_log WHERE action = 'users.update' AND entity_id = '{harness.Admin.Id}' AND actor_user_id = {harness.Admin.Id}"));
        Assert.Empty(harness.Telegram.Invalid);
    }

    /// <summary>
    /// An object is made through the form (owner, 2026-10-06): ➕ shows one button that opens it, the answer comes back
    /// as the card — the code made from the name, the request numbers it gives, who works on it — with ✅ Створити
    /// under it and «✏️ Редагувати» on the bottom keyboard, and the object exists only after ✅. The first screen puts
    /// the form button and ◀️ Назад · 🏠 Меню on the bottom keyboard; the card is the last message.
    /// </summary>
    [DatabaseFact]
    public async Task AnObjectIsCreatedFromTheFormAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(AnObjectIsCreatedFromTheFormAsync));

        await harness.SectionAsync("admin.menu.objects");
        Assert.Equal([harness.Text("admin.objects.all"), harness.Text("admin.objects.new"), harness.Text(ScreenRenderer.BackKey), harness.Text(ScreenRenderer.MenuKey)], harness.Buttons);
        Assert.Equal("https://bot.test/app/admin/objects", harness.WebAppOf(harness.Text("admin.objects.all")));
        await harness.SendAsync(harness.Text("admin.objects.new"));
        Assert.Contains(harness.Text("admin.objects.form.ask"), harness.Last, StringComparison.Ordinal);
        Assert.Equal([harness.Text("admin.objects.form.open"), harness.Text(ScreenRenderer.BackKey), harness.Text(ScreenRenderer.MenuKey)], harness.Buttons);
        Assert.Equal("https://bot.test/app/admin/object", harness.WebAppOf(harness.Text("admin.objects.form.open")));

        // A typed name is not taken any more: the screen says which buttons to press.
        await harness.SendAsync("Вишневий");
        Assert.Null(harness.Platform.ObjectDirectory.FindByName("Вишневий"));

        await harness.SendFormAsync("object", new { name = "Вишневий", code = "", foremen = new[] { harness.Foreman.Id.ToString(CultureInfo.InvariantCulture) } });
        Assert.Contains(harness.Text("admin.objects.form.form_filled"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.objects.form.code.auto", "VYS"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.objects.form.numbers", "VYS-00001"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.objects.form.foremen", harness.Foreman.FullName), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.objects.form.create"), harness.InlineCaptions);
        Assert.Contains(harness.Text("admin.objects.edit"), harness.Buttons);

        // Two messages: the bottom keyboard on the breadcrumb line, then the card with its buttons — the last one.
        SentMessage carrier = harness.Telegram.Sent[^2];
        Assert.NotNull(carrier.Message.ReplyKeyboard);
        Assert.Null(carrier.Message.InlineKeyboard);
        Assert.Null(harness.Telegram.Sent[^1].Message.ReplyKeyboard);

        await harness.PressAsync(harness.Text("admin.objects.form.create"));
        await harness.ReloadAsync();

        ObjectInfo? made = harness.Platform.ObjectDirectory.FindByCode("VYS");
        Assert.NotNull(made);
        Assert.Equal("Вишневий", made.Name);
        Assert.True(made.IsActive);
        Assert.Contains(made.Id, harness.Platform.UserDirectory.FindById(harness.Foreman.Id)!.ObjectIds);
        Assert.Contains(harness.Text("admin.objects.created"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.objects.card.foremen", harness.Foreman.FullName), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.objects.edit"), harness.Buttons);
        Assert.Empty(harness.Telegram.Invalid);
    }

    /// <summary>
    /// A name the directory has — in other letters, with other spaces, archived or not — is refused when the form
    /// comes back, with the object that has it, and nothing is shown to create. A name whose code is taken gets the
    /// next free one.
    /// </summary>
    [DatabaseFact]
    public async Task ATakenNameIsRefusedWhenTheFormComesBackAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(ATakenNameIsRefusedWhenTheFormComesBackAsync));

        await harness.SectionAsync("admin.menu.objects");
        await harness.SendAsync(harness.Text("admin.objects.new"));
        await harness.SendFormAsync("object", new { name = "  соняшник ", code = "", foremen = Array.Empty<string>() });
        Assert.Contains(harness.Text("admin.objects.form.name_taken", harness.Site.Name, harness.Site.Code), harness.Last, StringComparison.Ordinal);
        Assert.DoesNotContain(harness.Text("admin.objects.form.create"), harness.InlineCaptions);

        await harness.SendFormAsync("object", new { name = "Соняшник 2", code = "", foremen = Array.Empty<string>() });
        Assert.Contains(harness.Text("admin.objects.form.code.auto", "SON-2"), harness.Last, StringComparison.Ordinal);
        await harness.PressAsync(harness.Text("admin.objects.form.create"));

        Assert.Equal("Соняшник 2", harness.Platform.ObjectDirectory.FindByCode("SON-2")!.Name);
        Assert.Equal(2L, await harness.CountAsync("SELECT count(*) FROM core.objects"));
    }

    /// <summary>A code typed in the form is checked like the column checks it, and nobody else's is accepted.</summary>
    [DatabaseFact]
    public async Task ACodeTypedInTheFormIsCheckedAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(ACodeTypedInTheFormIsCheckedAsync));

        await harness.SectionAsync("admin.menu.objects");
        await harness.SendAsync(harness.Text("admin.objects.new"));

        await harness.SendFormAsync("object", new { name = "Липки", code = "son", foremen = Array.Empty<string>() });
        Assert.Contains(harness.Text("admin.objects.form.code_taken", "SON", harness.Site.Name), harness.Last, StringComparison.Ordinal);
        await harness.SendFormAsync("object", new { name = "Липки", code = "липки", foremen = Array.Empty<string>() });
        Assert.Contains(harness.Text("admin.objects.new.code.hint"), harness.Last, StringComparison.Ordinal);
        await harness.SendFormAsync("object", new { name = "ЖК Липки", code = "lpk-1", foremen = Array.Empty<string>() });
        Assert.Contains(harness.Text("admin.objects.form.code", "LPK-1"), harness.Last, StringComparison.Ordinal);
        await harness.PressAsync(harness.Text("admin.objects.form.create"));

        Assert.Equal("ЖК Липки", harness.Platform.ObjectDirectory.FindByCode("LPK-1")!.Name);
    }

    /// <summary>
    /// A card is sent again after every answer of the form, so the chat keeps older copies with their buttons. A
    /// press on one of those is answered with the toast for an expired button and changes nothing: it would
    /// otherwise act on whatever screen is on the phone now.
    /// </summary>
    [DatabaseFact]
    public async Task AButtonUnderAnOlderCopyOfTheFormDoesNothingAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(AButtonUnderAnOlderCopyOfTheFormDoesNothingAsync));

        await harness.SectionAsync("admin.menu.objects");
        await harness.SendAsync(harness.Text("admin.objects.new"));
        await harness.SendFormAsync("object", new { name = "Вишневий", code = "", foremen = Array.Empty<string>() });
        int older = harness.ScreenMessageId!.Value;
        string create = harness.Inline.First(button => button.Caption == harness.Text("admin.objects.form.create")).CallbackData;

        // The form's next answer is a new copy, further down the chat.
        await harness.SendFormAsync("object", new { name = "Вишневий сад", code = "", foremen = Array.Empty<string>() });
        Assert.NotEqual(older, harness.ScreenMessageId);

        string? toast = await harness.TapAsAsync(create, AdminHarness.Account, older);
        Assert.Equal(harness.Text("callback.expired"), toast);
        Assert.Null(harness.Platform.ObjectDirectory.FindByName("Вишневий"));
        Assert.Null(harness.Platform.ObjectDirectory.FindByName("Вишневий сад"));

        // The copy on screen still works.
        await harness.PressAsync(harness.Text("admin.objects.form.create"));
        Assert.NotNull(harness.Platform.ObjectDirectory.FindByName("Вишневий сад"));
    }

    /// <summary>
    /// plan/18 §7: a person is created with a phone, invited, and the invitation is spent by the binding — not by
    /// somebody opening the link. The administrator is told when it is accepted.
    /// </summary>
    [DatabaseFact]
    public async Task AnInvitationIsSpentByTheBindingAndTheIssuerIsToldAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(AnInvitationIsSpentByTheBindingAndTheIssuerIsToldAsync));

        Result<Invite> issued = await harness.Service.InviteAsync(harness.Newcomer.Id, harness.Admin.Id, CancellationToken.None);
        Assert.True(issued.IsSuccess);

        Invite invite = issued.Value!;
        Assert.StartsWith(Invite.PayloadPrefix, invite.Payload, StringComparison.Ordinal);
        Assert.NotNull(await harness.Invites.OutstandingAsync(harness.Newcomer.Id));

        // Opening the link is not joining: the code still resolves afterwards, because a person who taps a link and
        // then puts the phone down has not used anything up.
        const long newcomerAccount = 777001;
        await harness.StartWithAsync(invite.Payload, newcomerAccount);
        Assert.NotNull(await harness.Invites.FindAsync(invite.Code));
        Assert.Null(harness.Platform.UserDirectory.FindByTelegramUserId(newcomerAccount));

        // Sharing the contact is joining: that spends it, and the administrator who issued it is told.
        await harness.ShareContactAsync(harness.Newcomer.Phone!, newcomerAccount);
        await harness.ReloadAsync();

        Assert.NotNull(harness.Platform.UserDirectory.FindByTelegramUserId(newcomerAccount));
        Assert.Null(await harness.Invites.OutstandingAsync(harness.Newcomer.Id));
        Assert.Null(await harness.Invites.FindAsync(invite.Code));

        // The notice goes through the outbox like every other message the platform sends, so it takes a pass of the
        // worker to arrive — which is the point: telling the issuer is not allowed to hold up the person joining.
        await harness.Platform.Worker.RunPassAsync(CancellationToken.None);
        Assert.True(harness.Said(harness.Text("invite.accepted", harness.Newcomer.FullName)));
    }

    /// <summary>An invitation for somebody who has already started the bot is refused, and says why.</summary>
    [DatabaseFact]
    public async Task InvitingSomebodyAlreadyBoundIsRefusedAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(InvitingSomebodyAlreadyBoundIsRefusedAsync));

        Result<Invite> refused = await harness.Service.InviteAsync(harness.Foreman.Id, harness.Admin.Id, CancellationToken.None);

        Assert.False(refused.IsSuccess);
        Assert.Equal(InviteErrors.AlreadyBound, refused.Error!.Code);
    }

    /// <summary>Re-issuing kills the previous link: two live invitations to one row is one more than anybody wants.</summary>
    [DatabaseFact]
    public async Task ReissuingAnInvitationRetiresTheOldOneAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(ReissuingAnInvitationRetiresTheOldOneAsync));

        Invite first = (await harness.Service.InviteAsync(harness.Newcomer.Id, harness.Admin.Id, CancellationToken.None)).Value!;
        Invite second = (await harness.Service.InviteAsync(harness.Newcomer.Id, harness.Admin.Id, CancellationToken.None)).Value!;

        Assert.NotEqual(first.Code, second.Code);
        Assert.Null(await harness.Invites.FindAsync(first.Code));
        Assert.NotNull(await harness.Invites.FindAsync(second.Code));
    }

    /// <summary>
    /// plan/18 §7, the access matrix. A module switched off for an object disappears from that object's pickers;
    /// switching it on for one foreman brings it back for them, because a person's own setting wins.
    /// </summary>
    [DatabaseFact]
    public async Task AForemansOwnAccessBeatsTheObjectsAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(AForemansOwnAccessBeatsTheObjectsAsync));

        string key = MainMenuComposer.AccessSetting(ModuleCodes.Staffing);

        // Off for the site: the foreman loses the module.
        Assert.True(await AllowedAsync(harness, key));
        await harness.Service.SetAccessAsync(
            ModuleCodes.Staffing, SettingScopes.ObjectScope, harness.Site.Id, allowed: false, harness.Admin.Id, CancellationToken.None);
        await harness.ReloadAsync();
        Assert.False(harness.Settings.Resolve<bool>(key, harness.Foreman.Id, harness.Site.Id));

        // On for this foreman: theirs wins over the site's.
        await harness.Service.SetAccessAsync(
            ModuleCodes.Staffing, SettingScopes.UserScope, harness.Foreman.Id, allowed: true, harness.Admin.Id, CancellationToken.None);
        await harness.ReloadAsync();
        Assert.True(harness.Settings.Resolve<bool>(key, harness.Foreman.Id, harness.Site.Id));

        // Cleared: back to whatever the site says, which is still off.
        await harness.Service.SetAccessAsync(
            ModuleCodes.Staffing, SettingScopes.UserScope, harness.Foreman.Id, allowed: null, harness.Admin.Id, CancellationToken.None);
        await harness.ReloadAsync();
        Assert.False(harness.Settings.Resolve<bool>(key, harness.Foreman.Id, harness.Site.Id));
    }

    /// <summary>
    /// 🔐 Доступи through the form (2026-10-06): the section's one button is the Mini App's list of modules, a row
    /// opens the module's form, and what it sends back — the global switch and the four lists — is the check screen;
    /// ✅ writes only what differs, as overrides, and lands on the module's card, whose «✏️ Редагувати» opens the
    /// same form again. A module that has no switch, or an object in both the on and the off list, is a form that
    /// misbehaved and is refused; a row ticked nowhere clears its override.
    /// </summary>
    [DatabaseFact]
    public async Task AccessIsSwitchedOffForAnObjectFromTheFormAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(AccessIsSwitchedOffForAnObjectFromTheFormAsync));
        string key = MainMenuComposer.AccessSetting(ModuleCodes.Staffing);
        string site = harness.Site.Id.ToString(CultureInfo.InvariantCulture);

        await harness.SectionAsync("admin.menu.access");
        Assert.Equal([harness.Text("admin.access.all"), harness.Text(ScreenRenderer.BackKey), harness.Text(ScreenRenderer.MenuKey)], harness.Buttons);
        Assert.Equal("https://bot.test/app/admin/access", harness.WebAppOf(harness.Text("admin.access.all")));

        await harness.SendFormAsync("access", new { module = ModuleCodes.Admin, global = true, objects_on = Array.Empty<string>(), objects_off = Array.Empty<string>(), people_on = Array.Empty<string>(), people_off = Array.Empty<string>() });
        Assert.Contains(harness.Text("admin.form.unreadable"), harness.Last, StringComparison.Ordinal);
        await harness.SendFormAsync("access", new { module = ModuleCodes.Staffing, global = true, objects_on = new[] { site }, objects_off = new[] { site }, people_on = Array.Empty<string>(), people_off = Array.Empty<string>() });
        Assert.Contains(harness.Text("admin.form.unreadable"), harness.Last, StringComparison.Ordinal);

        // Off on this site: shown, then written as one override; the foreman's menu shows it on his next message.
        await harness.SendFormAsync("access", new { module = ModuleCodes.Staffing, global = true, objects_on = Array.Empty<string>(), objects_off = new[] { site }, people_on = Array.Empty<string>(), people_off = Array.Empty<string>() });
        Assert.Contains(harness.Text("admin.access.edit.what", harness.Text(ModuleCodes.NameKey(ModuleCodes.Staffing))), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.access.card.objects_off", harness.Site.Name), harness.Last, StringComparison.Ordinal);
        Assert.True(harness.Settings.Resolve<bool>(key, harness.Foreman.Id, harness.Site.Id));
        await harness.PressAsync(harness.Text("admin.people.edit.save"));
        Assert.Contains(harness.Text("admin.access.saved"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.access.card.objects_off", harness.Site.Name), harness.Last, StringComparison.Ordinal);
        Assert.Equal("https://bot.test/app/admin/module?module=staffing", harness.WebAppOf(harness.Text("admin.access.edit")));
        Assert.False(harness.Settings.Resolve<bool>(key, harness.Foreman.Id, harness.Site.Id));

        await harness.SendAsAsync("/start", AdminHarness.ForemanAccount);
        Assert.DoesNotContain(harness.Platform.Texts.Resolve("staffing.menu", harness.Foreman.Language), ForemanMenu(harness));

        // Ticked nowhere: the override is gone and the global switch decides again.
        await harness.SendFormAsync("access", new { module = ModuleCodes.Staffing, global = true, objects_on = Array.Empty<string>(), objects_off = Array.Empty<string>(), people_on = Array.Empty<string>(), people_off = Array.Empty<string>() });
        await harness.PressAsync(harness.Text("admin.people.edit.save"));
        Assert.True(harness.Settings.Resolve<bool>(key, harness.Foreman.Id, harness.Site.Id));
        Assert.Contains(harness.Text("admin.access.card.objects_off", harness.Text("admin.none")), harness.Last, StringComparison.Ordinal);
    }

    /// <summary>
    /// 🔔 Нагадування through the forms (2026-10-06): the section is two buttons — «📋 Усі правила», the Mini App's
    /// list, and «➕ Нове правило», the form. What the form sends back is checked — the kind, the object, the time,
    /// the days — and shown as the sentence the rule will be, and «✅ Створити» makes a rule that will fire, for the
    /// object, at 16:00 on every day, only when the report is missing. A row of the list opens the rule's status
    /// form: paused and then removed — the status <c>deleted</c>, so history keeps its shape — each shown before ✅.
    /// </summary>
    [DatabaseFact]
    public async Task AReminderRuleIsCreatedFromThePanelAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(AReminderRuleIsCreatedFromThePanelAsync));
        string site = harness.Site.Id.ToString(CultureInfo.InvariantCulture);

        await harness.SectionAsync("admin.menu.rules");
        Assert.Contains(harness.Text("admin.rules.what", "0"), harness.Last, StringComparison.Ordinal);
        Assert.Equal([harness.Text("admin.rules.all"), harness.Text("admin.rules.new"), harness.Text(ScreenRenderer.BackKey), harness.Text(ScreenRenderer.MenuKey)], harness.Buttons);
        Assert.Equal("https://bot.test/app/admin/rules", harness.WebAppOf(harness.Text("admin.rules.all")));
        Assert.Equal("https://bot.test/app/admin/rule", harness.WebAppOf(harness.Text("admin.rules.new")));

        // What the form must not send: an unknown kind, a time that is not one, no days — each refused with its hint.
        await harness.SendFormAsync("rule", new { kind = "nothing_at_all", scope = "object", @object = site, user = "", time = "16:00", days = Monday, only_missing = true });
        Assert.Contains(harness.Text("admin.rules.kind.hint"), harness.Last, StringComparison.Ordinal);
        await harness.SendFormAsync("rule", new { kind = "staffing_missing", scope = "object", @object = site, user = "", time = "о четвертій", days = Monday, only_missing = true });
        Assert.Contains(harness.Text("admin.rules.time.hint"), harness.Last, StringComparison.Ordinal);
        await harness.SendFormAsync("rule", new { kind = "staffing_missing", scope = "object", @object = site, user = "", time = "16:00", days = Array.Empty<string>(), only_missing = true });
        Assert.Contains(harness.Text("admin.rules.days.hint"), harness.Last, StringComparison.Ordinal);
        Assert.Empty(await harness.Platform.Reminders.ListAsync());

        await harness.SendFormAsync("rule", new { kind = "staffing_missing", scope = "object", @object = site, user = "", time = "16:00", days = EveryDay, only_missing = true });
        Assert.Contains(harness.Text("confirm.what"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Site.Name, harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.rules.days.every"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.rules.edit"), harness.Buttons);
        await harness.PressAsync(harness.Text("admin.rules.create"));
        Assert.Contains(harness.Text("admin.rules.created"), harness.Last, StringComparison.Ordinal);

        // Back on the list, with the rule on it — and in the table the evaluator of part 10 reads.
        Assert.Contains(harness.Text("admin.rules.what", "1"), harness.Last, StringComparison.Ordinal);
        ReminderRule rule = Assert.Single(await harness.Platform.Reminders.ListAsync());
        Assert.Equal("staffing_missing", rule.Kind);
        Assert.Equal(ReminderScopes.ObjectScope, rule.ScopeType);
        Assert.Equal(harness.Site.Id, rule.ScopeId);
        Assert.Equal(new TimeOnly(16, 0), rule.TimeLocal);
        Assert.Equal([1, 2, 3, 4, 5, 6, 7], rule.DaysOfWeek);
        Assert.True(rule.OnlyIfMissing);

        // No rule is a button in the chat; the list is the Mini App's.
        Assert.DoesNotContain(harness.Buttons, caption => caption.Contains("16:00", StringComparison.Ordinal));
        string id = rule.Id.ToString(CultureInfo.InvariantCulture);

        // A row's status form: a status a rule cannot have, and a rule there is not, are refused on the section.
        await harness.SendFormAsync("rule", new { rule = id, status = "gone" });
        Assert.Contains(harness.Text("admin.form.unreadable"), harness.Last, StringComparison.Ordinal);
        await harness.SendFormAsync("rule", new { rule = long.MaxValue.ToString(CultureInfo.InvariantCulture), status = ReminderStatuses.Paused });
        Assert.Contains(harness.Text("admin.rules.gone"), harness.Last, StringComparison.Ordinal);

        // ⏸: shown with the rule's sentence, then written.
        await harness.SendFormAsync("rule", new { rule = id, status = ReminderStatuses.Paused });
        Assert.Contains(harness.Text("admin.rules.status.new", harness.Text("admin.rules.status.paused")), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Site.Name, harness.Last, StringComparison.Ordinal);
        Assert.Equal($"https://bot.test/app/admin/rule?rule={id}", harness.WebAppOf(harness.Text("admin.rules.edit")));
        Assert.Equal(ReminderStatuses.Active, Assert.Single(await harness.Platform.Reminders.ListAsync()).Status);
        await harness.PressAsync(harness.Text("admin.people.edit.save"));
        Assert.Contains(harness.Text("admin.rules.status.saved"), harness.Last, StringComparison.Ordinal);
        Assert.Equal(ReminderStatuses.Paused, Assert.Single(await harness.Platform.Reminders.ListAsync()).Status);

        // 🗑: the status `deleted` — off the list, never out of the table.
        await harness.SendFormAsync("rule", new { rule = id, status = ReminderStatuses.Deleted });
        await harness.PressAsync(harness.Text("admin.people.edit.save"));
        Assert.Contains(harness.Text("admin.rules.deleted"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.rules.what", "0"), harness.Last, StringComparison.Ordinal);
        Assert.Empty(await harness.Platform.Reminders.ListAsync());
        Assert.Equal(1L, await harness.CountAsync($"SELECT count(*) FROM core.reminder_rules WHERE status = '{ReminderStatuses.Deleted}'"));

        // A deleted rule's row cannot be opened again.
        await harness.SendFormAsync("rule", new { rule = id, status = ReminderStatuses.Active });
        Assert.Contains(harness.Text("admin.rules.gone"), harness.Last, StringComparison.Ordinal);
        Assert.Empty(harness.Telegram.Invalid);
    }

    /// <summary>
    /// 👷 Люди, the form (owner, 2026-10-06): ➕ shows the two ways in on the bottom keyboard — the picker and the
    /// Mini App form — and nothing typed is taken. The form's answer is the card: the roles are ticked on it, the
    /// objects come from the form, and ✅ Створити refuses to save without a role. The card of the person just made
    /// follows, with their invitation offered, and ◀️ from it is the section, one person more. A number somebody
    /// already has is refused as the form comes back, with that person's name.
    /// </summary>
    [DatabaseFact]
    public async Task APersonIsCreatedFromTheFormAndTheirCardOpensAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(APersonIsCreatedFromTheFormAndTheirCardOpensAsync));
        ObjectInfo second = (await harness.Platform.Objects.CreateAsync(new NewObject("VOL", "Волошка"), actorUserId: null)).Value!;
        await harness.ReloadAsync();

        await harness.SectionAsync("admin.menu.people");
        Assert.Contains(harness.Text("admin.people.what", "3"), harness.Last, StringComparison.Ordinal);
        Assert.Equal([harness.Text("admin.people.all"), harness.Text("admin.people.new"), harness.Text(ScreenRenderer.BackKey), harness.Text(ScreenRenderer.MenuKey)], harness.Buttons);
        Assert.Equal("https://bot.test/app/admin/people", harness.WebAppOf(harness.Text("admin.people.all")));
        await harness.SendAsync(harness.Text("admin.people.new"));
        Assert.Contains(harness.Text("admin.people.form.ask"), harness.Last, StringComparison.Ordinal);
        Assert.Equal(
            [harness.Text("admin.people.form.pick"), harness.Text("admin.people.form.manual"), harness.Text(ScreenRenderer.BackKey), harness.Text(ScreenRenderer.MenuKey)],
            harness.Buttons);
        Assert.True(harness.Telegram.Sent.Last(static message => message.Message.ReplyKeyboard is not null).Message.ReplyKeyboard!.RequestUser);
        Assert.Equal("https://bot.test/app/admin/person", harness.WebAppOf(harness.Text("admin.people.form.manual")));

        // Typed text is not a name any more (owner: «все зайве прибираймо»); the screen says what to press.
        await harness.SendAsync("Олег Новак");
        Assert.Contains(harness.Text("admin.people.form.ask"), harness.Last, StringComparison.Ordinal);

        // The form without a role: refused as it comes back, before any card.
        await harness.SendFormAsync("person", new { name = "Олег Новак", phone = "067 222 33 44", roles = Array.Empty<string>(), all = false, objects = Array.Empty<string>(), lang = "uk" });
        Assert.Contains(harness.Text("admin.people.form.need_role"), harness.Last, StringComparison.Ordinal);

        await harness.SendFormAsync("person", new { name = "Олег Новак", phone = "067 222 33 44", roles = new[] { RoleCodes.Foreman }, all = false, objects = new[] { second.Id.ToString(CultureInfo.InvariantCulture) }, lang = "uk" });
        Assert.Contains(harness.Text("admin.people.form.form_filled"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.form.phone", "+380672223344"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.form.roles", Role(harness, RoleCodes.Foreman)), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.form.objects", second.Name), harness.Last, StringComparison.Ordinal);
        Assert.Contains("✅ " + Role(harness, RoleCodes.Foreman), harness.InlineCaptions);
        Assert.Contains(harness.Text("admin.people.edit"), harness.Buttons);

        // A role is still a tick on the card: off, and ✅ refuses; on again, and ✅ creates.
        await harness.PressAsync("✅ " + Role(harness, RoleCodes.Foreman));
        await harness.PressAsync(harness.Text("admin.people.form.create"));
        Assert.Contains(harness.Text("admin.people.form.need_role"), harness.Last, StringComparison.Ordinal);
        await harness.PressAsync("▫️ " + Role(harness, RoleCodes.Foreman));
        await harness.PressAsync(harness.Text("admin.people.form.create"));

        UserInfo? made = harness.Platform.UserDirectory.FindByPhone("+380672223344");
        Assert.NotNull(made);
        Assert.Equal("Олег Новак", made.FullName);
        Assert.Equal([RoleCodes.Foreman], made.Roles);
        Assert.Equal([second.Id], made.ObjectIds);
        Assert.False(made.AllObjects);
        Assert.Null(made.TelegramUserId);
        Assert.Contains(harness.Text("admin.people.created.invite"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.invite"), harness.InlineCaptions);

        // ◀️ from that card is the section, one person more — not the form with Олег still in it.
        await harness.PressAsync(harness.Text(ScreenRenderer.BackKey));
        Assert.Contains(harness.Text("admin.people.what", "4"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.all"), harness.Buttons);
        Assert.DoesNotContain(made.FullName, harness.Buttons);

        // A second person with the same phone is refused as the form comes back, with the name of whoever has it.
        await harness.SendAsync(harness.Text("admin.people.new"));
        await harness.SendFormAsync("person", new { name = "Двійник", phone = "+380672223344", roles = new[] { RoleCodes.Foreman }, all = false, objects = Array.Empty<string>(), lang = "uk" });
        Assert.Contains(harness.Text("admin.people.form.phone_taken", made.FullName), harness.Last, StringComparison.Ordinal);
        Assert.Null(harness.Platform.UserDirectory.All().FirstOrDefault(static person => person.FullName == "Двійник"));
        Assert.Empty(harness.Telegram.Invalid);
    }

    /// <summary>
    /// What is not this form is no answer: another form's id, a payload that is not JSON, an object the directory
    /// does not have, a language the bot does not speak — each gets the one hint and leaves the screen as it was.
    /// </summary>
    [DatabaseFact]
    public async Task AnAnswerThatIsNotThePersonFormIsRefusedAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(AnAnswerThatIsNotThePersonFormIsRefusedAsync));

        await harness.SectionAsync("admin.menu.people");
        await harness.SendAsync(harness.Text("admin.people.new"));

        await harness.SendFormAsync("object", new { name = "Олег Новак", code = "", foremen = Array.Empty<string>() });
        Assert.Contains(harness.Text("admin.form.unreadable"), harness.Last, StringComparison.Ordinal);
        await harness.SendRawFormAsync("{not json");
        Assert.Contains(harness.Text("admin.form.unreadable"), harness.Last, StringComparison.Ordinal);
        await harness.SendFormAsync("person", new { name = "Олег Новак", phone = "0672223344", roles = new[] { RoleCodes.Foreman }, all = false, objects = new[] { long.MaxValue.ToString(CultureInfo.InvariantCulture) }, lang = "uk" });
        Assert.Contains(harness.Text("admin.form.unreadable"), harness.Last, StringComparison.Ordinal);
        await harness.SendFormAsync("person", new { name = "Олег Новак", phone = "0672223344", roles = new[] { RoleCodes.Foreman }, all = false, objects = Array.Empty<string>(), lang = "de" });
        Assert.Contains(harness.Text("admin.form.unreadable"), harness.Last, StringComparison.Ordinal);
        await harness.SendFormAsync("person", new { name = "О", phone = "0672223344", roles = new[] { RoleCodes.Foreman }, all = false, objects = Array.Empty<string>(), lang = "uk" });
        Assert.Contains(harness.Text("admin.people.new.name.hint"), harness.Last, StringComparison.Ordinal);

        Assert.Contains(harness.Text("admin.people.form.ask"), harness.Last, StringComparison.Ordinal);
        Assert.Null(harness.Platform.UserDirectory.FindByPhone("+380672223344"));
    }

    /// <summary>
    /// ❌ Скасувати on either form writes nothing and goes back to the panel's menu (owner: "відхилити і повернутися на
    /// меню адміна"), saying so; the next ➕ starts from an empty screen.
    /// </summary>
    [DatabaseFact]
    public async Task CancellingAFormWritesNothingAndReturnsToThePanelAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(CancellingAFormWritesNothingAndReturnsToThePanelAsync));
        int people = harness.Platform.UserDirectory.All().Count;

        await harness.SectionAsync("admin.menu.people");
        await harness.SendAsync(harness.Text("admin.people.new"));
        await harness.SendFormAsync("person", new { name = "Скасований Прораб", phone = "0671110000", roles = new[] { RoleCodes.Foreman }, all = false, objects = Array.Empty<string>(), lang = "uk" });
        await harness.PressAsync(harness.Text("admin.people.form.cancel"));
        Assert.Contains(harness.Text("admin.form.cancelled"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.menu.what"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.menu.people"), harness.Buttons);
        Assert.Equal(people, harness.Platform.UserDirectory.All().Count);

        await harness.SendAsync(harness.Text("admin.menu.people"));
        await harness.SendAsync(harness.Text("admin.people.new"));
        Assert.Contains(harness.Text("admin.people.form.ask"), harness.Last, StringComparison.Ordinal);
        Assert.DoesNotContain("Скасований Прораб", harness.Last, StringComparison.Ordinal);

        // The empty screen has no buttons under the message: 🏠 is on the bottom keyboard.
        await harness.SendAsync(harness.Text(ScreenRenderer.MenuKey));
        await harness.SendAsync(harness.Text(AdminTexts.Menu));
        await harness.SendAsync(harness.Text("admin.menu.objects"));
        await harness.SendAsync(harness.Text("admin.objects.new"));
        await harness.SendFormAsync("object", new { name = "Скасований об'єкт", code = "", foremen = Array.Empty<string>() });
        await harness.PressAsync(harness.Text("admin.objects.form.cancel"));
        Assert.Contains(harness.Text("admin.form.cancelled"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.menu.what"), harness.Last, StringComparison.Ordinal);
        Assert.Null(harness.Platform.ObjectDirectory.FindByName("Скасований об'єкт"));
        Assert.Empty(harness.Telegram.Invalid);
    }

    /// <summary>
    /// An estimator made through the form who is not also a foreman works on every object unless the form says
    /// otherwise, and a person made with an account already known is bound at once and opens the bot straight into
    /// their menu, without an invitation.
    /// </summary>
    [DatabaseFact]
    public async Task AnEstimatorFromTheFormWorksOnEveryObjectAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(AnEstimatorFromTheFormWorksOnEveryObjectAsync));

        await harness.SectionAsync("admin.menu.people");
        await harness.SendAsync(harness.Text("admin.people.new"));
        await harness.SendFormAsync("person", new { name = "Ганна Кошторис", phone = "063 111 22 33", roles = new[] { RoleCodes.Office }, all = true, objects = Array.Empty<string>(), lang = "uk" });
        Assert.Contains(harness.Text("admin.people.form.objects", harness.Text("admin.people.card.all_objects")), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.form.telegram.invite", string.Empty), harness.Last, StringComparison.Ordinal);
        await harness.PressAsync(harness.Text("admin.people.form.create"));
        Assert.Contains(harness.Text("admin.people.created.invite"), harness.Last, StringComparison.Ordinal);

        UserInfo made = harness.Platform.UserDirectory.FindByPhone("+380631112233")!;
        Assert.Equal("Ганна Кошторис", made.FullName);
        Assert.Equal([RoleCodes.Office], made.Roles);
        Assert.True(made.AllObjects);
        Assert.Null(made.TelegramUserId);
    }

    /// <summary>
    /// 📇 Обрати в Telegram opens Telegram's own picker (owner, 2026-10-02: the 📎 way showed no contacts on his
    /// client): the bottom keyboard carries a request_users button, the person chosen fills the name and the account,
    /// no phone is needed (owner's decision 2026-10-06), a role is ticked on the card and ✅ Створити makes a person
    /// who is bound from the start. An account somebody already has is refused with that person's name. «✏️
    /// Редагувати» opens the form on what the picker brought — and a form that comes back with a phone keeps the
    /// account. A person from the form with neither a phone nor an account is refused as the form comes back.
    /// </summary>
    [DatabaseFact]
    public async Task APersonPickedInTelegramIsBoundAndNeedsNoPhoneAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(APersonPickedInTelegramIsBoundAndNeedsNoPhoneAsync));
        const long pickedAccount = 888002;

        await harness.SectionAsync("admin.menu.people");
        await harness.SendAsync(harness.Text("admin.people.new"));
        Assert.Contains(harness.Text("admin.people.form.pick"), harness.Buttons);
        Assert.True(harness.Telegram.Sent.Last(static message => message.Message.ReplyKeyboard is not null).Message.ReplyKeyboard!.RequestUser);

        // The foreman's own account is somebody's already.
        await harness.PickUserAsync(AdminHarness.ForemanAccount, "Петро", "Прораб", null);
        Assert.Contains(harness.Text("admin.people.form.telegram_taken", harness.Foreman.FullName), harness.Last, StringComparison.Ordinal);

        await harness.PickUserAsync(pickedAccount, "Олег", "Новак", "oleh");
        Assert.Contains(harness.Text("admin.people.form.user_filled"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.form.name", "Олег Новак"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.form.phone", harness.Text("admin.people.form.phone.optional")), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.form.telegram.contact", "@oleh"), harness.Last, StringComparison.Ordinal);
        // The picker's button is gone from the bottom row once the person is chosen; the form button is there.
        Assert.DoesNotContain(harness.Text("admin.people.form.pick"), harness.Buttons);
        Assert.Contains(harness.Text("admin.people.edit"), harness.Buttons);

        // The form on top of the pick: the objects, and no phone still — the account is the identity.
        await harness.SendFormAsync("person", new { name = "Олег Новак", phone = "", roles = new[] { RoleCodes.Foreman }, all = false, objects = new[] { harness.Site.Id.ToString(CultureInfo.InvariantCulture) }, lang = "uk" });
        Assert.Contains(harness.Text("admin.people.form.objects", harness.Site.Name), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.form.telegram.contact", "@oleh"), harness.Last, StringComparison.Ordinal);
        await harness.PressAsync(harness.Text("admin.people.form.create"));
        Assert.Contains(harness.Text("admin.people.created.bound"), harness.Last, StringComparison.Ordinal);

        UserInfo made = harness.Platform.UserDirectory.FindByTelegramUserId(pickedAccount)!;
        Assert.Equal(("Олег Новак", null, "oleh"), (made.FullName, made.Phone, made.TelegramUsername));
        Assert.Equal([RoleCodes.Foreman], made.Roles);
        Assert.Equal([harness.Site.Id], made.ObjectIds);
        Assert.Contains(harness.Text("admin.people.card.phone", harness.Text("admin.form.empty")), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.card.bound"), harness.Last, StringComparison.Ordinal);

        // He opens the bot: his menu at once, no contact asked for.
        await harness.SendAsAsync("/start", pickedAccount);
        Assert.Contains(made.FullName, harness.MessagesTo(pickedAccount)[^1], StringComparison.Ordinal);

        // A person from the form with no phone and no account is refused as the form comes back.
        await harness.PressAsync(harness.Text(ScreenRenderer.BackKey));
        await harness.SendAsync(harness.Text("admin.people.new"));
        await harness.SendFormAsync("person", new { name = "Іван Безномера", phone = "", roles = new[] { RoleCodes.Foreman }, all = false, objects = Array.Empty<string>(), lang = "uk" });
        Assert.Contains(harness.Text("admin.people.form.need_phone"), harness.Last, StringComparison.Ordinal);
        Assert.Null(harness.Platform.UserDirectory.All().FirstOrDefault(static person => person.FullName == "Іван Безномера"));
    }

    /// <summary>
    /// Somebody from the list (2026-10-06): a row of «📋 Усі люди» opens their form, and what it sends back — the
    /// name, the phone, a second role, the objects, in one answer, with their id carried back unseen — is the check
    /// screen; ✅ Зберегти writes it and shows their card. ⏸ and ▶️ are the form's switch now, not buttons; under the
    /// card stays what is not a field: 📲 Запросити, whose link is drawn on the screen. A phone that is not one, or a
    /// row of somebody who is not there, is refused as the form comes back; ❌ writes nothing; and a form for one
    /// person is no answer on another person's card.
    /// </summary>
    [DatabaseFact]
    public async Task APersonFromTheListIsEditedSwitchedAndInvitedAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(APersonFromTheListIsEditedSwitchedAndInvitedAsync));
        ObjectInfo second = (await harness.Platform.Objects.CreateAsync(new NewObject("VOL", "Волошка"), actorUserId: null)).Value!;
        await harness.ReloadAsync();
        string user = harness.Newcomer.Id.ToString(CultureInfo.InvariantCulture);
        string[] both = [harness.Site.Id.ToString(CultureInfo.InvariantCulture), second.Id.ToString(CultureInfo.InvariantCulture)];

        await harness.SectionAsync("admin.menu.people");

        // The phone, typed wrong, and a row of nobody: refused on the section, before anything is shown.
        await harness.SendFormAsync("person", new { name = "Іван Перейменований", phone = "не номер", roles = new[] { RoleCodes.Foreman }, all = false, objects = Array.Empty<string>(), lang = "uk", user, active = true });
        Assert.Contains(harness.Text("admin.people.phone.hint"), harness.Last, StringComparison.Ordinal);
        await harness.SendFormAsync("person", new { name = "Іван Перейменований", phone = "067 999 88 77", roles = new[] { RoleCodes.Foreman }, all = false, objects = Array.Empty<string>(), lang = "uk", user = "999999", active = true });
        Assert.Contains(harness.Text("admin.people.gone"), harness.Last, StringComparison.Ordinal);

        // ❌ on the check screen: their card, nothing written.
        await harness.SendFormAsync("person", new { name = "Іван Перейменований", phone = "067 999 88 77", roles = new[] { RoleCodes.Foreman, RoleCodes.Office }, all = false, objects = both, lang = "uk", user, active = true });
        Assert.Contains(harness.Text("admin.people.edit.what", harness.Newcomer.FullName), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.form.name", "Іван Перейменований"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.card.active"), harness.Last, StringComparison.Ordinal);
        Assert.Equal($"https://bot.test/app/admin/person?user={user}", harness.WebAppOf(harness.Text("admin.people.edit")));
        await harness.PressAsync(harness.Text("admin.people.form.cancel"));
        Assert.Contains(harness.Text("admin.form.cancelled"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.card.not_invited"), harness.Last, StringComparison.Ordinal);
        Assert.Equal(harness.Newcomer.FullName, harness.Platform.UserDirectory.FindById(harness.Newcomer.Id)!.FullName);

        // From the card the form is the same form: saved, the name, the number, the second role and the second object.
        await harness.SendFormAsync("person", new { name = "Іван Перейменований", phone = "067 999 88 77", roles = new[] { RoleCodes.Foreman, RoleCodes.Office }, all = false, objects = both, lang = "uk", user, active = true });
        await harness.PressAsync(harness.Text("admin.people.edit.save"));
        UserInfo changed = harness.Platform.UserDirectory.FindById(harness.Newcomer.Id)!;
        Assert.Equal(("Іван Перейменований", "+380679998877"), (changed.FullName, changed.Phone));
        Assert.Equal([RoleCodes.Foreman, RoleCodes.Office], changed.Roles);
        Assert.Equal([harness.Site.Id, second.Id], changed.ObjectIds.Order());
        Assert.True(changed.IsActive);
        Assert.Contains(harness.Text("admin.people.saved"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.edit"), harness.Buttons);

        // Somebody else's form is no answer on this card.
        await harness.SendFormAsync("person", new { name = harness.Foreman.FullName, phone = harness.Foreman.Phone, roles = new[] { RoleCodes.Foreman }, all = false, objects = Array.Empty<string>(), lang = "uk", user = harness.Foreman.Id.ToString(CultureInfo.InvariantCulture), active = false });
        Assert.Contains(harness.Text("admin.form.unreadable"), harness.Last, StringComparison.Ordinal);

        // ⏸ and ▶️ from the form's switch.
        await harness.SendFormAsync("person", new { name = "Іван Перейменований", phone = "+380679998877", roles = new[] { RoleCodes.Foreman, RoleCodes.Office }, all = false, objects = both, lang = "uk", user, active = false });
        Assert.Contains(harness.Text("admin.people.card.disabled"), harness.Last, StringComparison.Ordinal);
        await harness.PressAsync(harness.Text("admin.people.edit.save"));
        Assert.False(harness.Platform.UserDirectory.FindById(harness.Newcomer.Id)!.IsActive);
        await harness.SendFormAsync("person", new { name = "Іван Перейменований", phone = "+380679998877", roles = new[] { RoleCodes.Foreman, RoleCodes.Office }, all = false, objects = both, lang = "uk", user, active = true });
        await harness.PressAsync(harness.Text("admin.people.edit.save"));
        Assert.True(harness.Platform.UserDirectory.FindById(harness.Newcomer.Id)!.IsActive);

        // 📲: the link is drawn with the bot's username, and the code in it is a real invitation for this person.
        Assert.Contains(harness.Text("admin.people.invite"), harness.InlineCaptions);
        await harness.PressAsync(harness.Text("admin.people.invite"));
        Assert.Contains("https://t.me/ibk_test_bot?start=inv_", harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.invite.again"), harness.InlineCaptions);
        Invite? issued = await harness.Service.OutstandingInviteAsync(harness.Newcomer.Id, CancellationToken.None);
        Assert.NotNull(issued);
        Assert.Contains(issued.Code, harness.Last, StringComparison.Ordinal);

        // 🔗 is for administrators who are bound: a foreman's card has none.
        Assert.DoesNotContain(harness.Text("admin.people.monitor"), harness.InlineCaptions);

        // After all of that, ◀️ from the card is the section — none of the screens it opened is on the way back.
        await harness.PressAsync(harness.Text(ScreenRenderer.BackKey));
        Assert.Contains(harness.Text("admin.people.what", "3"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.people.all"), harness.Buttons);
        Assert.Empty(harness.Telegram.Invalid);
    }

    /// <summary>
    /// The administrator's own card has 🔗: the press queues the monitoring-group link through the job that sends the
    /// first one (drawn nowhere until 2026-10-02). ◀️ from a card opened by «👤 Мій профіль» is the panel.
    /// </summary>
    [DatabaseFact]
    public async Task TheAdministratorsOwnCardResendsTheMonitoringLinkAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(TheAdministratorsOwnCardResendsTheMonitoringLinkAsync));

        await harness.OpenAsync();
        await harness.SendAsync(harness.Text("admin.menu.me"));
        Assert.Contains(harness.Text("admin.people.monitor"), harness.InlineCaptions);
        await harness.PressAsync(harness.Text("admin.people.monitor"));
        Assert.Contains(harness.Text("admin.people.monitor.queued"), harness.Last, StringComparison.Ordinal);
        Assert.Equal(1L, await harness.CountAsync($"SELECT count(*) FROM core.scheduled_jobs WHERE kind = '{JobKinds.MonitoringInvite}' AND payload = '{harness.Admin.Id.ToString(CultureInfo.InvariantCulture)}' AND status = 'scheduled'"));
        await harness.PressAsync(harness.Text(ScreenRenderer.BackKey));
        Assert.Contains(harness.Text("admin.menu.what"), harness.Last, StringComparison.Ordinal);
        Assert.Empty(harness.Telegram.Invalid);
    }

    /// <summary>
    /// An object from the list (2026-10-06): a row of «📋 Усі об'єкти» opens its form, and the name, the code and the
    /// foremen come back together, with its id carried back unseen — a name another object has is refused as the form
    /// comes back, and so is another object's code — are shown once more and written with ✅ Зберегти. Archiving is
    /// the form's switch, not a button: it takes the object out of the foremen's pickers but never out of the table.
    /// A form for another object is no answer on this one's card.
    /// </summary>
    [DatabaseFact]
    public async Task AnObjectFromTheListIsEditedAndArchivedAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(AnObjectFromTheListIsEditedAndArchivedAsync));
        ObjectInfo other = (await harness.Platform.Objects.CreateAsync(new NewObject("VOL", "Волошка"), actorUserId: null)).Value!;
        await harness.ReloadAsync();
        string id = harness.Site.Id.ToString(CultureInfo.InvariantCulture);
        string foreman = harness.Foreman.Id.ToString(CultureInfo.InvariantCulture);
        string newcomer = harness.Newcomer.Id.ToString(CultureInfo.InvariantCulture);

        await harness.SectionAsync("admin.menu.objects");
        await harness.SendFormAsync("object", new { name = "ВОЛОШКА", code = "SON", foremen = new[] { foreman, newcomer }, @object = id, active = true });
        Assert.Contains(harness.Text("admin.objects.form.name_taken", "Волошка", "VOL"), harness.Last, StringComparison.Ordinal);
        await harness.SendFormAsync("object", new { name = "Соняшник-2", code = "vol", foremen = new[] { foreman, newcomer }, @object = id, active = true });
        Assert.Contains(harness.Text("admin.objects.form.code_taken", "VOL", "Волошка"), harness.Last, StringComparison.Ordinal);

        // The name, the code and one foreman fewer, shown and then written.
        await harness.SendFormAsync("object", new { name = "Соняшник-2", code = "SON2", foremen = new[] { newcomer }, @object = id, active = true });
        Assert.Contains(harness.Text("admin.objects.edit.what", harness.Site.Name), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.objects.form.numbers", "SON2-00001"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.objects.form.foremen", harness.Newcomer.FullName), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.objects.card.active"), harness.Last, StringComparison.Ordinal);
        Assert.Equal($"https://bot.test/app/admin/object?object={id}", harness.WebAppOf(harness.Text("admin.objects.edit")));
        await harness.PressAsync(harness.Text("admin.objects.edit.save"));

        ObjectInfo changed = harness.Platform.ObjectDirectory.FindById(harness.Site.Id)!;
        Assert.Equal(("Соняшник-2", "SON2"), (changed.Name, changed.Code));
        Assert.DoesNotContain(harness.Site.Id, harness.Platform.UserDirectory.FindById(harness.Foreman.Id)!.ObjectIds);
        Assert.Contains(harness.Site.Id, harness.Platform.UserDirectory.FindById(harness.Newcomer.Id)!.ObjectIds);
        Assert.Contains(harness.Text("admin.objects.saved"), harness.Last, StringComparison.Ordinal);
        Assert.DoesNotContain(harness.InlineCaptions, caption => caption.StartsWith('⏸') || caption.StartsWith('▶'));

        // Волошка's form on Соняшник's card is no answer.
        await harness.SendFormAsync("object", new { name = "Волошка", code = "VOL", foremen = Array.Empty<string>(), @object = other.Id.ToString(CultureInfo.InvariantCulture), active = false });
        Assert.Contains(harness.Text("admin.form.unreadable"), harness.Last, StringComparison.Ordinal);
        Assert.True(harness.Platform.ObjectDirectory.FindById(other.Id)!.IsActive);

        // Archive from the form: the object leaves the foremen's pickers but never the table.
        await harness.SendFormAsync("object", new { name = "Соняшник-2", code = "SON2", foremen = new[] { newcomer }, @object = id, active = false });
        Assert.Contains(harness.Text("admin.objects.card.archived"), harness.Last, StringComparison.Ordinal);
        await harness.PressAsync(harness.Text("admin.objects.edit.save"));
        Assert.False(harness.Platform.ObjectDirectory.FindById(harness.Site.Id)!.IsActive);
        await harness.PressAsync(harness.Text(ScreenRenderer.BackKey));
        Assert.Contains(harness.Text("admin.objects.what", "2"), harness.Last, StringComparison.Ordinal);
        Assert.Equal(2L, await harness.CountAsync("SELECT count(*) FROM core.objects"));
        Assert.Empty(harness.Telegram.Invalid);
    }

    /// <summary>🔐 through the form: the per-person override and the global switch in one answer, written and drawn; ❌ writes nothing.</summary>
    [DatabaseFact]
    public async Task AccessIsSwitchedForAPersonFromTheFormAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(AccessIsSwitchedForAPersonFromTheFormAsync));
        string key = MainMenuComposer.AccessSetting(ModuleCodes.Staffing);
        string foreman = harness.Foreman.Id.ToString(CultureInfo.InvariantCulture);

        await harness.SectionAsync("admin.menu.access");

        await harness.SendFormAsync("access", new { module = ModuleCodes.Staffing, global = false, objects_on = Array.Empty<string>(), objects_off = Array.Empty<string>(), people_on = Array.Empty<string>(), people_off = new[] { foreman } });
        Assert.Contains(harness.Text("admin.access.global.off"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.access.card.people_off", harness.Foreman.FullName), harness.Last, StringComparison.Ordinal);
        await harness.PressAsync(harness.Text("admin.people.form.cancel"));
        Assert.Contains(harness.Text("admin.form.cancelled"), harness.Last, StringComparison.Ordinal);
        Assert.True(harness.Settings.Resolve<bool>(key, harness.Foreman.Id, harness.Site.Id));

        await harness.SendFormAsync("access", new { module = ModuleCodes.Staffing, global = false, objects_on = Array.Empty<string>(), objects_off = Array.Empty<string>(), people_on = Array.Empty<string>(), people_off = new[] { foreman } });
        await harness.PressAsync(harness.Text("admin.people.edit.save"));
        Assert.Contains(harness.Text("admin.access.global.off"), harness.Last, StringComparison.Ordinal);
        Assert.False(harness.Settings.Resolve<bool>(key));
        Assert.False(harness.Settings.Resolve<bool>(key, harness.Foreman.Id, harness.Site.Id));

        await harness.SendAsAsync("/start", AdminHarness.ForemanAccount);
        Assert.DoesNotContain(harness.Platform.Texts.Resolve("staffing.menu", harness.Foreman.Language), ForemanMenu(harness));
    }

    /// <summary>
    /// 📜 Логи (2026-10-06): «📋 Журнал» is the Mini App's page of the last week's warnings and errors — the chat's
    /// 🕘 Останні is gone — and «🔎 За кодом» stays in the chat, because a code is typed.
    /// </summary>
    [DatabaseFact]
    public async Task TheLogsSectionOpensTheJournalAndAsksForACodeAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(TheLogsSectionOpensTheJournalAndAsksForACodeAsync));

        await harness.SectionAsync("admin.menu.logs");
        Assert.Equal([harness.Text("admin.logs.all"), harness.Text("admin.logs.by_code"), harness.Text(ScreenRenderer.BackKey), harness.Text(ScreenRenderer.MenuKey)], harness.Buttons);
        Assert.Equal("https://bot.test/app/admin/logs", harness.WebAppOf(harness.Text("admin.logs.all")));

        await harness.SendAsync(harness.Text("admin.logs.by_code"));
        Assert.Contains(harness.Text("admin.logs.by_code.what"), harness.Last, StringComparison.Ordinal);
    }

    /// <summary>
    /// ⚙️ Налаштування for a number through the form (2026-10-06): the section's one button is the Mini App's list,
    /// whose row opens the key's form; a key there is not is refused, a wrong value is refused with the type named as
    /// the form comes back, a right one is shown beside the current value and written with ✅, and the key's card —
    /// where it lands — opens the same form again with «✏️ Змінити»; an answer for another key is not that form's.
    /// </summary>
    [DatabaseFact]
    public async Task ATypedSettingValueIsCheckedAndWrittenFromTheFormAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(ATypedSettingValueIsCheckedAndWrittenFromTheFormAsync));
        const string key = "draft.idle_minutes";

        await harness.SectionAsync("admin.menu.settings");
        Assert.Equal([harness.Text("admin.settings.all"), harness.Text(ScreenRenderer.BackKey), harness.Text(ScreenRenderer.MenuKey)], harness.Buttons);
        Assert.Equal("https://bot.test/app/admin/settings", harness.WebAppOf(harness.Text("admin.settings.all")));
        Assert.DoesNotContain(key, harness.Buttons);

        await harness.SendFormAsync("setting", new { key = "other.key", value = "45" });
        Assert.Contains(harness.Text("admin.form.unreadable"), harness.Last, StringComparison.Ordinal);
        await harness.SendFormAsync("setting", new { key, value = "сорок п'ять" });
        Assert.Contains(harness.Text("admin.settings.value.hint", SettingValueTypes.WholeNumber), harness.Last, StringComparison.Ordinal);
        Assert.Equal(30, harness.Settings.Resolve<int>(key));

        await harness.SendFormAsync("setting", new { key, value = "45" });
        Assert.Contains(harness.Text("admin.settings.edit.what", key), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.settings.edit.new", "45"), harness.Last, StringComparison.Ordinal);
        Assert.Equal(30, harness.Settings.Resolve<int>(key));
        await harness.PressAsync(harness.Text("admin.people.edit.save"));
        Assert.Equal(45, harness.Settings.Resolve<int>(key));
        Assert.Contains(harness.Text("admin.settings.saved"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text("admin.settings.card.value", "45"), harness.Last, StringComparison.Ordinal);
        Assert.Contains(harness.Text($"setting.{key}.description"), harness.Last, StringComparison.Ordinal);
        Assert.Equal("https://bot.test/app/admin/setting?key=draft.idle_minutes", harness.WebAppOf(harness.Text("admin.settings.edit")));

        // On the card, another key's answer is not this form's.
        await harness.SendFormAsync("setting", new { key = "reminders.enabled", value = true });
        Assert.Contains(harness.Text("admin.form.unreadable"), harness.Last, StringComparison.Ordinal);
    }

    /// <summary>A module switched off for somebody disappears from their main menu on the next message.</summary>
    [DatabaseFact]
    public async Task AModuleSwitchedOffForAPersonLeavesTheirMenuAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(AModuleSwitchedOffForAPersonLeavesTheirMenuAsync));

        await harness.SendAsAsync("/start", AdminHarness.ForemanAccount);
        Assert.Contains(harness.Platform.Texts.Resolve("staffing.menu", harness.Foreman.Language), ForemanMenu(harness));

        await harness.Service.SetAccessAsync(
            ModuleCodes.Staffing, SettingScopes.UserScope, harness.Foreman.Id, allowed: false, harness.Admin.Id, CancellationToken.None);
        await harness.ReloadAsync();

        await harness.SendAsAsync("/start", AdminHarness.ForemanAccount);
        Assert.DoesNotContain(harness.Platform.Texts.Resolve("staffing.menu", harness.Foreman.Language), ForemanMenu(harness));
    }

    /// <summary>plan/18 §7: a record is found by the code a person quoted, and its chain comes with it.</summary>
    [DatabaseFact]
    public async Task ALogRecordIsFoundByItsCodeAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(ALogRecordIsFoundByItsCodeAsync));

        // Straight into the table rather than through a logger: the sink batches, and this test is about the screen
        // that reads a code back, not about how the row got there.
        long id = await harness.Platform.LogIds.NextAsync(CancellationToken.None);
        await harness.Platform.Logs.WriteAsync(
            [
                new AppLogRow(
                    id,
                    harness.Clock.UtcNow,
                    AppLogRow.StoredLevelOf(ErrorLevel.Error),
                    ModuleCodes.Staffing,
                    BotId: null,
                    EventCode: "staffing.test",
                    Message: "admin test: щось пішло не так",
                    Exception: null,
                    CorrelationId: null,
                    TelegramUserId: null,
                    UserId: harness.Foreman.Id,
                    ObjectId: harness.Site.Id,
                    SubjectType: null,
                    SubjectId: null,
                    DurationMs: null,
                    Properties: null),
            ],
            CancellationToken.None);
        string code = Core.Abstractions.Incidents.IncidentCode.For(ModuleCodes.Staffing, id);

        await harness.SectionAsync("admin.menu.logs");
        await harness.SendAsync(harness.Text("admin.logs.by_code"));
        await harness.SendAsync(code);

        Assert.True(harness.Said("щось пішло не так"));
    }

    /// <summary>A code that is not one is refused without a query.</summary>
    [DatabaseFact]
    public async Task ACodeThatIsNotOneIsRefusedAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(ACodeThatIsNotOneIsRefusedAsync));

        await harness.SectionAsync("admin.menu.logs");
        await harness.SendAsync(harness.Text("admin.logs.by_code"));
        await harness.SendAsync("це не код");

        Assert.True(harness.Said(harness.Text("admin.logs.by_code.hint")));
    }

    /// <summary>📡 Стан answers, and offers to let go of whoever is stuck.</summary>
    [DatabaseFact]
    public async Task TheStatusScreenReadsThePlatformAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(TheStatusScreenReadsThePlatformAsync));

        // The gate starts closed with "starting" and the host opens it; nothing in a harness has. Opening it here is
        // what makes the next assertion mean something — the screen reads the gate rather than printing a constant.
        harness.Platform.Services.GetRequiredService<IReadinessGate>().MarkReady();

        // Put the foreman halfway through a conversation, so there is something to let go of.
        await harness.SendAsAsync("/start", AdminHarness.ForemanAccount);
        await harness.SendAsAsync(harness.Platform.Texts.Resolve("staffing.menu", harness.Foreman.Language), AdminHarness.ForemanAccount);

        await harness.SectionAsync("admin.menu.status");

        Assert.True(harness.Said(harness.Text("admin.status.ready")));
        Assert.Contains(harness.Inline, button => button.CallbackData == AdminCallbacks.Reset(harness.Foreman.Id));

        string? toast = await harness.TapAsync(AdminCallbacks.Reset(harness.Foreman.Id));
        Assert.Equal(harness.Text("admin.status.reset.done"), toast);

        // Buttons under it and a keyboard of its own: Telegram took neither on one message, and nothing is refused now.
        Assert.Empty(harness.Telegram.Invalid);
    }

    /// <summary>⚙️ Налаштування shows a key, and flipping a switch writes it.</summary>
    [DatabaseFact]
    public async Task ASettingIsChangedFromThePanelAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(ASettingIsChangedFromThePanelAsync));

        SettingDescriptor? boolean = harness.Settings.All().FirstOrDefault(static setting => setting.ValueType == SettingValueTypes.Bool);
        Assert.NotNull(boolean);

        string before = boolean.GlobalValue ?? "true";
        await harness.Service.SetSettingAsync(boolean.Key, before == "true" ? "false" : "true", harness.Admin.Id, CancellationToken.None);
        await harness.ReloadAsync();

        Assert.NotEqual(before, harness.Settings.Describe(boolean.Key)!.GlobalValue);
    }

    /// <summary>
    /// The owner's rule of 2026-10-06: «всього дві кнопки» — every section of the panel is the Mini App's list of all
    /// its records (where a row opens the record) and, where there is something to create, «➕ Новий…»; no record is
    /// a button in the chat, however many there are.
    /// </summary>
    [DatabaseFact]
    public async Task EverySectionIsItsListAndItsNewButtonAndNoRecordIsAButtonAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(EverySectionIsItsListAndItsNewButtonAndNoRecordIsAButtonAsync));
        for (int index = 1; index <= 12; index++)
        {
            string number = index.ToString("00", CultureInfo.InvariantCulture);
            await harness.Platform.Users.CreateAsync(new NewUser($"Особа {number}", $"+3806300000{number}", RoleCodes.Foreman), actorUserId: null);
            await harness.Platform.Objects.CreateAsync(new NewObject($"D{number}", $"Ділянка {number}"), actorUserId: null);
        }

        await harness.ReloadAsync();
        string back = harness.Text(ScreenRenderer.BackKey);
        string menu = harness.Text(ScreenRenderer.MenuKey);

        await harness.SectionAsync("admin.menu.people");
        Assert.Contains(harness.Text("admin.people.what", "15"), harness.Last, StringComparison.Ordinal);
        Assert.Equal([harness.Text("admin.people.all"), harness.Text("admin.people.new"), back, menu], harness.Buttons);

        await harness.SectionAsync("admin.menu.objects");
        Assert.Contains(harness.Text("admin.objects.what", "13"), harness.Last, StringComparison.Ordinal);
        Assert.Equal([harness.Text("admin.objects.all"), harness.Text("admin.objects.new"), back, menu], harness.Buttons);

        await harness.SectionAsync("admin.menu.rules");
        Assert.Equal([harness.Text("admin.rules.all"), harness.Text("admin.rules.new"), back, menu], harness.Buttons);

        await harness.SectionAsync("admin.menu.access");
        Assert.Equal([harness.Text("admin.access.all"), back, menu], harness.Buttons);

        await harness.SectionAsync("admin.menu.settings");
        Assert.Equal([harness.Text("admin.settings.all"), back, menu], harness.Buttons);

        await harness.SectionAsync("admin.menu.logs");
        Assert.Equal([harness.Text("admin.logs.all"), harness.Text("admin.logs.by_code"), back, menu], harness.Buttons);

        // A name typed as if it were still a button opens nothing.
        await harness.SectionAsync("admin.menu.people");
        await harness.SendAsync("Особа 12");
        Assert.DoesNotContain(harness.Text("admin.people.card.phone", "+380630000012"), harness.Last, StringComparison.Ordinal);
        Assert.Equal([harness.Text("admin.people.all"), harness.Text("admin.people.new"), back, menu], harness.Buttons);
        Assert.Empty(harness.Telegram.Invalid);
    }

    /// <summary>
    /// The owner's first try of the sections (2026-10-06): «📋 Усі люди» opened a page that said «Відкрийте цю
    /// сторінку з Telegram», because Telegram gives a page opened from a bottom-keyboard button no init data. Every
    /// such button now carries the bot's launch ticket for the person it was sent to — one ticket per keyboard, the
    /// same for an hour, signed under this bot's token and accepted by the door (plan/20 §4).
    /// </summary>
    [DatabaseFact]
    public async Task EveryMiniAppButtonOnTheKeyboardCarriesATicketForThePersonAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(EveryMiniAppButtonOnTheKeyboardCarriesATicketForThePersonAsync));

        await harness.SectionAsync("admin.menu.rules");
        string? all = harness.TicketOf(harness.Text("admin.rules.all"));
        Assert.NotNull(all);
        Assert.Equal(all, harness.TicketOf(harness.Text("admin.rules.new")));

        LaunchTicketResult read = LaunchTicket.Validate(all, static bot => bot == AdminHarness.Bot ? "0:test" : null, harness.Clock.UtcNow, TimeSpan.FromHours(24));
        Assert.True(read.IsValid, read.Reason);
        Assert.Equal((AdminHarness.Bot, AdminHarness.Account), (read.Bot, read.TelegramUserId));

        // Under another bot's token it is nothing, and a day and an hour later it is nothing either.
        Assert.False(LaunchTicket.Validate(all, static _ => "1:another", harness.Clock.UtcNow, TimeSpan.FromHours(24)).IsValid);
        Assert.False(LaunchTicket.Validate(all, static _ => "0:test", harness.Clock.UtcNow.AddHours(25), TimeSpan.FromHours(24)).IsValid);

        // The same keyboard a quarter of an hour later carries the same ticket.
        harness.Clock.Advance(TimeSpan.FromMinutes(15));
        await harness.SectionAsync("admin.menu.rules");
        Assert.Equal(all, harness.TicketOf(harness.Text("admin.rules.all")));
    }

    /// <summary>plan/18 §2: there is no delete button anywhere in the panel.</summary>
    [DatabaseFact]
    public async Task NothingInThePanelDeletesAsync()
    {
        await using AdminHarness harness = await AdminHarness.StartAsync(nameof(NothingInThePanelDeletesAsync));

        foreach (string section in new[] { "admin.menu.objects", "admin.menu.people" })
        {
            await harness.SectionAsync(section);
            Assert.DoesNotContain(harness.Buttons, caption => caption.Contains("🗑", StringComparison.Ordinal));
        }
    }

    private static readonly string[] Monday = ["1"];

    private static readonly string[] EveryDay = ["1", "2", "3", "4", "5", "6", "7"];

    /// <summary>A role as the panel writes it on a button: its sign and its name.</summary>
    private static string Role(AdminHarness harness, string roleCode) =>
        AdminCards.RoleSign(roleCode) + " " + harness.Text(RoleCodes.NameKey(roleCode));

    private static async Task<bool> AllowedAsync(AdminHarness harness, string key)
    {
        await harness.ReloadAsync();
        return harness.Settings.Resolve<bool>(key, harness.Foreman.Id, harness.Site.Id);
    }

    private static IReadOnlyList<string> ForemanMenu(AdminHarness harness) =>
    [
        .. harness.Telegram.Sent
            .Last(static message => message.ChatId == AdminHarness.ForemanAccount && message.Message.ReplyKeyboard is not null)
            .Message.ReplyKeyboard!.Rows.SelectMany(static row => row),
    ];
}
