using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Core.Tests.Conversation;

/// <summary>
/// How somebody the bot has never seen becomes somebody it can serve (plan/08 §4, A05), and what language they are
/// served in before anybody knows who they are (A06). Onboarding is the one screen a stranger can reach, so it is also
/// the one place where saying too much would leak the directory — that is asserted here as carefully as the happy path.
/// </summary>
public sealed class OnboardingTests
{
    private const long Stranger = 777;

    private const string StrangerPhone = "+380671112233";

    /// <summary>A05: a known number binds the account, and the first screen after it is the menu.</summary>
    [DatabaseFact]
    public async Task AKnownNumberBindsTheAccountAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(AKnownNumberBindsTheAccountAsync));
        UserInfo waiting = await chat.AddPersonAsync("Іван Новий", StrangerPhone, RoleCodes.Foreman);
        Assert.Null(waiting.TelegramUserId);

        // Anything at all from an account nobody knows is answered with the one question onboarding has.
        await chat.StrangerAsync("привіт", Stranger);
        Assert.Contains(chat.Text("onboarding.contact.what"), chat.Last, StringComparison.Ordinal);
        Assert.True(chat.Keyboard!.RequestContact);

        await chat.StrangerContactAsync(StrangerPhone, Stranger, owner: Stranger);

        UserInfo bound = chat.Platform.UserDirectory.FindById(waiting.Id)!;
        Assert.Equal(Stranger, bound.TelegramUserId);
        Assert.Contains(chat.Text("onboarding.welcome", bound.FullName), chat.Last, StringComparison.Ordinal);
        Assert.Contains(chat.Text("legend"), chat.Last, StringComparison.Ordinal);
        Assert.Contains(DemoFlow.Menu, chat.Buttons);
    }

    /// <summary>A05: somebody else's contact card is refused — binding it would hand one foreman another one's records.</summary>
    [DatabaseFact]
    public async Task SomebodyElsesContactIsRefusedAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(SomebodyElsesContactIsRefusedAsync));
        UserInfo waiting = await chat.AddPersonAsync("Іван Новий", StrangerPhone, RoleCodes.Foreman);

        // The number is a real one; the card simply is not this account's.
        await chat.StrangerContactAsync(StrangerPhone, Stranger, owner: 999);

        Assert.Contains(chat.Text("onboarding.foreign_contact"), chat.Last, StringComparison.Ordinal);
        Assert.Contains(chat.Text("onboarding.contact.what"), chat.Last, StringComparison.Ordinal);
        Assert.Null(chat.Platform.UserDirectory.FindById(waiting.Id)!.TelegramUserId);
    }

    /// <summary>A05: an unknown number learns that there is an admin, and nothing whatsoever about the directory.</summary>
    [DatabaseFact]
    public async Task AnUnknownNumberIsSentToAnAdminAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(AnUnknownNumberIsSentToAnAdminAsync));
        UserInfo admin = await chat.AddPersonAsync("Оксана Адмін", "+380441234567", RoleCodes.Admin, telegramUserId: 4242);

        await chat.StrangerContactAsync("+380999999999", Stranger, owner: Stranger);

        Assert.Contains(chat.Text("onboarding.unknown_phone"), chat.Last, StringComparison.Ordinal);
        Assert.Contains(admin.FullName, chat.Last, StringComparison.Ordinal);

        // Not a word about who is in the list — not the foreman's name, not his number.
        Assert.DoesNotContain(chat.User.FullName, chat.Last, StringComparison.Ordinal);
        Assert.DoesNotContain(ConversationHarness.Phone, chat.Last, StringComparison.Ordinal);
    }

    /// <summary>
    /// plan/05 §4, plan/08 §4: <c>admin.contact_user_ids</c> narrows who a stranger is pointed at. The setting was
    /// catalogued in part 05 and read by nobody until part 21's review; a list of every administrator is not the
    /// answer when one of them is the person who handles new phones. It is read leniently, because an administrator
    /// types it: an id that is not an administrator is skipped, a list that names nobody means everybody.
    /// </summary>
    [DatabaseFact]
    public async Task TheContactListNarrowsWhoAStrangerIsSentToAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(TheContactListNarrowsWhoAStrangerIsSentToAsync));
        UserInfo first = await chat.AddPersonAsync("Оксана Адмін", "+380441234567", RoleCodes.Admin, telegramUserId: 4242);
        UserInfo second = await chat.AddPersonAsync("Богдан Адмін", "+380441234568", RoleCodes.Admin, telegramUserId: 4243);

        await chat.Platform.SettingsAdministration.SetGlobalAsync(
            Onboarding.ContactsSetting,
            $"[{second.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)}, 999999, \"x\"]",
            actorUserId: null);
        await chat.ReloadAsync();

        await chat.StrangerContactAsync("+380999999999", Stranger, owner: Stranger);
        Assert.Contains(second.FullName, chat.Last, StringComparison.Ordinal);
        Assert.DoesNotContain(first.FullName, chat.Last, StringComparison.Ordinal);

        // A list that points at nobody who could answer falls back to everybody, not to an empty screen.
        await chat.Platform.SettingsAdministration.SetGlobalAsync(Onboarding.ContactsSetting, "[999999]", actorUserId: null);
        await chat.ReloadAsync();

        await chat.StrangerContactAsync("+380999999998", Stranger, owner: Stranger);
        Assert.Contains(first.FullName, chat.Last, StringComparison.Ordinal);
        Assert.Contains(second.FullName, chat.Last, StringComparison.Ordinal);
    }

    /// <summary>A05: a person an admin switched off is told the same thing, and stays switched off.</summary>
    [DatabaseFact]
    public async Task ADeactivatedPersonIsNotBoundAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(ADeactivatedPersonIsNotBoundAsync));
        UserInfo waiting = await chat.AddPersonAsync("Іван Новий", StrangerPhone, RoleCodes.Foreman);
        await chat.Users.SetActiveAsync(waiting.Id, isActive: false, actorUserId: null);
        await chat.ReloadAsync();

        await chat.StrangerContactAsync(StrangerPhone, Stranger, owner: Stranger);

        Assert.Contains(chat.Text("onboarding.unknown_phone"), chat.Last, StringComparison.Ordinal);
        Assert.Null(chat.Platform.UserDirectory.FindById(waiting.Id)!.TelegramUserId);
    }

    /// <summary>A06: a stranger is served in the language their client reports, and in Ukrainian when it is one we have no texts for.</summary>
    [DatabaseFact]
    public async Task AStrangerIsServedInTheLanguageTheirPhoneReportsAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(AStrangerIsServedInTheLanguageTheirPhoneReportsAsync));

        await chat.StrangerAsync("привет", Stranger, language: "ru-RU");
        Assert.Contains(chat.Platform.Texts.Resolve("onboarding.contact.what", Languages.Russian), chat.Last, StringComparison.Ordinal);

        await chat.StrangerAsync("hallo", Stranger, language: "de");
        Assert.Contains(chat.Text("onboarding.contact.what"), chat.Last, StringComparison.Ordinal);

        await chat.StrangerAsync("hello", Stranger, language: null);
        Assert.Contains(chat.Text("onboarding.contact.what"), chat.Last, StringComparison.Ordinal);
    }

    /// <summary>A06: the language the account was bound with is the language it keeps.</summary>
    [DatabaseFact]
    public async Task TheLanguageOfTheFirstMessageIsTheOneTheAccountKeepsAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(TheLanguageOfTheFirstMessageIsTheOneTheAccountKeepsAsync));
        UserInfo waiting = await chat.AddPersonAsync("Іван Новий", StrangerPhone, RoleCodes.Foreman);

        await chat.StrangerContactAsync(StrangerPhone, Stranger, owner: Stranger, language: "en-GB");

        Assert.Equal(Languages.English, chat.Platform.UserDirectory.FindById(waiting.Id)!.Language);
        Assert.Contains(chat.Platform.Texts.Resolve("menu.what", Languages.English, "Іван Новий"), chat.Last, StringComparison.Ordinal);
    }
}
