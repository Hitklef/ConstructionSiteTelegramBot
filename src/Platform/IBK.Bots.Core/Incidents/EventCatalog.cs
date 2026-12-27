using System.Collections.Concurrent;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;

namespace IBK.Bots.Core.Incidents;

/// <summary>
/// The registry of everything that can go right or wrong with a name (plan/06 §4). Registration happens while the
/// host is being built; from then on it is read-only, so a lookup on the hot path costs a dictionary hit.
/// Registering the same definition twice is how a module can be started twice in tests; registering a *different*
/// definition for a code that is taken is a programming error and says so.
/// </summary>
public sealed class EventCatalog : IEventCatalog
{
    private readonly ConcurrentDictionary<string, EventDefinition> _definitions = new(StringComparer.Ordinal);

    /// <summary>The catalogue with the platform's own codes already in it.</summary>
    public static EventCatalog CreateDefault()
    {
        EventCatalog catalogue = new();
        foreach (EventDefinition definition in PlatformEvents.All)
        {
            catalogue.Register(definition);
        }

        return catalogue;
    }

    public void Register(EventDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        EventDefinition existing = _definitions.GetOrAdd(definition.Code, definition);
        if (existing != definition)
        {
            throw new InvalidOperationException(
                $"The event code \"{definition.Code}\" is already registered with a different definition ({existing.ModuleCode}/{existing.Level}); a code means one thing everywhere.");
        }
    }

    public EventDefinition? Find(string code) => code is null ? null : _definitions.GetValueOrDefault(code);

    public IReadOnlyList<EventDefinition> All() => [.. _definitions.Values.OrderBy(static definition => definition.Code, StringComparer.Ordinal)];
}

/// <summary>
/// The codes the platform itself raises (plan/06 §5); a module's own arrive with the module (<c>IBotModule.Events</c>).
/// Their texts live in <c>CoreTexts.resx</c>; a test checks that every one of them is there.
/// </summary>
public static class PlatformEvents
{
    /// <summary>Resource key of what a person is told about an event.</summary>
    public static string UserKey(string code) => $"event.{code}";

    /// <summary>Resource key of the line the monitoring group gets.</summary>
    public static string MonitoringKey(string code) => $"monitoring.{code}";

    public static IReadOnlyList<EventDefinition> All { get; } =
    [
        Core(CoreEvents.StartupCompleted, ErrorLevel.Info),
        Core(CoreEvents.ShutdownRequested, ErrorLevel.Info),
        Core(CoreEvents.DatabaseUnavailable, ErrorLevel.Critical, needsHuman: true),
        Core(CoreEvents.LogGap, ErrorLevel.Notice),
        Core(CoreEvents.UnhandledFailure, ErrorLevel.Error, needsHuman: true),
        Core(CoreEvents.MaintenanceFailed, ErrorLevel.Notice, needsHuman: true),
        Core(CoreEvents.DailyDigest, ErrorLevel.Info),

        // The scheduler (part 10). A job the platform gave up on is the one thing here a person has to see; a
        // reminder that went out is not an incident, and its delivery row already says it happened.
        Core(CoreEvents.JobFailed, ErrorLevel.Error, needsHuman: true),

        // The dispatcher (part 07). Only the two a person can actually be hit by are user-facing; the rest are the
        // platform talking about itself, and a foreman must never be shown a sentence about a polling loop.
        Core(CoreEvents.PollingRestarted, ErrorLevel.Notice),
        Core(CoreEvents.BotUnavailable, ErrorLevel.Critical, needsHuman: true),
        Core(CoreEvents.UpdateDropped, ErrorLevel.Notice, needsHuman: true),
        Core(CoreEvents.FloodSuspected, ErrorLevel.Notice, needsHuman: true),
        Core(CoreEvents.HandlerTimeout, ErrorLevel.Error),
        Core(CoreEvents.NotificationFailed, ErrorLevel.Notice, needsHuman: true),
        Core(CoreEvents.CallbackRefused, ErrorLevel.Notice, needsHuman: true),

        // AI and vision (part 11). The CLI being absent is the one a person may be shown — as "recognition is
        // unavailable, the office will enter it" — and the one an admin has to act on; the rest is accounting talk.
        Core(CoreEvents.AiBudgetExceeded, ErrorLevel.Notice, needsHuman: true),
        Core(CoreEvents.AiUnavailable, ErrorLevel.Error, needsHuman: true),
        Core(CoreEvents.AiFailed, ErrorLevel.Notice),
        Core(CoreEvents.VisionToolUnavailable, ErrorLevel.Notice, needsHuman: true),

        // Files and Drive (part 12). Drive being down is the one a person may be shown ("saved in the bot, moved to
        // the storage when it answers"); a full disk needs a human today, not in the digest.
        Core(CoreEvents.DriveUnavailable, ErrorLevel.Error, needsHuman: true),
        Core(CoreEvents.FileUploadFailed, ErrorLevel.Notice, needsHuman: true),
        Core(CoreEvents.StorageLow, ErrorLevel.Error, needsHuman: true),
        Core(CoreEvents.BotConflict, ErrorLevel.Critical, needsHuman: true),
        // Info, not Success: the standard monitoring level shows Info and above, and the one line that proves the
        // nightly copy still runs must reach the group at the level everybody runs (until 2026-10-02 it was Success,
        // which only `verbose` let through).
        Core(CoreEvents.BackupDone, ErrorLevel.Info),
        Core(CoreEvents.BackupFailed, ErrorLevel.Critical, needsHuman: true),
    ];

    private static EventDefinition Core(string code, ErrorLevel level, bool needsHuman = false) =>
        new(code, level, ModuleCodes.Core, UserKey(code), MonitoringKey(code), needsHuman);
}
