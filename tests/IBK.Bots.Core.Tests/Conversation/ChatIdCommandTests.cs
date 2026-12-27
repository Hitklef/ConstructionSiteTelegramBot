using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.Tests.Conversation;

/// <summary>
/// <c>/chatid</c> (plan/21 §4): the one command that exists to be typed in a group the bot has just been added to,
/// so that the owner can put the monitoring group's id into <c>.env</c> without digging it out of a web client.
/// <para>
/// Everything worth testing about it is who it answers. A group is a room full of people the bot did not invite, so
/// the command must answer an administrator and nobody else — and in particular it must not drag a stranger who
/// types it into onboarding, which is what every other unknown message in a chat does.
/// </para>
/// </summary>
public sealed class ChatIdCommandTests
{
    /// <summary>A group chat id in Telegram is negative; this is what one looks like.</summary>
    private const long GroupChat = -1001234567890;

    [DatabaseFact]
    public async Task AnAdministratorAsksInTheGroupAndGetsItsIdAsync()
    {
        await using MasterDataHarness harness = await StartAsync(nameof(AnAdministratorAsksInTheGroupAndGetsItsIdAsync));

        await SendAsync(harness, GroupChat, admin: true);

        string answer = Assert.Single(harness.Transport!.Sent, message => message.ChatId == GroupChat).Message.Text;
        Assert.Contains(GroupChat.ToString(System.Globalization.CultureInfo.InvariantCulture), answer, StringComparison.Ordinal);
        Assert.Contains(harness.Texts.Resolve("chatid.what", Languages.Default), answer, StringComparison.Ordinal);
    }

    /// <summary>It works in a private chat too — the bot's own chat is where somebody tries a command first.</summary>
    [DatabaseFact]
    public async Task ItAlsoAnswersInAPrivateChatAsync()
    {
        await using MasterDataHarness harness = await StartAsync(nameof(ItAlsoAnswersInAPrivateChatAsync));

        await SendAsync(harness, Admin, admin: true);

        Assert.Contains(
            Admin.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Assert.Single(harness.Transport!.Sent, message => message.ChatId == Admin).Message.Text,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// A foreman in the group gets nothing at all — not a refusal either. A refusal in a group is a way to make the
    /// bot talk, and the id of the monitoring group is not a foreman's business.
    /// </summary>
    [DatabaseFact]
    public async Task AForemanAsksAndTheBotSaysNothingAsync()
    {
        await using MasterDataHarness harness = await StartAsync(nameof(AForemanAsksAndTheBotSaysNothingAsync));

        await SendAsync(harness, GroupChat, admin: false);

        Assert.DoesNotContain(harness.Transport!.Sent, message => message.ChatId == GroupChat);
    }

    /// <summary>
    /// And somebody the directory has never seen gets nothing either — the command runs before onboarding, so a
    /// stranger typing it in a group does not start a "share your phone" conversation in front of everybody.
    /// </summary>
    [DatabaseFact]
    public async Task AStrangerDoesNotStartOnboardingWithItAsync()
    {
        await using MasterDataHarness harness = await StartAsync(nameof(AStrangerDoesNotStartOnboardingWithItAsync));

        await Handle(harness, TestUpdates.Command(ConversationEngine.ChatIdCommand, null, GroupChat, 999_001, Bot));

        Assert.DoesNotContain(harness.Transport!.Sent, message => message.ChatId == GroupChat);
    }

    private const string Bot = "main";

    private const long Admin = 500;

    private const long Foreman = 100;

    private static async Task<MasterDataHarness> StartAsync(string purpose)
    {
        MasterDataHarness harness = await MasterDataHarness.CreateAsync(purpose, clock: new ControllableClock(), bot: Bot);
        await harness.Users.CreateAsync(new NewUser("Марія Адмін", "+380931234567", RoleCodes.Admin, TelegramUserId: Admin), actorUserId: null);
        await harness.Users.CreateAsync(new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, TelegramUserId: Foreman), actorUserId: null);
        await harness.ReloadAsync();
        return harness;
    }

    private static Task SendAsync(MasterDataHarness harness, long chatId, bool admin) =>
        Handle(harness, TestUpdates.Command(ConversationEngine.ChatIdCommand, null, chatId, admin ? Admin : Foreman, Bot));

    private static Task Handle(MasterDataHarness harness, IncomingUpdate update) =>
        harness.Services.GetRequiredService<IUpdateHandler>().HandleAsync(update, CancellationToken.None);
}
