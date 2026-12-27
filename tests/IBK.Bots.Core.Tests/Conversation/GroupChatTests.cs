using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.Tests.Conversation;

/// <summary>
/// A group is a room the bot writes to and never reads from (SECURITY §4, plan/06 §4). The monitoring group hears
/// what went wrong; nothing anybody types there is input — and in particular an administrator's remark must not
/// open the menu with its keyboard in front of everybody, which is what happened on 2026-10-19 in the log group.
/// The one exception stays: <c>/chatid</c> exists to be typed in a group.
/// </summary>
public sealed class GroupChatTests
{
    private const long GroupChat = -1001234567890;

    private const string Bot = "main";

    private const long Admin = 500;

    [DatabaseFact]
    public async Task AnAdministratorsRemarkInTheGroupOpensNothingAsync()
    {
        await using MasterDataHarness harness = await StartAsync(nameof(AnAdministratorsRemarkInTheGroupOpensNothingAsync));

        await Handle(harness, InGroup(TestUpdates.Text("Забий, тут просто чат бота", GroupChat, Admin, Bot)));
        await Handle(harness, InGroup(TestUpdates.Command("start", null, GroupChat, Admin, Bot)));

        Assert.DoesNotContain(harness.Transport!.Sent, message => message.ChatId == GroupChat);
    }

    [DatabaseFact]
    public async Task ChatIdStillAnswersInTheGroupAsync()
    {
        await using MasterDataHarness harness = await StartAsync(nameof(ChatIdStillAnswersInTheGroupAsync));

        await Handle(harness, InGroup(TestUpdates.Command(ConversationEngine.ChatIdCommand, null, GroupChat, Admin, Bot)));

        string answer = Assert.Single(harness.Transport!.Sent, message => message.ChatId == GroupChat).Message.Text;
        Assert.Contains(GroupChat.ToString(System.Globalization.CultureInfo.InvariantCulture), answer, StringComparison.Ordinal);
    }

    /// <summary>
    /// A draft the group already owns — left there by a version that did read groups — is dropped on the first
    /// message, silently; otherwise the idle sweeper would post the menu into the group when it expired.
    /// </summary>
    [DatabaseFact]
    public async Task ADraftTheGroupOwnsIsDroppedWithoutAWordAsync()
    {
        await using MasterDataHarness harness = await StartAsync(nameof(ADraftTheGroupOwnsIsDroppedWithoutAWordAsync));
        DraftStore drafts = harness.Services.GetRequiredService<DraftStore>();
        long botId = harness.Services.GetRequiredService<BotRegistry>().Require(Bot);
        await drafts.SaveAsync(
            new DraftState { Bot = Bot, ChatId = GroupChat, ModuleCode = ModuleCodes.Core, FlowCode = "f", StepCode = "s" },
            botId,
            TimeSpan.FromMinutes(30),
            CancellationToken.None);

        await Handle(harness, InGroup(TestUpdates.Text("12 50", GroupChat, Admin, Bot)));

        Assert.Null(await drafts.FindAsync(Bot, botId, GroupChat, CancellationToken.None));
        Assert.DoesNotContain(harness.Transport!.Sent, message => message.ChatId == GroupChat);
    }

    /// <summary>A press in the group is answered, so the client stops its spinner, and reaches no handler.</summary>
    [DatabaseFact]
    public async Task AButtonPressedInTheGroupReachesNoHandlerAsync()
    {
        CountingHandler expenses = new();
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AButtonPressedInTheGroupReachesNoHandlerAsync),
            bot: Bot,
            handler: null,
            tuning: null,
            callbacks: [expenses]);

        await harness.Dispatcher.AcceptAsync(InGroup(TestUpdates.Callback("ex:ok:17", GroupChat, Admin, Bot)), CancellationToken.None);

        for (int attempt = 0; attempt < 150 && harness.Transport!.Answered.Count == 0; attempt++)
        {
            await Task.Delay(20);
        }

        Assert.Single(harness.Transport!.Answered);
        Assert.Equal(0, expenses.Seen);
        Assert.DoesNotContain(harness.Transport.Sent, message => message.ChatId == GroupChat);
    }

    private static IncomingUpdate InGroup(IncomingUpdate update) => update with { IsGroup = true };

    private static async Task<MasterDataHarness> StartAsync(string purpose)
    {
        MasterDataHarness harness = await MasterDataHarness.CreateAsync(purpose, clock: new ControllableClock(), bot: Bot);
        await harness.Users.CreateAsync(new NewUser("Марія Адмін", "+380931234567", RoleCodes.Admin, TelegramUserId: Admin), actorUserId: null);
        await harness.ReloadAsync();
        return harness;
    }

    private static Task Handle(MasterDataHarness harness, IncomingUpdate update) =>
        harness.Services.GetRequiredService<IUpdateHandler>().HandleAsync(update, CancellationToken.None);

    private sealed class CountingHandler : ICallbackHandler
    {
        public string Prefix => CallbackPrefixes.Expenses;

        public int Seen { get; private set; }

        public Task<string?> HandleAsync(CallbackData data, IncomingUpdate update, CancellationToken cancellationToken)
        {
            Seen++;
            return Task.FromResult<string?>("Записано");
        }
    }
}
