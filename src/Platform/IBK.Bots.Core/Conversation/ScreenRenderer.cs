using System.Net;
using System.Text;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using PlatformReplyKeyboard = IBK.Bots.Core.Abstractions.Telegram.ReplyKeyboard;

namespace IBK.Bots.Core.Conversation;

/// <summary>
/// A <see cref="Screen"/> becomes a Telegram message here and nowhere else (UI_KIT §2). Keeping the formatting in one
/// place is what makes every screen of every module look the same: the same order of the three questions, the same
/// bold object name, the same monospace block for amounts, the same navigation row at the bottom — and a step that
/// wants to change any of that has to change it for everybody, which is the point.
/// Everything a person or a module wrote is escaped: a foreman called "Петро &lt;ПТО&gt;" must not be able to break a
/// message, and neither must an object name somebody pasted from a spreadsheet.
/// </summary>
public sealed class ScreenRenderer(ITexts texts)
{
    /// <summary>Resource key of the button that goes back one step.</summary>
    public const string BackKey = "nav.back";

    /// <summary>Resource key of the button that drops the draft and shows the main menu.</summary>
    public const string MenuKey = "nav.menu";

    /// <summary>The action the engine gives the back button; a step never sees it.</summary>
    public const string BackAction = "__back";

    public const string MenuAction = "__menu";

    /// <summary>The message a screen becomes.</summary>
    public OutgoingMessage Render(Screen screen, string language)
    {
        ArgumentNullException.ThrowIfNull(screen);

        StringBuilder text = new();
        if (screen.Hint is { Length: > 0 } hint)
        {
            text.Append(Escape(hint)).Append("\n\n");
        }

        if (screen.Where is { Length: > 0 })
        {
            text.Append(Escape(screen.Where)).Append('\n');
        }

        text.Append(Escape(screen.What));

        if (screen.Details.Count > 0)
        {
            text.Append("\n\n");
            if (screen.Monospace)
            {
                text.Append("<pre>").Append(Escape(string.Join('\n', screen.Details))).Append("</pre>");
            }
            else
            {
                text.Append(Escape(string.Join('\n', screen.Details)));
            }
        }

        if (screen.Next is { Length: > 0 } next)
        {
            text.Append("\n\n").Append(Escape(next));
        }

        return new OutgoingMessage(text.ToString())
        {
            Html = true,
            ReplyKeyboard = Keyboard(screen, language),
            InlineKeyboard = Inline(screen),
        };
    }

    /// <summary>
    /// The message that puts a screen's bottom keyboard on the phone when the screen also has buttons under it —
    /// Telegram carries one keyboard per message (the transport refuses both). It is the breadcrumb line, so the pair
    /// reads as a heading and its card; the card follows it and stays the last message, next to where one types.
    /// </summary>
    public static OutgoingMessage KeyboardCarrier(Screen screen, PlatformReplyKeyboard keyboard)
    {
        ArgumentNullException.ThrowIfNull(screen);
        ArgumentNullException.ThrowIfNull(keyboard);

        return new OutgoingMessage(Escape(screen.Where is { Length: > 0 } where ? where : screen.What))
        {
            Html = true,
            ReplyKeyboard = keyboard,
        };
    }

    /// <summary>The breadcrumb of UI_KIT §2: 📍 module › object › step, with the parts that are known.</summary>
    public string Breadcrumb(string moduleCode, ObjectInfo? constructionObject, string? stepTitle, string language)
    {
        StringBuilder line = new("📍 ");
        line.Append(ModuleEmoji(moduleCode)).Append(' ').Append(texts.Resolve(ModuleCodes.NameKey(moduleCode), language));
        if (constructionObject is not null)
        {
            line.Append(" › ").Append(constructionObject.Name);
        }

        if (stepTitle is { Length: > 0 })
        {
            line.Append(" › ").Append(stepTitle);
        }

        return line.ToString();
    }

    /// <summary>The emoji that opens every message of a module (UI_KIT §2); admin logs use 📜 in part 18.</summary>
    public static string ModuleEmoji(string moduleCode) => moduleCode switch
    {
        ModuleCodes.Expenses => "🧾",
        ModuleCodes.Staffing => "👷",
        ModuleCodes.Materials => "📦",
        ModuleCodes.Office => "📥",
        ModuleCodes.Admin => "⚙️",
        _ => "🤖",
    };

    /// <summary>
    /// The options of a screen plus the navigation row, as one list — what the button parser inverts and what the
    /// keyboard shows. The two are built from the same place on purpose: a button that is shown but not understood,
    /// or understood but not shown, is the classic wizard bug.
    /// </summary>
    public IReadOnlyList<ScreenOption> Options(Screen screen, string language)
    {
        ArgumentNullException.ThrowIfNull(screen);

        if (screen.Keyboard is { Remove: true })
        {
            return [];
        }

        // A screen with no keyboard of its own leaves the previous one on the phone, navigation row and all — so the
        // navigation captions stay understandable even when this screen did not draw them.
        List<ScreenOption> options = [.. screen.Keyboard?.Options ?? []];
        if (screen.Keyboard?.Navigation != false)
        {
            options.Add(new ScreenOption(BackAction, texts.Resolve(BackKey, language), BackKey));
            options.Add(new ScreenOption(MenuAction, texts.Resolve(MenuKey, language), MenuKey));
        }

        return options;
    }

    private PlatformReplyKeyboard? Keyboard(Screen screen, string language)
    {
        if (screen.Keyboard is not { } keyboard)
        {
            return null;
        }

        if (keyboard.Remove)
        {
            return PlatformReplyKeyboard.Removed;
        }

        List<IReadOnlyList<string>> rows = [.. keyboard.Rows.Select(static row => (IReadOnlyList<string>)[.. row.Select(static option => option.Caption)])];
        if (keyboard.Navigation)
        {
            rows.Add([texts.Resolve(BackKey, language), texts.Resolve(MenuKey, language)]);
        }

        Dictionary<string, string> webApps = new(StringComparer.Ordinal);
        foreach (ScreenOption option in keyboard.Options.Where(static option => option.OpensWebApp))
        {
            webApps[option.Caption] = option.WebAppUrl!;
        }

        return new PlatformReplyKeyboard(rows) { RequestContact = keyboard.RequestContact, RequestUser = keyboard.RequestUser, WebApps = webApps };
    }

    private static InlineKeyboard? Inline(Screen screen) =>
        screen.Inline.Count == 0
            ? null
            : new InlineKeyboard([.. screen.Inline.Select(static row => (IReadOnlyList<InlineButton>)[.. row.Select(static button => new InlineButton(button.Caption, button.Data, button.WebAppUrl))])]);

    /// <summary>Telegram's HTML subset needs exactly three characters escaped; everything a person wrote gets it.</summary>
    private static string Escape(string value) => WebUtility.HtmlEncode(value);
}
