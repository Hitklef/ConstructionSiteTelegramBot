using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data;
using IBK.Bots.Core.Data.Entities;
using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Core.MasterData;
using IBK.Bots.Testing.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Core.Tests.MasterData;

/// <summary>
/// The write side of the master data against a real PostgreSQL (plan/05 §7): roles — several per person since the
/// owner's decision of 2026-09-28, taken away with their row kept — «усі об'єкти», the seeders, the audit trail and
/// the promise that business rows cannot be deleted.
/// </summary>
public sealed class MasterDataAdministrationTests
{
    /// <summary>A01 as the owner changed it: a second role is added beside the first, in the platform's order.</summary>
    [DatabaseFact]
    public async Task ASecondRoleIsAddedBesideTheFirstAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(ASecondRoleIsAddedBesideTheFirstAsync));

        UserInfo foreman = (await harness.Users.CreateAsync(new NewUser("Петро Прораб", "0501234567", RoleCodes.Foreman), actorUserId: null)).Value;
        Result<UserInfo> second = await harness.Users.GrantRoleAsync(foreman.Id, RoleCodes.Office, actorUserId: null);

        Assert.True(second.IsSuccess);
        Assert.Equal([RoleCodes.Foreman, RoleCodes.Office], second.Value.Roles);
        Assert.Equal([RoleCodes.Foreman, RoleCodes.Office], harness.Cache.FindById(foreman.Id)!.Roles);
    }

    /// <summary>A01: the same role again is not a failure — an import that runs twice must not have to know.</summary>
    [DatabaseFact]
    public async Task GrantingTheRoleTheyAlreadyHaveChangesNothingAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(GrantingTheRoleTheyAlreadyHaveChangesNothingAsync));

        UserInfo foreman = (await harness.Users.CreateAsync(new NewUser("Петро Прораб", "0501234567", RoleCodes.Foreman), actorUserId: null)).Value;
        Result<UserInfo> again = await harness.Users.GrantRoleAsync(foreman.Id, RoleCodes.Foreman, actorUserId: null);

        Assert.True(again.IsSuccess);
        Assert.Equal([RoleCodes.Foreman], again.Value.Roles);
    }

    /// <summary>A01: a second role written deliberately in SQL is the documented way, and the cache shows both.</summary>
    [DatabaseFact]
    public async Task ASecondRoleWrittenInSqlIsVisibleInTheCacheAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(ASecondRoleWrittenInSqlIsVisibleInTheCacheAsync));

        UserInfo foreman = (await harness.Users.CreateAsync(new NewUser("Петро Прораб", "0501234567", RoleCodes.Foreman), actorUserId: null)).Value;

        await using (NpgsqlConnection connection = await harness.OpenOwnerAsync())
        {
            await using NpgsqlCommand command = new("INSERT INTO core.user_roles (user_id, role_code) VALUES (@id, @role)", connection);
            command.Parameters.AddWithValue("id", foreman.Id);
            command.Parameters.AddWithValue("role", RoleCodes.Admin);
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }

        await harness.ReloadAsync();

        UserInfo both = harness.Cache.FindById(foreman.Id)!;
        Assert.Equal([RoleCodes.Foreman, RoleCodes.Admin], both.Roles);
        Assert.True(both.IsAdmin);
        Assert.True(both.IsForeman);
    }

    /// <summary>
    /// The panel's roles field sets them exactly (owner's decision 2026-09-28). A role taken away keeps its row — the
    /// table forbids deleting — with the moment and the administrator, and giving it back clears both.
    /// </summary>
    [DatabaseFact]
    public async Task RolesAreSetExactlyAndATakenRoleKeepsItsRowAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(RolesAreSetExactlyAndATakenRoleKeepsItsRowAsync));

        UserInfo admin = (await harness.Users.CreateAsync(new NewUser("Олена Адмін", "0671112233", RoleCodes.Admin), actorUserId: null)).Value;
        UserInfo person = (await harness.Users.CreateAsync(new NewUser("Петро Прораб", "0501234567", RoleCodes.Foreman), actorUserId: admin.Id)).Value;

        Result<UserInfo> both = await harness.Users.SetRolesAsync(person.Id, [RoleCodes.Office, RoleCodes.Foreman], actorUserId: admin.Id);
        Assert.Equal([RoleCodes.Foreman, RoleCodes.Office], both.Value.Roles);

        Result<UserInfo> office = await harness.Users.SetRolesAsync(person.Id, [RoleCodes.Office], actorUserId: admin.Id);
        Assert.Equal([RoleCodes.Office], office.Value.Roles);
        Assert.False(harness.Cache.FindById(person.Id)!.IsForeman);
        Assert.Equal(
            [("foreman", true, (long?)admin.Id), ("office", false, null)],
            await RoleRowsAsync(harness, person.Id));

        Result<UserInfo> back = await harness.Users.SetRolesAsync(person.Id, [RoleCodes.Foreman, RoleCodes.Office], actorUserId: admin.Id);
        Assert.Equal([RoleCodes.Foreman, RoleCodes.Office], back.Value.Roles);
        Assert.Equal(
            [("foreman", false, (long?)null), ("office", false, null)],
            await RoleRowsAsync(harness, person.Id));

        await using CoreDbContext context = harness.CreateOwnerContext();
        List<string?> details = await context.AuditLog.Where(entry => entry.Action == "users.set_roles").OrderBy(entry => entry.Id)
            .Select(entry => entry.Details).ToListAsync(CancellationToken.None);
        Assert.Equal(3, details.Count);
        using System.Text.Json.JsonDocument taken = System.Text.Json.JsonDocument.Parse(details[1]!);
        Assert.Equal("office", taken.RootElement.GetProperty("roles").GetString());
        Assert.Equal("foreman", taken.RootElement.GetProperty("removed").GetString());
    }

    /// <summary>
    /// The two things nobody does to themselves: take away their own admin role, or switch themselves off — either
    /// leaves them outside the panel they would need to undo it. Another administrator can; nobody is left roleless.
    /// </summary>
    [DatabaseFact]
    public async Task AnAdministratorCannotLockThemselvesOutAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(AnAdministratorCannotLockThemselvesOutAsync));

        UserInfo owner = (await harness.Users.CreateAsync(new NewUser("Олена Адмін", "0671112233", RoleCodes.Admin), actorUserId: null)).Value;
        UserInfo second = (await harness.Users.CreateAsync(new NewUser("Іван Адмін", "0672223344", RoleCodes.Admin), actorUserId: owner.Id)).Value;

        Result<UserInfo> dropped = await harness.Users.SetRolesAsync(owner.Id, [RoleCodes.Foreman], actorUserId: owner.Id);
        Assert.Equal(MasterDataErrors.CannotDropOwnAdmin, dropped.Error!.Code);

        Result<UserInfo> off = await harness.Users.SetActiveAsync(owner.Id, false, actorUserId: owner.Id);
        Assert.Equal(MasterDataErrors.CannotDisableSelf, off.Error!.Code);

        Result<UserInfo> none = await harness.Users.SetRolesAsync(second.Id, [], actorUserId: owner.Id);
        Assert.Equal(MasterDataErrors.RolesEmpty, none.Error!.Code);
        Assert.Equal(RoleCodes.Admin, Assert.Single(harness.Cache.FindById(owner.Id)!.Roles));

        // Everything else about their own roles is theirs to change: the owner becomes a foreman and an estimator too.
        Result<UserInfo> more = await harness.Users.SetRolesAsync(owner.Id, [RoleCodes.Admin, RoleCodes.Foreman, RoleCodes.Office], actorUserId: owner.Id);
        Assert.Equal([RoleCodes.Foreman, RoleCodes.Office, RoleCodes.Admin], more.Value.Roles);

        // And another administrator may do what the owner may not do to themselves.
        Assert.True((await harness.Users.SetRolesAsync(owner.Id, [RoleCodes.Foreman], actorUserId: second.Id)).IsSuccess);
        Assert.True((await harness.Users.SetActiveAsync(owner.Id, false, actorUserId: second.Id)).IsSuccess);
        Assert.False(harness.Cache.FindById(owner.Id)!.IsActive);
    }

    /// <summary>
    /// «Усі об'єкти» reaches every active object, the ones created afterwards included, and is not an assignment to
    /// each: the site's own list of people (reminders, the object card) does not grow by everybody who may work there.
    /// </summary>
    [DatabaseFact]
    public async Task AllObjectsReachesEveryObjectWithoutBeingAssignedToOneAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(AllObjectsReachesEveryObjectWithoutBeingAssignedToOneAsync));

        ObjectInfo son = (await harness.Objects.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: null)).Value;
        UserInfo office = (await harness.Users.CreateAsync(new NewUser("Марія Кошторисник", "0503334455") { Roles = [RoleCodes.Office], AllObjects = true }, actorUserId: null)).Value;
        UserInfo foreman = (await harness.Users.CreateAsync(new NewUser("Петро Прораб", "0501234567", RoleCodes.Foreman, ObjectIds: [son.Id]), actorUserId: null)).Value;
        ObjectInfo later = (await harness.Objects.CreateAsync(new NewObject("LYP", "Липки"), actorUserId: null)).Value;

        Assert.True(office.AllObjects);
        Assert.Equal([later.Id, son.Id], harness.ObjectDirectory.ForUser(office.Id).Select(static item => item.Id));
        Assert.True(harness.Cache.FindById(office.Id)!.CanUseObject(later.Id));
        Assert.False(harness.Cache.FindById(office.Id)!.IsAssignedTo(son.Id));
        Assert.Equal([foreman.Id], harness.UserDirectory.AssignedTo(son.Id).Select(static person => person.Id));
        Assert.Empty(harness.UserDirectory.AssignedTo(later.Id));

        // Switched off, the person is back to what they were assigned: nothing, here.
        Result<UserInfo> off = await harness.Users.SetAllObjectsAsync(office.Id, false, actorUserId: null);
        Assert.False(off.Value.AllObjects);
        Assert.Empty(harness.ObjectDirectory.ForUser(office.Id));
    }

    /// <summary>A contact card sent to the panel carries the account; an account bound to somebody is not bound twice.</summary>
    [DatabaseFact]
    public async Task ATelegramAccountBelongsToOnePersonAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(ATelegramAccountBelongsToOnePersonAsync));

        UserInfo first = (await harness.Users.CreateAsync(new NewUser("Петро Прораб", "0501234567", RoleCodes.Foreman, TelegramUserId: 555001), actorUserId: null)).Value;
        Result<UserInfo> twin = await harness.Users.CreateAsync(new NewUser("Інший Петро", "0509876543", RoleCodes.Foreman, TelegramUserId: 555001), actorUserId: null);

        Assert.Equal(555001, first.TelegramUserId);
        Assert.Equal(MasterDataErrors.TelegramTaken, twin.Error!.Code);
        Assert.Single(harness.UserDirectory.All());
    }

    /// <summary>
    /// An object's name is unique the way people read names — case and repeated spaces aside — on creation and on
    /// renaming alike, the archive included (owner's request 2026-09-28). Renaming to its own name in other letters is not a clash.
    /// </summary>
    [DatabaseFact]
    public async Task ASecondObjectWithTheSameNameIsRefusedAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(ASecondObjectWithTheSameNameIsRefusedAsync));

        ObjectInfo lypky = (await harness.Objects.CreateAsync(new NewObject("LYP", "ЖК Липки"), actorUserId: null)).Value;
        ObjectInfo son = (await harness.Objects.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: null)).Value;
        await harness.Objects.SetStatusAsync(son.Id, ObjectStatuses.Archived, actorUserId: null);

        Assert.Equal(MasterDataErrors.ObjectNameTaken, (await harness.Objects.CreateAsync(new NewObject("LYP-2", "жк  липки "), actorUserId: null)).Error!.Code);
        Assert.Equal(MasterDataErrors.ObjectNameTaken, (await harness.Objects.CreateAsync(new NewObject("SON-2", "СОНЯШНИК"), actorUserId: null)).Error!.Code);
        Assert.Equal(MasterDataErrors.ObjectNameTaken, (await harness.Objects.UpdateAsync(lypky.Id, new ObjectEdit(Name: "Соняшник"), actorUserId: null)).Error!.Code);

        Result<ObjectInfo> sameInCapitals = await harness.Objects.UpdateAsync(lypky.Id, new ObjectEdit(Name: "ЖК ЛИПКИ"), actorUserId: null);
        Assert.Equal("ЖК ЛИПКИ", sameInCapitals.Value.Name);

        // The import finds a project by the same comparison, so a sheet with doubled spaces does not make a twin.
        Assert.Equal(lypky.Id, harness.ObjectDirectory.FindByName("жк   липки")!.Id);
    }

    /// <summary>The configured owner is an administrator whatever happened in the panel: a start gives a revoked role back.</summary>
    [DatabaseFact]
    public async Task TheSeededAdministratorGetsARevokedRoleBackOnTheNextStartAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(TheSeededAdministratorGetsARevokedRoleBackOnTheNextStartAsync),
            seed => seed.FirstAdmin = new FirstAdminOptions { FullName = "Власник", Phone = "0671112233", TelegramUserId = 777001 });

        UserInfo owner = harness.Cache.FindByPhone("0671112233")!;
        UserInfo other = (await harness.Users.CreateAsync(new NewUser("Іван Адмін", "0672223344", RoleCodes.Admin), actorUserId: owner.Id)).Value;
        await harness.Users.SetRolesAsync(owner.Id, [RoleCodes.Office], actorUserId: other.Id);
        Assert.False(harness.Cache.FindById(owner.Id)!.IsAdmin);

        await harness.Services.GetRequiredService<DatabaseMigrator>().SeedAsync(CancellationToken.None);
        await harness.ReloadAsync();

        Assert.Equal([RoleCodes.Office, RoleCodes.Admin], harness.Cache.FindById(owner.Id)!.Roles);
        Assert.Equal([("admin", false, (long?)null), ("office", false, null)], await RoleRowsAsync(harness, owner.Id));
    }

    /// <summary>
    /// The owner changes his own number, name and language on his card (2026-09-28). The next start finds him by his
    /// Telegram account, not by the number in the configuration: no second owner is made of the old number — the start
    /// would have failed making one, on the account he is bound to — his card stays as he set it, and whoever has the
    /// old number since is not made an administrator by having it.
    /// </summary>
    [DatabaseFact]
    public async Task TheOwnerIsFoundByHisAccountOnceHeHasChangedHisNumberAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(TheOwnerIsFoundByHisAccountOnceHeHasChangedHisNumberAsync),
            seed => seed.FirstAdmin = new FirstAdminOptions { FullName = "Власник", Phone = "0671112233", TelegramUserId = 777001 });

        UserInfo owner = harness.Cache.FindByPhone("0671112233")!;
        Result<UserInfo> edited = await harness.Users.UpdateAsync(
            owner.Id,
            new UserEdit(FullName: "Власник Новий", Language: Languages.English, Phone: "0679998877"),
            actorUserId: owner.Id);
        Assert.True(edited.IsSuccess);
        UserInfo heir = (await harness.Users.CreateAsync(new NewUser("Петро Прораб", "0671112233", RoleCodes.Foreman), actorUserId: owner.Id)).Value;

        await harness.Services.GetRequiredService<DatabaseMigrator>().SeedAsync(CancellationToken.None);
        await harness.ReloadAsync();

        Assert.Equal(2, harness.UserDirectory.All().Count);
        UserInfo seeded = harness.Cache.FindById(owner.Id)!;
        Assert.Equal(
            ("Власник Новий", "+380679998877", Languages.English, (long?)777001, true),
            (seeded.FullName, seeded.Phone, seeded.Language, seeded.TelegramUserId, seeded.IsAdmin));
        UserInfo stranger = harness.Cache.FindById(heir.Id)!;
        Assert.Equal([RoleCodes.Foreman], stranger.Roles);
        Assert.Null(stranger.TelegramUserId);
    }

    /// <summary>The phone is the identity: one number, one person.</summary>
    [DatabaseFact]
    public async Task TheSamePhoneCannotBeGivenToTwoPeopleAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(TheSamePhoneCannotBeGivenToTwoPeopleAsync));

        await harness.Users.CreateAsync(new NewUser("Петро Прораб", "+380501234567"), actorUserId: null);
        Result<UserInfo> twin = await harness.Users.CreateAsync(new NewUser("Інший Петро", "0501234567"), actorUserId: null);

        Assert.False(twin.IsSuccess);
        Assert.Equal(MasterDataErrors.PhoneTaken, twin.Error!.Code);
    }

    /// <summary>
    /// A person whose account is known (Telegram's picker, 2026-10-06) needs no phone: the account is the identity.
    /// Without either there is nobody to find, and the row is refused; the phone can be added from the card later
    /// and then counts as any other phone.
    /// </summary>
    [DatabaseFact]
    public async Task APersonWithAKnownAccountNeedsNoPhoneAndOneWithNeitherIsRefusedAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(APersonWithAKnownAccountNeedsNoPhoneAndOneWithNeitherIsRefusedAsync));

        UserInfo picked = (await harness.Users.CreateAsync(
            new NewUser("Олег Новак", null, RoleCodes.Foreman, TelegramUserId: 4242) { TelegramUsername = "oleh" },
            actorUserId: null)).Value;
        Assert.Null(picked.Phone);
        Assert.Equal((4242L, "oleh"), (picked.TelegramUserId, picked.TelegramUsername));
        Assert.Equal(picked.Id, harness.Cache.FindByTelegramUserId(4242)!.Id);
        Assert.Null(harness.Cache.FindByPhone("+380501234567"));

        Result<UserInfo> nobody = await harness.Users.CreateAsync(new NewUser("Ніхто", null, RoleCodes.Foreman), actorUserId: null);
        Assert.False(nobody.IsSuccess);
        Assert.Equal(MasterDataErrors.PhoneInvalid, nobody.Error!.Code);

        // The same account twice is one person; a phone given later binds the row like any other.
        Result<UserInfo> twin = await harness.Users.CreateAsync(new NewUser("Олег Двічі", null, RoleCodes.Foreman, TelegramUserId: 4242), actorUserId: null);
        Assert.Equal(MasterDataErrors.TelegramTaken, twin.Error!.Code);
        UserInfo withPhone = (await harness.Users.UpdateAsync(picked.Id, new UserEdit(Phone: "0501234567"), actorUserId: null)).Value;
        Assert.Equal("+380501234567", withPhone.Phone);
        Assert.Equal(picked.Id, harness.Cache.FindByPhone("+380501234567")!.Id);
    }

    /// <summary>Every spelling of the number finds the same person, because it is stored normalised.</summary>
    [DatabaseFact]
    public async Task APersonIsFoundByEverySpellingOfTheirNumberAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(APersonIsFoundByEverySpellingOfTheirNumberAsync));

        UserInfo person = (await harness.Users.CreateAsync(new NewUser("Петро Прораб", "+38 (050) 123-45-67"), actorUserId: null)).Value;

        Assert.Equal("+380501234567", person.Phone);
        Assert.Equal(person.Id, harness.Cache.FindByPhone("0501234567")!.Id);
        Assert.Equal(person.Id, harness.Cache.FindByPhone("380501234567")!.Id);
    }

    /// <summary>A05: the first administrator exists before anybody can add one, and a second start changes nothing.</summary>
    [DatabaseFact]
    public async Task TheFirstAdministratorIsSeededFromConfigurationAndReSeedingChangesNothingAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(TheFirstAdministratorIsSeededFromConfigurationAndReSeedingChangesNothingAsync),
            seed => seed.FirstAdmin = new FirstAdminOptions { FullName = "Власник", Phone = "0671112233", TelegramUserId = 777001 });

        UserInfo owner = harness.Cache.FindByPhone("+380671112233")!;
        Assert.Equal("Власник", owner.FullName);
        Assert.Equal(777001, owner.TelegramUserId);
        Assert.Equal([RoleCodes.Admin], owner.Roles);

        await harness.Services.GetRequiredService<DatabaseMigrator>().SeedAsync(CancellationToken.None);
        await harness.ReloadAsync();

        Assert.Single(harness.UserDirectory.All());
        Assert.Equal(owner.Id, harness.Cache.FindByPhone("+380671112233")!.Id);
    }

    /// <summary>A05: without the configuration the seeder writes nobody — a shared installation is not somebody's admin.</summary>
    [DatabaseFact]
    public async Task WithoutTheConfigurationNoAdministratorIsSeededAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(WithoutTheConfigurationNoAdministratorIsSeededAsync));

        Assert.Empty(harness.UserDirectory.All());
        Assert.Equal(RoleCodes.All.Count, await CountAsync(harness, "SELECT count(*) FROM core.roles"));
    }

    /// <summary>A05: the settings catalogue is seeded whole, and a value an admin changed survives the next start.</summary>
    [DatabaseFact]
    public async Task TheSettingsCatalogueIsSeededAndAnAdminValueSurvivesReSeedingAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(TheSettingsCatalogueIsSeededAndAnAdminValueSurvivesReSeedingAsync));

        Assert.Equal(SettingsCatalogue.All.Count, harness.Settings.All().Count);
        Assert.Equal(30, harness.Settings.Resolve<int>("draft.idle_minutes"));

        await harness.SettingsAdministration.SetGlobalAsync("draft.idle_minutes", "45", actorUserId: null);
        await harness.Services.GetRequiredService<DatabaseMigrator>().SeedAsync(CancellationToken.None);
        await harness.ReloadAsync();

        Assert.Equal(45, harness.Settings.Resolve<int>("draft.idle_minutes"));
    }

    /// <summary>A06: every mutation through the services is attributable afterwards.</summary>
    [DatabaseFact]
    public async Task EveryMutationWritesAnAuditRowAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(EveryMutationWritesAnAuditRowAsync));

        UserInfo admin = (await harness.Users.CreateAsync(new NewUser("Олена Адмін", "0671112233", RoleCodes.Admin), actorUserId: null)).Value;
        UserInfo person = (await harness.Users.CreateAsync(new NewUser("Петро Прораб", "0501234567", RoleCodes.Foreman), actorUserId: admin.Id)).Value;
        ObjectInfo site = (await harness.Objects.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: admin.Id)).Value;
        await harness.Users.AssignObjectsAsync(person.Id, [site.Id], actorUserId: admin.Id);
        await harness.Users.SetRolesAsync(person.Id, [RoleCodes.Foreman, RoleCodes.Office], actorUserId: admin.Id);
        await harness.Users.SetAllObjectsAsync(person.Id, true, actorUserId: admin.Id);
        await harness.Users.SetActiveAsync(person.Id, false, actorUserId: admin.Id);
        await harness.Objects.SetStatusAsync(site.Id, ObjectStatuses.Archived, actorUserId: admin.Id);
        await harness.SettingsAdministration.SetGlobalAsync("draft.idle_minutes", "45", actorUserId: admin.Id);
        await harness.SettingsAdministration.SetOverrideAsync("confirm.staffing", SettingScopes.ObjectScope, site.Id, "false", actorUserId: admin.Id);

        await using CoreDbContext context = harness.CreateOwnerContext();
        List<string> actions = await context.AuditLog.OrderBy(entry => entry.Id).Select(entry => entry.Action).ToListAsync(CancellationToken.None);

        Assert.Equal(
            [
                "users.create", "users.create", "objects.create", "users.assign_objects", "users.set_roles", "users.all_objects",
                "users.deactivate", "objects.archive", "settings.set", "settings.override.set",
            ],
            actions);
        Assert.All(
            await context.AuditLog.OrderBy(entry => entry.Id).Skip(1).Select(entry => entry.ActorUserId).ToListAsync(CancellationToken.None),
            actor => Assert.Equal(admin.Id, actor));
    }

    /// <summary>
    /// The review pass before part 21 (plan/24 §4): <c>core.user_objects</c> is the one business table the
    /// application is allowed to delete from, and the reason it is allowed to is that "the audit trail keeps the
    /// history". So the row that records a reassignment has to say what *went*, not only what is left — otherwise
    /// the history is something a reader reconstructs by diffing two rows, which is not the same claim.
    /// </summary>
    [DatabaseFact]
    public async Task TakingAnObjectAwayIsWrittenDownAndNotJustImpliedAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(TakingAnObjectAwayIsWrittenDownAndNotJustImpliedAsync));

        UserInfo person = (await harness.Users.CreateAsync(new NewUser("Петро Прораб", "0501234567", RoleCodes.Foreman), actorUserId: null)).Value;
        ObjectInfo son = (await harness.Objects.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: null)).Value;
        ObjectInfo vys = (await harness.Objects.CreateAsync(new NewObject("VYS", "Вишневий"), actorUserId: null)).Value;

        await harness.Users.AssignObjectsAsync(person.Id, [son.Id], actorUserId: null);
        await harness.Users.AssignObjectsAsync(person.Id, [vys.Id], actorUserId: null);

        await using CoreDbContext context = harness.CreateOwnerContext();
        AuditLogEntry last = await context.AuditLog
            .Where(entry => entry.Action == "users.assign_objects")
            .OrderByDescending(entry => entry.Id)
            .FirstAsync(CancellationToken.None);

        // Parsed rather than matched as text: the column is jsonb, which re-orders the keys and re-spaces them.
        using System.Text.Json.JsonDocument details = System.Text.Json.JsonDocument.Parse(last.Details!);
        Assert.Equal(son.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), details.RootElement.GetProperty("removed").GetString());
        Assert.Equal(vys.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), details.RootElement.GetProperty("added").GetString());

        // And the link really is gone, which is what made the audit row the only record of it.
        Assert.Equal([vys.Id], harness.UserDirectory.FindById(person.Id)!.ObjectIds);
    }

    /// <summary>A06: <c>core.fn_forbid_delete()</c> refuses a delete even to the owner — the trail cannot be trimmed.</summary>
    [DatabaseTheory]
    [InlineData("users")]
    [InlineData("objects")]
    [InlineData("roles")]
    [InlineData("user_roles")]
    [InlineData("settings")]
    [InlineData("setting_overrides")]
    [InlineData("audit_log")]
    public async Task BusinessRowsCannotBeDeletedAsync(string table)
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync($"{nameof(BusinessRowsCannotBeDeletedAsync)}_{table}");

        UserInfo person = (await harness.Users.CreateAsync(new NewUser("Петро Прораб", "0501234567", RoleCodes.Foreman), actorUserId: null)).Value;
        ObjectInfo site = (await harness.Objects.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: person.Id)).Value;
        await harness.SettingsAdministration.SetOverrideAsync("confirm.staffing", SettingScopes.ObjectScope, site.Id, "false", actorUserId: person.Id);

        // The trigger fires per row, so every guarded table must hold one for the test to mean anything.
        await using NpgsqlConnection connection = await harness.OpenOwnerAsync();
        await using NpgsqlCommand command = new($"DELETE FROM core.{table}", connection);
        PostgresException failure = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(CancellationToken.None));

        Assert.Equal("IBK01", failure.SqlState);
    }

    /// <summary>The one table the application may delete from: a foreman leaves a site (plan/05 §4).</summary>
    [DatabaseFact]
    public async Task AnAssignmentCanBeTakenAwayAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(AnAssignmentCanBeTakenAwayAsync));

        UserInfo person = (await harness.Users.CreateAsync(new NewUser("Петро Прораб", "0501234567", RoleCodes.Foreman), actorUserId: null)).Value;
        ObjectInfo site = (await harness.Objects.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: null)).Value;

        await harness.Users.AssignObjectsAsync(person.Id, [site.Id], actorUserId: null);
        Assert.Equal([site.Id], harness.Cache.FindById(person.Id)!.ObjectIds);

        await harness.Users.AssignObjectsAsync(person.Id, [], actorUserId: null);
        Assert.Empty(harness.Cache.FindById(person.Id)!.ObjectIds);
        Assert.NotNull(harness.Cache.FindById(person.Id));
    }

    /// <summary>An archived object leaves the pickers and stays in the master list (plan/05 §4).</summary>
    [DatabaseFact]
    public async Task AnArchivedObjectLeavesThePickersAndStaysInTheListAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(AnArchivedObjectLeavesThePickersAndStaysInTheListAsync));

        ObjectInfo site = (await harness.Objects.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: null)).Value;
        await harness.Objects.SetStatusAsync(site.Id, ObjectStatuses.Archived, actorUserId: null);

        Assert.Empty(harness.Cache.Active());
        Assert.Single(harness.ObjectDirectory.All());
        Assert.False(harness.ObjectDirectory.FindById(site.Id)!.IsActive);
    }

    /// <summary>Request numbers are consumed one at a time, even when two handlers ask at once (part 16 depends on it).</summary>
    [DatabaseFact]
    public async Task RequestNumbersAreHandedOutWithoutGapsOrRepeatsAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(RequestNumbersAreHandedOutWithoutGapsOrRepeatsAsync));

        ObjectInfo site = (await harness.Objects.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: null)).Value;
        int[] numbers = await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ => (await harness.Objects.NextRequestNumberAsync(site.Id)).Value));

        Assert.Equal(Enumerable.Range(1, 20), numbers.Order());
    }

    /// <summary>Every role row of a person — the revoked ones too — as (role, revoked, revoked by), by role code.</summary>
    private static async Task<List<(string Role, bool Revoked, long? RevokedBy)>> RoleRowsAsync(MasterDataHarness harness, long userId)
    {
        await using NpgsqlConnection connection = await harness.OpenOwnerAsync();
        await using NpgsqlCommand command = new(
            "SELECT role_code, revoked_at IS NOT NULL, revoked_by FROM core.user_roles WHERE user_id = @id ORDER BY role_code", connection);
        command.Parameters.AddWithValue("id", userId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(CancellationToken.None);
        List<(string, bool, long?)> rows = [];
        while (await reader.ReadAsync(CancellationToken.None))
        {
            rows.Add((reader.GetString(0), reader.GetBoolean(1), await reader.IsDBNullAsync(2, CancellationToken.None) ? null : reader.GetInt64(2)));
        }

        return rows;
    }

    private static async Task<long> CountAsync(MasterDataHarness harness, string sql)
    {
        await using NpgsqlConnection connection = await harness.OpenOwnerAsync();
        await using NpgsqlCommand command = new(sql, connection);
        return (long)(await command.ExecuteScalarAsync(CancellationToken.None))!;
    }
}
