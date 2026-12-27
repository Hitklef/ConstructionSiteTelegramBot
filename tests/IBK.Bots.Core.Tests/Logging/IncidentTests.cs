using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data.Logging;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Incidents;
using IBK.Bots.Core.MasterData;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.Tests.Logging;

/// <summary>
/// plan/06 §7 (A03): one failure produces exactly one incident — the record with its correlation chain, the
/// monitoring message with the code and both layers, and the message the person can act on, with what, what now and
/// the code to quote.
/// </summary>
public sealed class IncidentTests
{
    private static readonly DispatchTuning Fast = new() { NotificationPass = TimeSpan.FromMilliseconds(20) };

    [DatabaseFact]
    public async Task AFailureProducesOneRecordOneMonitoringMessageAndOneUserMessageAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AFailureProducesOneRecordOneMonitoringMessageAndOneUserMessageAsync), logToDatabase: true);
        Guid correlation = Guid.CreateVersion7();

        // A module's own event, registered the way AddBotModule registers them (its texts here are the platform's,
        // so that this test needs no module); the code's prefix is the module's, whatever raised it.
        harness.Catalogue.Register(new EventDefinition(
            "expenses.failed", ErrorLevel.Error, ModuleCodes.Expenses, "event.core.ai_unavailable", "monitoring.core.ai_unavailable", NeedsHuman: true));

        Incident incident;
        using (CorrelationScope.Begin(correlation))
        {
            incident = await harness.Incidents.RecordAsync(
                new AppError("expenses.failed", ErrorLevel.Error, "таблиця не відповідає"),
                new IncidentContext(ModuleCodes.Expenses, Languages.Default, correlation, UserId: null, ObjectId: null));
        }

        // The code: the module's two letters and the record id in base32.
        Assert.StartsWith("EX-", incident.Code, StringComparison.Ordinal);
        Assert.Equal(incident.AppLogId, IncidentCode.Decode(incident.Code));

        // The person: what happened, what happens now, and the code.
        Assert.Contains("Розпізнавання тимчасово недоступне", incident.UserMessage, StringComparison.Ordinal);
        Assert.Contains("кошторисник внесе їх вручну", incident.UserMessage, StringComparison.Ordinal);
        Assert.Contains(incident.Code, incident.UserMessage, StringComparison.Ordinal);

        // The monitoring group: one message, with the code and the detail.
        MonitoringMessage message = Assert.Single(harness.Monitoring.Messages);
        Assert.Equal(incident.Code, message.Code);
        Assert.Contains("таблиця не відповідає", message.Text, StringComparison.Ordinal);

        // The record: written by the ordinary sink, under the id the code encodes.
        Assert.True(await harness.Sink!.WaitForIdleAsync(TimeSpan.FromSeconds(30)));
        AppLogRow row = (await harness.Logs.FindAsync(incident.AppLogId, CancellationToken.None))!;
        Assert.Equal("expenses.failed", row.EventCode);
        Assert.Equal(ModuleCodes.Expenses, row.ModuleCode);
        Assert.Equal(correlation, row.CorrelationId);
        Assert.Contains("таблиця не відповідає", row.Message, StringComparison.Ordinal);

        // And an admin types the code back and finds it.
        IncidentRecord resolved = (await harness.Incidents.ResolveAsync(incident.Code.ToLowerInvariant()))!;
        Assert.Equal(incident.AppLogId, resolved.Id);
        Assert.Equal(ErrorLevel.Error, resolved.Level);
        Assert.Equal(correlation, resolved.CorrelationId);
    }

    /// <summary>An exception nobody expected is still one incident, with the platform's own code.</summary>
    [DatabaseFact]
    public async Task AnUnexpectedExceptionBecomesTheUnhandledFailureIncidentAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AnUnexpectedExceptionBecomesTheUnhandledFailureIncidentAsync), logToDatabase: true);

        Incident incident = await harness.Incidents.RecordAsync(new InvalidOperationException("щось пішло не так"), new IncidentContext());

        Assert.StartsWith("CO-", incident.Code, StringComparison.Ordinal);
        Assert.Contains("Не вдалося обробити ваш запит", incident.UserMessage, StringComparison.Ordinal);
        Assert.Single(harness.Monitoring.Messages);

        Assert.True(await harness.Sink!.WaitForIdleAsync(TimeSpan.FromSeconds(30)));
        AppLogRow row = (await harness.Logs.FindAsync(incident.AppLogId, CancellationToken.None))!;
        Assert.Equal(CoreEvents.UnhandledFailure, row.EventCode);
        Assert.Contains("щось пішло не так", row.Exception!, StringComparison.Ordinal);
    }

    /// <summary>Every failure is one message to the group; the folding of repeats is the aggregator's job below.</summary>
    [DatabaseFact]
    public async Task EachDistinctFailureIsReportedOnceAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(EachDistinctFailureIsReportedOnceAsync));

        await harness.Incidents.RecordAsync(new AppError("expenses.failed", ErrorLevel.Error, "перше"), new IncidentContext(ModuleCodes.Expenses));
        await harness.Incidents.RecordAsync(new AppError(CoreEvents.MaintenanceFailed, ErrorLevel.Notice, "друге"), new IncidentContext());

        Assert.Equal(2, harness.Monitoring.Messages.Count);
        Assert.Equal(["expenses.failed", CoreEvents.MaintenanceFailed], harness.Monitoring.Messages.Select(static message => message.Definition.Code));
    }

    /// <summary>
    /// NOTIFICATIONS §7, plan/23 §4: with <c>notify.admin_direct_errors</c> on, a 🔴 line goes to every administrator's
    /// own chat as well as to the group; a 🟡 one never does, and with the setting off (the default) nothing changes.
    /// The setting was catalogued in part 05 and read by nobody until part 21's review. The real notifier is used
    /// here rather than the harness's recording group, because the fan-out is the notifier's own.
    /// </summary>
    [DatabaseFact]
    public async Task ARedLineAlsoReachesEachAdministratorWhenTheSettingSaysSoAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(ARedLineAlsoReachesEachAdministratorWhenTheSettingSaysSoAsync), bot: "main", tuning: Fast);
        await harness.Users.CreateAsync(new NewUser("Оксана Адмін", "+380441234567", RoleCodes.Admin, TelegramUserId: 4242), actorUserId: null);
        await harness.Users.CreateAsync(new NewUser("Богдан Адмін", "+380441234568", RoleCodes.Admin, TelegramUserId: 4243), actorUserId: null);
        await harness.Users.CreateAsync(new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, TelegramUserId: 100), actorUserId: null);
        await harness.SettingsAdministration.SetGlobalAsync(SettingsCatalogue.MonitoringChatId, "-1001234567890", actorUserId: null);
        await harness.ReloadAsync();

        MonitoringGroupNotifier notifier = harness.Services.GetRequiredService<MonitoringGroupNotifier>();
        // Two different red codes, because the aggregator folds a repeat of one code into "×N" (plan/06 §4).
        EventDefinition red = harness.Catalogue.Find(CoreEvents.DatabaseUnavailable)!;
        EventDefinition anotherRed = harness.Catalogue.Find(CoreEvents.BotUnavailable)!;
        EventDefinition yellow = harness.Catalogue.Find(CoreEvents.MaintenanceFailed)!;
        Assert.True(red.Level >= ErrorLevel.Error && anotherRed.Level >= ErrorLevel.Error);
        Assert.Equal(ErrorLevel.Notice, yellow.Level);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        // Off (the default): the group alone.
        await notifier.PostAsync(new MonitoringMessage(red, "CO-1", new IncidentContext(), "перше", now));
        await DrainAsync(harness);
        Assert.Equal([-1001234567890], harness.Transport!.Sent.Select(static message => message.ChatId));

        await harness.SettingsAdministration.SetGlobalAsync(MonitoringGroupNotifier.AdminDirectErrorsSetting, "true", actorUserId: null);
        await harness.ReloadAsync();

        // On: the group and both administrators, never the foreman; and a yellow line stays in the group.
        await notifier.PostAsync(new MonitoringMessage(anotherRed, "CO-2", new IncidentContext(), "друге", now));
        await notifier.PostAsync(new MonitoringMessage(yellow, "CO-3", new IncidentContext(), "третє", now));
        await DrainAsync(harness);

        IReadOnlyList<long> chats = [.. harness.Transport.Sent.Skip(1).Select(static message => message.ChatId).Order()];
        Assert.Equal([-1001234567890, -1001234567890, 4242, 4243], chats);
        Assert.All(
            harness.Transport.Sent.Where(static message => message.ChatId is 4242 or 4243),
            message => Assert.Contains("друге", message.Message.Text, StringComparison.Ordinal));
    }

    /// <summary>
    /// The one line that proves the nightly copy still runs reaches the group at the level everybody runs
    /// (<c>monitoring.level = standard</c>, which shows Info and above). Until 2026-10-02 <c>backup_done</c> was a
    /// Success and so was shown only on «verbose» — a group on the standard level never saw a backup succeed.
    /// </summary>
    [DatabaseFact]
    public async Task ABackupDonePassesTheStandardMonitoringLevelAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(ABackupDonePassesTheStandardMonitoringLevelAsync), bot: "main", tuning: Fast);
        await harness.SettingsAdministration.SetGlobalAsync(SettingsCatalogue.MonitoringChatId, "-1001234567890", actorUserId: null);
        await harness.ReloadAsync();
        MonitoringGroupNotifier notifier = harness.Services.GetRequiredService<MonitoringGroupNotifier>();
        EventDefinition done = harness.Catalogue.Find(CoreEvents.BackupDone)!;
        Assert.Equal(ErrorLevel.Info, done.Level);

        await notifier.PostAsync(new MonitoringMessage(done, "CO-1", new IncidentContext(), "копію зроблено", DateTimeOffset.UtcNow));
        await DrainAsync(harness);

        Assert.Contains(harness.Transport!.Sent, message => message.ChatId == -1001234567890 && message.Message.Text.Contains("копію зроблено", StringComparison.Ordinal));
    }

    private static async Task DrainAsync(MasterDataHarness harness)
    {
        for (int pass = 0; pass < 10; pass++)
        {
            await harness.Worker.RunPassAsync(CancellationToken.None);
        }
    }
}
