using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Diagnostics;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Modules;

namespace IBK.Bots.Core.Ui;

/// <summary>
/// The screens the platform itself owns (UI_KIT §4): the main menu, the legend, help, the hint, the error, the
/// acknowledgement, the result and "my records today". Modules build their own screens from the same three questions,
/// but these are the ones a person sees before any module is involved and they must read identically everywhere.
/// </summary>
public sealed class Screens(ITexts texts, ScreenRenderer renderer, BuildInfo build)
{
    /// <summary>The action the help button carries in the main menu.</summary>
    public const string HelpAction = "__help";

    /// <summary>The action a main-menu button carries; the flow code follows in <c>ScreenOption.Action</c>.</summary>
    public const string FlowPrefix = "flow:";

    /// <summary>
    /// The main menu (UI_KIT §3): one button per module this bot offers this person, then Help. The person is always
    /// here — there is no session to start — so the menu never has a back button and never scolds.
    /// Which modules those are is <see cref="Modules.MainMenuComposer"/>'s decision; this only draws them.
    /// </summary>
    public Screen MainMenu(IReadOnlyList<MainMenuItem> items, UserInfo user, string language, bool legend = false)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(user);

        List<ScreenOption> options =
        [
            .. items.Select(item => new ScreenOption(
                FlowPrefix + item.EntryFlow.Code,
                texts.Resolve(item.Entry.CaptionKey, language),
                item.Entry.CaptionKey)),
            new ScreenOption(HelpAction, texts.Resolve("menu.help", language), "menu.help"),
        ];

        Screen screen = new(
            string.Empty,
            texts.Resolve("menu.what", language, user.FullName),
            legend ? texts.Resolve("legend", language) : texts.Resolve("menu.next", language))
        {
            Keyboard = ScreenKeyboard.Pairs(options, navigation: false),
            Fresh = true,
        };
        return screen;
    }

    /// <summary>
    /// The answer to <c>/chatid</c> (plan/21 §4): the id of the chat this was typed in, so the owner can put the
    /// monitoring group into <c>.env</c> without hunting for it in a web client. Monospace, because the number is
    /// going to be copied and a negative id with a stray space in it is a start that fails for no visible reason.
    /// </summary>
    public Screen ChatId(long chatId, string language) =>
        new(string.Empty, texts.Resolve("chatid.what", language), texts.Resolve("chatid.next", language))
        {
            Details = [chatId.ToString(System.Globalization.CultureInfo.InvariantCulture)],
            Monospace = true,
            Fresh = true,
        };

    /// <summary>
    /// Help, with the language switch (UI_KIT §4 <c>LanguageSwitch</c>) and, at the bottom, the version that runs —
    /// the one place every person can open, so anybody can see that a deployment arrived (part 21, owner's choice:
    /// here rather than a button of its own in everybody's menu). The legend moves up into the details to make room.
    /// </summary>
    public Screen Help(string language) =>
        new(string.Empty, texts.Resolve("help.what", language), Version(language))
        {
            Details = [texts.Resolve("legend", language)],
            Inline =
            [
                [
                    new ScreenButton("🇺🇦 " + texts.Resolve("lang.uk", language), CoreCallbacks.Language(Languages.Ukrainian)),
                    new ScreenButton("🇬🇧 " + texts.Resolve("lang.en", language), CoreCallbacks.Language(Languages.English)),
                    new ScreenButton("🇷🇺 " + texts.Resolve("lang.ru", language), CoreCallbacks.Language(Languages.Russian)),
                ],
            ],
            Fresh = true,
        };

    /// <summary>
    /// <c>ℹ️ Версія 1.0.47 · 3f2a9c1</c>, and under it when that build was made and since when it runs — the second is
    /// the moment of the last deployment, which is usually what the person opening this wants to know.
    /// </summary>
    public string Version(string language)
    {
        string which = build.Revision == BuildInfo.Local ? build.Version : build.Version + " · " + build.ShortRevision;
        List<string> when = [];
        if (build.BuiltAt is { } built)
        {
            when.Add(texts.Resolve("help.version.built", language, Formats.Moment(built)));
        }

        when.Add(texts.Resolve("help.version.started", language, Formats.Moment(build.StartedAt)));
        return texts.Resolve("help.version", language, which) + "\n" + string.Join(" · ", when);
    }

    /// <summary>
    /// What a person is told when the bot cannot serve them: they are not in the directory, or an admin switched them
    /// off. It says nothing about who is in the directory — an unknown number learns only that there is an admin.
    /// </summary>
    public Screen ContactAdmin(string language, IReadOnlyList<UserInfo> admins) =>
        new(string.Empty, texts.Resolve("onboarding.unknown_phone", language), texts.Resolve("onboarding.unknown_phone.next", language))
        {
            Details = [.. admins.Select(static admin => Contact(admin))],
            Keyboard = ScreenKeyboard.Removed,
            Fresh = true,
        };

    /// <summary>The one screen of onboarding: share the number, and nothing else is asked.</summary>
    public Screen AskForContact(string language) =>
        new(string.Empty, texts.Resolve("onboarding.contact.what", language), texts.Resolve("onboarding.contact.next", language))
        {
            Keyboard = new ScreenKeyboard(
                [[new ScreenOption("__contact", texts.Resolve("onboarding.contact.button", language), "onboarding.contact.button")]],
                Navigation: false)
            {
                RequestContact = true,
            },
            Fresh = true,
        };

    /// <summary>
    /// What a finished piece of work reads like (NOTIFICATIONS §4): state icon, module emoji, what happened, the
    /// object, the details, and one line about what happens next.
    /// </summary>
    public static Screen Result(FlowResult result, string moduleCode, ObjectInfo? constructionObject)
    {
        ArgumentNullException.ThrowIfNull(result);

        string headline = $"{ProcessingStates.Icon(result.State)} {ScreenRenderer.ModuleEmoji(moduleCode)} {result.Summary}";
        if (constructionObject is not null)
        {
            headline += $" → «{constructionObject.Name}»";
        }

        return new Screen(string.Empty, headline, result.Next)
        {
            Details = result.Details ?? [],
            Inline = result.Actions is { Count: > 0 } actions ? [actions] : [],
        };
    }

    /// <summary>"Прийняв, обробляю" — sent the moment something is accepted, never later (NOTIFICATIONS §3.1).</summary>
    public Screen Acknowledgement(string moduleCode, ObjectInfo? constructionObject, string language) =>
        new(
            string.Empty,
            $"{ProcessingStates.Icon(ProcessingStates.Received)} {ScreenRenderer.ModuleEmoji(moduleCode)} " +
            texts.Resolve("acknowledgement", language, constructionObject?.Name ?? string.Empty).Trim(),
            texts.Resolve("acknowledgement.next", language));

    /// <summary>What the person sent today in one module, from that module's own status provider.</summary>
    public Screen Records(string moduleCode, IReadOnlyList<ProcessingItem> items, string language)
    {
        ArgumentNullException.ThrowIfNull(items);

        if (items.Count == 0)
        {
            return new Screen(string.Empty, texts.Resolve("records.empty", language));
        }

        return new Screen(string.Empty, texts.Resolve("records.title", language))
        {
            Details = [.. items.Select(static item => $"{ProcessingStates.Icon(item.State)} {item.Summary}")],
            Inline = [[.. items.SelectMany(static item => item.Actions ?? []).Take(3)]],
        };
    }

    /// <summary>The breadcrumb of a module screen; steps get it from here rather than building the line themselves.</summary>
    public string Breadcrumb(string moduleCode, ObjectInfo? constructionObject, string? stepTitle, string language) =>
        renderer.Breadcrumb(moduleCode, constructionObject, stepTitle, language);

    /// <summary>An admin as a person can reach them: their name and a link Telegram turns into a chat.</summary>
    private static string Contact(UserInfo admin) =>
        admin.TelegramUserId is { } id
            ? $"{admin.FullName} — tg://user?id={id.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
            : admin.FullName;
}
