using System.Globalization;
using System.Text;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Core.Conversation;

/// <summary>What the engine decided one update means for the step that is on screen.</summary>
/// <param name="Input">What to hand the step; <see langword="null"/> when the step must not see this at all.</param>
/// <param name="Hint">The one line to put above the re-rendered screen instead (UI_KIT §1.4).</param>
public sealed record ReadResult(Input? Input, string? Hint = null)
{
    public static ReadResult Refuse(string hint) => new(null, hint);
}

/// <summary>
/// The border between "somebody sent something" and "the step was given what it asked for" (UI_KIT §5, SECURITY §4).
/// Three jobs, in this order and for reasons:
/// <list type="number">
/// <item>match the text against the buttons of the screen that is actually on display — in all three languages, so a
/// person who switched language, or who still has yesterday's keyboard, is understood rather than scolded;</item>
/// <item>refuse anything the step did not declare, with one line that says where that input <i>is</i> accepted —
/// the bot never stays silent and never scolds (UI_KIT §1.4);</item>
/// <item>refuse anything over the limits before a single byte is downloaded or a single character is parsed.</item>
/// </list>
/// </summary>
public sealed class InputReader(ITexts texts, ISettings settings)
{
    /// <summary>
    /// The longest message the platform reads. A foreman's expense is a line, not an essay; anything longer is either
    /// a paste accident or somebody testing the bot, and both deserve the same one-line answer. Part 24 tunes it.
    /// </summary>
    public const int MaximumTextLength = 2000;

    /// <summary>The pixel cap of SECURITY §4 (plan/05 §4), checked from what Telegram reports about a photo.</summary>
    public const string MaxMegapixelsSetting = "limits.photo_max_megapixels";

    /// <summary>Reads one update as the input of the step on screen, or says why it is not.</summary>
    public ReadResult Read(IncomingUpdate update, StepInput accepts, IReadOnlyList<ScreenOption> options, string language)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (update.Callback is { } callback && CallbackData.TryParse(callback.Data, out CallbackData? data))
        {
            // An inline button of the step on screen (co:step:0:<action>) means the step's own action — the same value
            // a keyboard button of that step would have carried, so the two cannot drift apart.
            string action = data.Prefix == CallbackPrefixes.Core && data.Action == CoreCallbacks.StepAction && data.Argument is { } own
                ? own
                : data.Action;
            return new ReadResult(new Input(StepInput.Buttons, Button: action, Callback: data, MessageId: update.MessageId));
        }

        if (update.Kind == IncomingKind.Contact)
        {
            return accepts.HasFlag(StepInput.Contact)
                ? new ReadResult(new Input(StepInput.Contact, Contact: update.Contact, MessageId: update.MessageId))
                : ReadResult.Refuse(texts.Resolve("hint.contact_not_accepted", language));
        }

        if (update.Kind == IncomingKind.SharedUser)
        {
            return accepts.HasFlag(StepInput.SharedUser)
                ? new ReadResult(new Input(StepInput.SharedUser, SharedUsers: update.SharedUsers, MessageId: update.MessageId))
                : ReadResult.Refuse(texts.Resolve("hint.user_not_accepted", language));
        }

        if (update.Kind == IncomingKind.WebAppData)
        {
            return accepts.HasFlag(StepInput.WebAppData)
                ? new ReadResult(new Input(StepInput.WebAppData, MessageId: update.MessageId, WebAppData: update.WebAppData))
                : ReadResult.Refuse(texts.Resolve("hint.form_not_accepted", language));
        }

        if (update.Kind == IncomingKind.Photo)
        {
            return ReadPhoto(update, accepts, language);
        }

        if (update.Kind == IncomingKind.Document)
        {
            return ReadDocument(update, accepts, language);
        }

        string text = Clean(update.Text);
        if (text.Length == 0)
        {
            return ReadResult.Refuse(texts.Resolve("hint.media_not_supported", language));
        }

        // SECURITY §4: the size guard comes before anything is done with the text — matching two thousand characters
        // against button captions is work too, and the answer is the same whatever the step accepts.
        if (text.Length > MaximumTextLength)
        {
            return ReadResult.Refuse(texts.Resolve("hint.text_too_long", language, MaximumTextLength));
        }

        if (Match(text, options, language) is { } option)
        {
            return new ReadResult(new Input(StepInput.Buttons, Button: option.Action, Text: text, MessageId: update.MessageId));
        }

        return accepts.HasFlag(StepInput.Text)
            ? new ReadResult(new Input(StepInput.Text, Text: text, MessageId: update.MessageId))
            : ReadResult.Refuse(texts.Resolve("hint.buttons_only", language));
    }

    /// <summary>
    /// Which button was pressed. The captions of the screen are tried first in the person's own language and then in
    /// the other two: Telegram sends back the text of the button, and a keyboard lives on a phone until it is replaced.
    /// </summary>
    public ScreenOption? Match(string text, IReadOnlyList<ScreenOption> options, string language)
    {
        ArgumentNullException.ThrowIfNull(options);

        string wanted = Clean(text);
        if (wanted.Length == 0)
        {
            return null;
        }

        foreach (ScreenOption option in options)
        {
            if (Same(option.Caption, wanted))
            {
                return option;
            }

            if (option.Key is not { Length: > 0 } key)
            {
                continue;
            }

            foreach (string other in Languages.All)
            {
                if (other != language && Same(texts.Resolve(key, other), wanted))
                {
                    return option;
                }
            }
        }

        return null;
    }

    private ReadResult ReadPhoto(IncomingUpdate update, StepInput accepts, string language)
    {
        if (!accepts.HasFlag(StepInput.Photo))
        {
            return ReadResult.Refuse(texts.Resolve("hint.photo_not_accepted", language));
        }

        int limitMb = Math.Max(1, settings.Resolve<int>("limits.photo_max_mb"));
        if (update.Photos.Any(photo => photo.Size > (long)limitMb * 1024 * 1024))
        {
            return ReadResult.Refuse(texts.Resolve("hint.photo_too_big", language, limitMb));
        }

        // Telegram says how many pixels a photo has before a byte of it is downloaded (SECURITY §4: 30 MP cap).
        int limitMegapixels = settings.Resolve<int>(MaxMegapixelsSetting);
        if (limitMegapixels > 0 && update.Photos.Any(photo => (long)photo.Width * photo.Height > limitMegapixels * 1_000_000L))
        {
            return ReadResult.Refuse(texts.Resolve("hint.photo_too_large", language, limitMegapixels));
        }

        return new ReadResult(new Input(StepInput.Photo, Text: Clean(update.Text), Photos: update.Photos, MessageId: update.MessageId));
    }

    private ReadResult ReadDocument(IncomingUpdate update, StepInput accepts, string language)
    {
        if (!accepts.HasFlag(StepInput.Document))
        {
            return ReadResult.Refuse(texts.Resolve("hint.document_not_accepted", language));
        }

        int limitMb = Math.Max(1, settings.Resolve<int>("limits.document_max_mb"));
        if (update.Document is { } document && document.Size > (long)limitMb * 1024 * 1024)
        {
            return ReadResult.Refuse(texts.Resolve("hint.document_too_big", language, limitMb));
        }

        return new ReadResult(new Input(StepInput.Document, Text: Clean(update.Text), Document: update.Document, MessageId: update.MessageId));
    }

    /// <summary>
    /// What a person typed, made comparable and safe: one Unicode spelling (NFC), no control or zero-width characters
    /// — which is how two names that look identical stop being two different names, and how an invisible character
    /// stops being a way to slip past a button match (SECURITY §4).
    /// </summary>
    public static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        // By rune, not by char: an emoji or a character outside the Basic Multilingual Plane is two chars that each
        // read as a surrogate, and until 2026-10-02 both were dropped — «Петренко 👷» lost its emoji. A lone
        // surrogate is never text; it goes before normalisation, which refuses a string that holds one.
        StringBuilder kept = new(text.Length);
        foreach (Rune rune in WithoutLoneSurrogates(text).Normalize(NormalizationForm.FormC).EnumerateRunes())
        {
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control && rune.Value is not ('\n' or '\t'))
            {
                continue;
            }

            if (category is UnicodeCategory.Format or UnicodeCategory.PrivateUse)
            {
                continue;
            }

            kept.Append(rune.ToString());
        }

        return kept.ToString().Trim();
    }

    /// <summary>The text with every surrogate that has no partner removed; the text itself when it has none, which is nearly always.</summary>
    private static string WithoutLoneSurrogates(string text)
    {
        bool clean = true;
        for (int index = 0; index < text.Length && clean; index++)
        {
            if (char.IsSurrogate(text[index]))
            {
                clean = index + 1 < text.Length && char.IsSurrogatePair(text[index], text[index + 1]);
                index++;
            }
        }

        if (clean)
        {
            return text;
        }

        StringBuilder kept = new(text.Length);
        for (int index = 0; index < text.Length; index++)
        {
            if (!char.IsSurrogate(text[index]))
            {
                kept.Append(text[index]);
            }
            else if (index + 1 < text.Length && char.IsSurrogatePair(text[index], text[index + 1]))
            {
                kept.Append(text[index]).Append(text[index + 1]);
                index++;
            }
        }

        return kept.ToString();
    }

    private static bool Same(string caption, string text) =>
        string.Equals(Clean(caption), text, StringComparison.OrdinalIgnoreCase);
}
