using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Conversation;

namespace IBK.Bots.Core.Notifications;

/// <summary>
/// The anatomy every message about somebody's submission has (NOTIFICATIONS §4), in one place so that a foreman
/// reads the same shape from every module:
/// <code>
/// &lt;state icon&gt; &lt;module emoji&gt; &lt;what happened&gt; → «&lt;object&gt;» · &lt;reference&gt;
/// &lt;details: up to six lines&gt;
/// &lt;what happens next&gt;
/// </code>
/// The icon and the emoji are not decoration: a phone shows a dozen messages from a dozen sources, and those two
/// characters are how somebody finds theirs without reading. The object is always named for the same reason.
/// </summary>
public sealed class StatusMessageRenderer(ITexts texts, IObjectDirectory objects)
{
    /// <summary>More than this many lines is a screen nobody reads; the rest belongs in the Mini App (§4).</summary>
    public const int MaximumDetailLines = 6;

    /// <summary>The headline every message starts with: state, module, what happened, where, which one.</summary>
    public string Headline(string state, string moduleCode, string what, long? objectId, string? reference)
    {
        string line = $"{ProcessingStates.Icon(state)} {ScreenRenderer.ModuleEmoji(moduleCode)} {what}";
        if (objectId is { } id && objects.FindById(id) is { } site)
        {
            line += $" → «{site.Name}»";
        }

        return reference is { Length: > 0 } ? $"{line} · {reference}" : line;
    }

    /// <summary>A result, as a screen the ordinary renderer can turn into a message.</summary>
    public Screen Result(NotifySubject subject, FlowResult result, string language)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(result);

        return new Screen(
            string.Empty,
            Headline(result.State, subject.ModuleCode, result.Summary, subject.ObjectId, subject.Reference),
            result.Next)
        {
            Details = Trim(result.Details ?? [], language),
            Inline = result.Actions is { Count: > 0 } actions ? [actions] : [],
        };
    }

    /// <summary>
    /// One or more events of a long process as a single message (NOTIFICATIONS §3.5). The headline is the newest
    /// state — that is what the person needs first — and every event is a line beneath it, oldest first, because the
    /// order things happened in is the story.
    /// </summary>
    public Screen Status(NotifySubject subject, IReadOnlyList<StatusEvent> events, string language)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(events);

        StatusEvent newest = events[^1];
        List<string> lines = [];
        foreach (StatusEvent entry in events)
        {
            lines.Add($"{ProcessingStates.Icon(entry.State)} {Line(entry, language)}");
            if (entry.Comment is { Length: > 0 } comment)
            {
                // Verbatim, and on its own line: a reviewer's own words are the part that answers "why?" (§4).
                lines.Add(texts.Resolve("notify.comment", language, comment));
            }
        }

        return new Screen(
            string.Empty,
            Headline(newest.State, subject.ModuleCode, Line(newest, language), subject.ObjectId, subject.Reference),
            texts.Resolve("notify.next." + newest.State, language))
        {
            // The headline already says the newest one; repeating it below would be noise for the common single event —
            // but its comment is not in the headline, and a single event with the reviewer's words lost them until
            // 2026-10-07.
            Details = events.Count > 1
                ? Trim(lines, language)
                : newest.Comment is { Length: > 0 } only ? [texts.Resolve("notify.comment", language, only)] : [],
        };
    }

    /// <summary>
    /// "Прийняв, обробляю" — plus, when something this work needs is down, the honest sentence about it and what
    /// happens instead (NOTIFICATIONS §3.7). Nobody is left with a silent failure.
    /// </summary>
    public Screen Acknowledgement(
        NotifySubject subject,
        string textKey,
        IReadOnlyList<string>? arguments,
        IReadOnlyList<DegradedDependency> degraded,
        string language)
    {
        ArgumentNullException.ThrowIfNull(subject);

        string what = texts.Resolve(textKey, language, [.. arguments ?? []]);
        return new Screen(
            string.Empty,
            Headline(ProcessingStates.Received, subject.ModuleCode, what, subject.ObjectId, subject.Reference),
            texts.Resolve("acknowledgement.next", language))
        {
            Details = [.. degraded.Select(entry => texts.Resolve(entry.TextKey, language))],
        };
    }

    /// <summary>What the person sent today, from every module that keeps track (NOTIFICATIONS §3.8).</summary>
    public Screen DailySummary(IReadOnlyList<ProcessingItem> items, DateOnly day, string language)
    {
        ArgumentNullException.ThrowIfNull(items);

        return new Screen(
            string.Empty,
            texts.Resolve("notify.summary.title", language, Localization.Formats.Day(day)),
            texts.Resolve("notify.summary.next", language))
        {
            Details = [.. items.Select(static item => $"{ProcessingStates.Icon(item.State)} {item.Summary}")],
        };
    }

    private string Line(StatusEvent entry, string language) =>
        texts.Resolve(entry.TextKey, language, [.. entry.Arguments ?? []]);

    /// <summary>Six lines, then one that says where the rest is — never a wall of text on a phone (§4).</summary>
    private IReadOnlyList<string> Trim(IReadOnlyList<string> lines, string language) =>
        lines.Count <= MaximumDetailLines
            ? lines
            : [.. lines.Take(MaximumDetailLines), texts.Resolve("notify.more", language, lines.Count - MaximumDetailLines)];
}
