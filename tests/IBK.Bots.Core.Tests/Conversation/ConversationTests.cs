using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Ui;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.Tests.Conversation;

/// <summary>
/// The conversation as a person experiences it (plan/08 §7): a flow from the menu to the record and everything that
/// can be done wrong on the way (A01), a process that dies in the middle of one (A02), the confirmation policy (A04)
/// and the three languages (A06). Every one of them goes through the real engine, the real draft table and a fake
/// Telegram, so what the test reads is what a foreman would read.
/// </summary>
public sealed class ConversationTests
{
    /// <summary>A01: object → date → text → confirmation, and the record at the end of it.</summary>
    [DatabaseFact]
    public async Task AFlowRunsFromTheMenuToTheRecordAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(AFlowRunsFromTheMenuToTheRecordAsync), sites: 2);

        // The menu offers the flow, and nothing is in progress yet.
        await chat.SendAsync("/start");
        Assert.Contains(chat.Text("menu.what", chat.User.FullName), chat.Last, StringComparison.Ordinal);
        Assert.Contains(DemoFlow.Menu, chat.Buttons);

        await chat.SendAsync(DemoFlow.Menu);
        Assert.Contains(chat.Text("object.what"), chat.Last, StringComparison.Ordinal);
        Assert.Contains(chat.Site.Name, chat.Buttons);

        // Typed text where a button belongs: one line that says so, and the same screen again (UI_KIT §1.4).
        await chat.SendAsync("Сонячний, будь ласка");
        Assert.Contains(chat.Text("hint.buttons_only"), chat.Last, StringComparison.Ordinal);
        Assert.Contains(chat.Text("object.what"), chat.Last, StringComparison.Ordinal);

        await chat.SendAsync(chat.Site.Name);
        Assert.Contains(chat.Text("date.what"), chat.Last, StringComparison.Ordinal);
        Assert.Equal(chat.Site.Id, (await chat.DraftAsync())!.Draft.ObjectId);

        await chat.SendAsync(chat.Text("date.today", Formats.Day(Formats.Today(chat.Clock))));
        Assert.Contains(DemoFlow.TextPrompt, chat.Last, StringComparison.Ordinal);

        // A photo where text belongs gets the same treatment: named, and the step is still there.
        await chat.PhotoAsync("file-1");
        Assert.Contains(chat.Text("hint.photo_not_accepted"), chat.Last, StringComparison.Ordinal);
        Assert.Contains(DemoFlow.TextPrompt, chat.Last, StringComparison.Ordinal);

        await chat.SendAsync("12 мішків цементу 1850");
        Assert.Contains(chat.Text("confirm.what"), chat.Last, StringComparison.Ordinal);
        Assert.Contains("12 мішків цементу 1850", chat.Last, StringComparison.Ordinal);

        await chat.SendAsync(chat.Text("confirm.yes"));

        // The record names what happened and where, and the person is back in the menu with nothing half-finished.
        Assert.Contains(DemoFlow.Written, chat.Messages[^2], StringComparison.Ordinal);
        Assert.Contains(chat.Site.Name, chat.Messages[^2], StringComparison.Ordinal);
        Assert.Contains(chat.Text("menu.what", chat.User.FullName), chat.Last, StringComparison.Ordinal);
        Assert.Null(await chat.DraftAsync());
    }

    /// <summary>A01: ◀️ Назад restores the previous step with what was already filled in; 🏠 Меню clears with a note.</summary>
    [DatabaseFact]
    public async Task NavigationGoesBackWithTheDataAndOutWithANoteAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(NavigationGoesBackWithTheDataAndOutWithANoteAsync), sites: 2);
        await chat.StartFlowAsync();
        await chat.SendAsync(chat.Site.Name);
        await chat.SendAsync(chat.Text("date.today", Formats.Day(Formats.Today(chat.Clock))));
        await chat.SendAsync("перший варіант");
        Assert.Contains(chat.Text("confirm.what"), chat.Last, StringComparison.Ordinal);

        await chat.SendAsync(chat.Text("nav.back"));
        Assert.Contains(DemoFlow.TextPrompt, chat.Last, StringComparison.Ordinal);

        // What was filled in before is still there — going back is not starting again.
        DraftState draft = (await chat.DraftAsync())!;
        Assert.Equal(DemoFlow.TextStepCode, draft.StepCode);
        Assert.Equal(chat.Site.Id, draft.Draft.ObjectId);
        Assert.Equal("перший варіант", draft.Draft.Get<string>(DemoFlow.TextKey));

        await chat.SendAsync(chat.Text("nav.menu"));
        Assert.Null(await chat.DraftAsync());
        Assert.Contains(chat.Text("draft.discarded", DemoFlow.Menu), chat.Last, StringComparison.Ordinal);
    }

    /// <summary>A01: a foreman with one object is never asked which one — the step answers itself (UI_KIT §4).</summary>
    [DatabaseFact]
    public async Task TheObjectPickerSkipsItselfForAForemanWithOneObjectAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(TheObjectPickerSkipsItselfForAForemanWithOneObjectAsync));

        await chat.StartFlowAsync();

        Assert.DoesNotContain(chat.Text("object.what"), chat.Last, StringComparison.Ordinal);
        Assert.Contains(chat.Text("date.what"), chat.Last, StringComparison.Ordinal);
        Assert.Equal(chat.Site.Id, (await chat.DraftAsync())!.Draft.ObjectId);
    }

    /// <summary>
    /// A01, the common case: a foreman with one object was never asked which, so the date is the first thing they
    /// saw — and ◀️ Назад from the first thing they saw is the menu. Until part 21's third review it was the date
    /// again: the picker had been recorded as a step gone through, going back landed on it, and it answered itself
    /// forward once more. Most foremen have one object, so this was the ◀️ most of them would press first.
    /// </summary>
    [DatabaseFact]
    public async Task BackFromTheFirstQuestionLeavesTheFlowEvenWhenThePickerAnsweredItselfAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(BackFromTheFirstQuestionLeavesTheFlowEvenWhenThePickerAnsweredItselfAsync));
        await chat.StartFlowAsync();
        Assert.Contains(chat.Text("date.what"), chat.Last, StringComparison.Ordinal);

        await chat.SendAsync(chat.Text("nav.back"));

        Assert.Contains(chat.Text("draft.discarded", DemoFlow.Menu), chat.Last, StringComparison.Ordinal);
        Assert.Null(await chat.DraftAsync());

        // And from the second question, ◀️ is the first one — the picker is walked past on the way back too.
        await chat.StartFlowAsync();
        await chat.SendAsync(chat.Text("date.today", Formats.Day(Formats.Today(chat.Clock))));
        Assert.Contains(DemoFlow.TextPrompt, chat.Last, StringComparison.Ordinal);
        await chat.SendAsync(chat.Text("nav.back"));
        Assert.Contains(chat.Text("date.what"), chat.Last, StringComparison.Ordinal);
        await chat.SendAsync(chat.Text("nav.back"));
        Assert.Contains(chat.Text("draft.discarded", DemoFlow.Menu), chat.Last, StringComparison.Ordinal);
    }

    /// <summary>
    /// A01: ✏️ on the card goes back to the text, and the way back from the new card is the way there — date, then
    /// object — not the old card, the old text and only then the date. A screen is one place on the path, however
    /// many times the person comes to it.
    /// </summary>
    [DatabaseFact]
    public async Task ChangingAnAnswerDoesNotDoubleTheWayBackAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(ChangingAnAnswerDoesNotDoubleTheWayBackAsync), sites: 2);
        await chat.StartFlowAsync();
        await chat.SendAsync(chat.Site.Name);
        await chat.SendAsync(chat.Text("date.today", Formats.Day(Formats.Today(chat.Clock))));
        await chat.SendAsync("перший варіант");
        Assert.Contains(chat.Text("confirm.what"), chat.Last, StringComparison.Ordinal);

        await chat.SendAsync(chat.Text("confirm.edit"));
        Assert.Contains(DemoFlow.TextPrompt, chat.Last, StringComparison.Ordinal);
        await chat.SendAsync("другий варіант");
        Assert.Contains(chat.Text("confirm.what"), chat.Last, StringComparison.Ordinal);
        Assert.Contains("другий варіант", chat.Last, StringComparison.Ordinal);

        await chat.SendAsync(chat.Text("nav.back"));
        Assert.Contains(DemoFlow.TextPrompt, chat.Last, StringComparison.Ordinal);
        await chat.SendAsync(chat.Text("nav.back"));
        Assert.Contains(chat.Text("date.what"), chat.Last, StringComparison.Ordinal);
        await chat.SendAsync(chat.Text("nav.back"));
        Assert.Contains(chat.Text("object.what"), chat.Last, StringComparison.Ordinal);

        // The first screen has nothing behind it: the path was cut back at ✏️, not doubled.
        DraftState draft = (await chat.DraftAsync())!;
        Assert.Equal(DemoFlow.ObjectStepCode, draft.StepCode);
        Assert.Empty(draft.Stack);
    }

    /// <summary>A02: the process dies in the middle of a flow and the person carries on where they were.</summary>
    [DatabaseFact]
    public async Task AFlowSurvivesARestartAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(AFlowSurvivesARestartAsync));
        await chat.StartFlowAsync();
        await chat.SendAsync(chat.Text("date.today", Formats.Day(Formats.Today(chat.Clock))));
        Assert.Contains(DemoFlow.TextPrompt, chat.Last, StringComparison.Ordinal);

        // Everything in memory is lost; only the table remains.
        await chat.RestartAsync();

        await chat.SendAsync("після перезапуску");
        Assert.Contains(chat.Text("confirm.what"), chat.Last, StringComparison.Ordinal);
        Assert.Contains("після перезапуску", chat.Last, StringComparison.Ordinal);

        // And the object chosen before the restart is still the one the record is about.
        await chat.SendAsync(chat.Text("confirm.yes"));
        Assert.Contains(chat.Site.Name, chat.Messages[^2], StringComparison.Ordinal);
    }

    /// <summary>A04: with the policy off for one person the card is skipped, and they are told why.</summary>
    [DatabaseFact]
    public async Task TheConfirmationIsSkippedWhenTheAdminSaysSoAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(TheConfirmationIsSkippedWhenTheAdminSaysSoAsync));

        Assert.True((await chat.Settings.SetOverrideAsync(
            PolicyGate.SettingFor(DemoFlow.FlowCode),
            SettingScopes.UserScope,
            chat.User.Id,
            "false",
            actorUserId: null)).IsSuccess);

        await chat.StartFlowAsync();
        await chat.SendAsync(chat.Text("date.today", Formats.Day(Formats.Today(chat.Clock))));
        await chat.SendAsync("цемент 1850");

        // No card was ever drawn: the record is there, and the line under it says the confirmation was switched off.
        Assert.DoesNotContain(chat.Text("confirm.what"), chat.Messages[^2], StringComparison.Ordinal);
        Assert.Contains(DemoFlow.Written, chat.Messages[^2], StringComparison.Ordinal);
        Assert.Contains(chat.Text("confirm.skipped"), chat.Messages[^2], StringComparison.Ordinal);
        Assert.Null(await chat.DraftAsync());
    }

    /// <summary>A06: a keyboard still on the phone in another language is understood, not scolded.</summary>
    [DatabaseFact]
    public async Task AButtonIsUnderstoodInEveryLanguageAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(AButtonIsUnderstoodInEveryLanguageAsync), sites: 2);
        await chat.StartFlowAsync();
        await chat.SendAsync(chat.Site.Name);
        Assert.Contains(chat.Text("date.what"), chat.Last, StringComparison.Ordinal);

        // The person reads Ukrainian, but the keyboard on their screen is yesterday's English one.
        await chat.SendAsync(chat.Platform.Texts.Resolve("nav.back", Languages.English));
        Assert.Contains(chat.Text("object.what"), chat.Last, StringComparison.Ordinal);

        await chat.SendAsync(chat.Platform.Texts.Resolve("nav.menu", Languages.Russian));
        Assert.Null(await chat.DraftAsync());
    }

    /// <summary>A06: the language switch in Help changes what the person reads, from the next message on.</summary>
    [DatabaseFact]
    public async Task TheLanguageSwitchChangesWhatThePersonReadsAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(TheLanguageSwitchChangesWhatThePersonReadsAsync));

        await chat.SendAsync("/start");
        Assert.Contains("Що записуємо", chat.Last, StringComparison.Ordinal);

        // ❓ from the menu: the help text, the legend, the version that runs (part 21 — the harness's own, without an
        // image's stamps) and the three flags under it — the screen the switch lives on.
        await chat.SendAsync(chat.Text("menu.help"));
        Assert.Contains(chat.Text("help.what"), chat.Last, StringComparison.Ordinal);
        Assert.Contains(chat.Text("legend"), chat.Last, StringComparison.Ordinal);
        Assert.EndsWith(chat.Platform.Services.GetRequiredService<Screens>().Version(Languages.Ukrainian), chat.Last, StringComparison.Ordinal);
        Assert.Contains(
            chat.Telegram.Sent[^1].Message.InlineKeyboard!.Rows.SelectMany(static row => row),
            button => button.CallbackData == CoreCallbacks.Language(Languages.Russian));

        Assert.Equal(chat.Platform.Texts.Resolve("lang.changed", Languages.Russian), await chat.TapAsync(CoreCallbacks.Language(Languages.Russian)));
        Assert.Equal(Languages.Russian, chat.Platform.UserDirectory.FindById(chat.User.Id)!.Language);
        Assert.Contains("Что записываем", chat.Last, StringComparison.Ordinal);

        await chat.SendAsync("/start");
        Assert.Contains("Что записываем", chat.Last, StringComparison.Ordinal);
    }

    /// <summary>
    /// UI_KIT §3: a press from a keyboard that no longer exists is still answered. It is asserted here rather than
    /// with the dispatcher because it is the engine that made it possible to get wrong: before part 08 there was no
    /// update handler, so every unclaimed press fell through to the answer; now one has to be told to fall through.
    /// </summary>
    [DatabaseFact]
    public async Task APressFromAKeyboardThatNoLongerExistsIsAnsweredAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(APressFromAKeyboardThatNoLongerExistsIsAnsweredAsync));

        await chat.Platform.Dispatcher.AcceptAsync(
            TestUpdates.Callback("st:ok:1", ConversationHarness.Chat, ConversationHarness.Account, ConversationHarness.BotName),
            CancellationToken.None);

        for (int attempt = 0; attempt < 150 && chat.Telegram.Answered.Count == 0; attempt++)
        {
            await Task.Delay(20);
        }

        Assert.Contains(
            chat.Telegram.Answered,
            answer => answer.EndsWith(chat.Text("callback.expired"), StringComparison.Ordinal));
    }

    /// <summary>The main menu answers text and photos with the line that says where they do belong (UI_KIT §5).</summary>
    [DatabaseFact]
    public async Task TheMenuAnswersAnythingThatIsNotAButtonAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(TheMenuAnswersAnythingThatIsNotAButtonAsync));

        await chat.SendAsync("цемент 1850");
        Assert.Contains(chat.Text("menu.hint.text"), chat.Last, StringComparison.Ordinal);

        await chat.PhotoAsync("file-1");
        Assert.Contains(chat.Text("menu.hint.photo"), chat.Last, StringComparison.Ordinal);

        // Neither of them started anything: the menu is a place, not a step.
        Assert.Null(await chat.DraftAsync());
    }

    /// <summary>
    /// A step that throws half-way leaves the table's draft in force, not the cache's: the person's next message is
    /// read on the step they were on, and nothing the failed step wrote into the draft survives. Until 2026-10-02 the
    /// cache kept the half-moved draft while the row still held the previous step, and the two drifted apart until
    /// the next restart.
    /// </summary>
    [DatabaseFact]
    public async Task AStepThatThrowsLeavesTheDraftWhereTheTableHasItAsync()
    {
        int presses = 0;
        await using ConversationHarness chat = await ConversationHarness.StartAsync(
            nameof(AStepThatThrowsLeavesTheDraftWhereTheTableHasItAsync),
            complete: (context, _) =>
            {
                context.Draft.Set("poison", "x");
                if (++presses == 1)
                {
                    throw new InvalidOperationException("the record could not be written");
                }

                return Task.FromResult(new FlowResult(ProcessingStates.Done, DemoFlow.Written));
            });
        await chat.StartFlowAsync();
        await chat.SendAsync(chat.Text("date.today", Formats.Day(Formats.Today(chat.Clock))));
        await chat.SendAsync("12 мішків цементу 1850");
        Assert.Contains(chat.Text("confirm.what"), chat.Last, StringComparison.Ordinal);

        // The first ✅ fails inside the module; the harness has no boundary, so the exception reaches the test.
        await Assert.ThrowsAsync<InvalidOperationException>(() => chat.SendAsync(chat.Text("confirm.yes")));

        long botId = chat.Platform.Bots.Require(ConversationHarness.BotName);
        DraftState? cached = chat.Drafts.Peek(botId, ConversationHarness.Chat);
        Assert.NotNull(cached);
        Assert.Equal(DemoFlow.ConfirmStepCode, cached.StepCode);
        Assert.False(cached.Draft.Has("poison"));
        Assert.Equal("12 мішків цементу 1850", cached.Draft.Get<string>(DemoFlow.TextKey));

        // And the second ✅ is read on the same step and writes the record.
        await chat.SendAsync(chat.Text("confirm.yes"));
        Assert.Contains(DemoFlow.Written, chat.Messages[^2], StringComparison.Ordinal);
        Assert.Null(await chat.DraftAsync());
    }

    /// <summary>
    /// A button pressed outside any conversation counts against the module whose prefix it carries (plan/07 §4), so
    /// the dispatcher's per-module lane and the incident's module are right; until 2026-10-02 every such press was
    /// the core's.
    /// </summary>
    [DatabaseFact]
    public async Task AButtonPressedOutsideAConversationBelongsToItsPrefixesModuleAsync()
    {
        await using ConversationHarness chat = await ConversationHarness.StartAsync(nameof(AButtonPressedOutsideAConversationBelongsToItsPrefixesModuleAsync));

        Assert.Equal(
            ModuleCodes.Expenses,
            chat.Engine.ModuleFor(TestUpdates.Callback("ex:ok:1", ConversationHarness.Chat, ConversationHarness.Account, ConversationHarness.BotName)));
        Assert.Equal(
            ModuleCodes.Core,
            chat.Engine.ModuleFor(TestUpdates.Callback("ap:ok:1", ConversationHarness.Chat, ConversationHarness.Account, ConversationHarness.BotName)));
        Assert.Equal(
            ModuleCodes.Core,
            chat.Engine.ModuleFor(TestUpdates.Text("привіт", ConversationHarness.Chat, ConversationHarness.Account, ConversationHarness.BotName)));

        // Inside a conversation the draft decides, whatever the button says.
        await chat.StartFlowAsync();
        Assert.Equal(
            ModuleCodes.Expenses,
            chat.Engine.ModuleFor(TestUpdates.Callback("ap:ok:1", ConversationHarness.Chat, ConversationHarness.Account, ConversationHarness.BotName)));
    }
}
