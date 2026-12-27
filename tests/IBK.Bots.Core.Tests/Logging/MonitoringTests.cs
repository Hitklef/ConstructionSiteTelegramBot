using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Incidents;
using IBK.Bots.Core.Localization;
using IBK.Bots.Testing;

namespace IBK.Bots.Core.Tests.Logging;

/// <summary>
/// What the monitoring group sees (ARCHITECTURE §5, plan/06 §7 A04): three scannable lines, and a failure that
/// repeats folded into one message that says how many times it happened.
/// </summary>
public sealed class MonitoringTests
{
    private static readonly EventDefinition Failure =
        new("expenses.failed", ErrorLevel.Error, ModuleCodes.Expenses, "event.expenses.failed", "monitoring.expenses.failed", NeedsHuman: true);

    private static readonly EventDefinition Notice =
        new(CoreEvents.MaintenanceFailed, ErrorLevel.Notice, ModuleCodes.Core, "event.core.maintenance_failed", "monitoring.core.maintenance_failed");

    /// <summary>A04: twelve identical failures within five minutes are one message and then one "×12".</summary>
    [Fact]
    public void TwelveIdenticalFailuresBecomeOneMessageAndOneCount()
    {
        ControllableClock clock = new();
        MonitoringAggregator aggregator = new(clock);

        int sentNow = 0;
        for (int i = 0; i < 12; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(10));
            if (aggregator.ShouldSendNow(Message(Failure, clock.UtcNow)))
            {
                sentNow++;
            }
        }

        Assert.Equal(1, sentNow);
        Assert.Equal(1, aggregator.OpenWindows);
        Assert.Empty(aggregator.Due());

        clock.Advance(MonitoringAggregator.WindowDuration);
        (MonitoringMessage Message, int Repeated) due = Assert.Single(aggregator.Due());
        Assert.Equal(12, due.Repeated);
        Assert.Equal(0, aggregator.OpenWindows);
    }

    /// <summary>A different code is never folded into another one: aggregation may not hide a new problem.</summary>
    [Fact]
    public void ADifferentCodeIsAlwaysItsOwnMessage()
    {
        ControllableClock clock = new();
        MonitoringAggregator aggregator = new(clock);

        Assert.True(aggregator.ShouldSendNow(Message(Failure, clock.UtcNow)));
        Assert.True(aggregator.ShouldSendNow(Message(Notice, clock.UtcNow)));
        Assert.Equal(2, aggregator.OpenWindows);
    }

    /// <summary>After the window closes the next one of the same kind is sent at once, not counted silently.</summary>
    [Fact]
    public void TheNextWindowStartsWithAMessageAgain()
    {
        ControllableClock clock = new();
        MonitoringAggregator aggregator = new(clock);

        Assert.True(aggregator.ShouldSendNow(Message(Failure, clock.UtcNow)));
        clock.Advance(MonitoringAggregator.WindowDuration + TimeSpan.FromSeconds(1));
        Assert.True(aggregator.ShouldSendNow(Message(Failure, clock.UtcNow)));
    }

    /// <summary>A single occurrence reports nothing when its window closes — it was already sent.</summary>
    [Fact]
    public void ASingleOccurrenceIsNotRepeated()
    {
        ControllableClock clock = new();
        MonitoringAggregator aggregator = new(clock);

        aggregator.ShouldSendNow(Message(Failure, clock.UtcNow));
        clock.Advance(MonitoringAggregator.WindowDuration);

        Assert.Empty(aggregator.Due());
    }

    /// <summary>The three lines of ARCHITECTURE §5: what and where, what happened, what to quote.</summary>
    [Fact]
    public void TheMessageIsThreeScannableLines()
    {
        MonitoringFormatter formatter = new(Texts.CreateDefault(), new EmptyDirectory(), new EmptyDirectory(), TimeZoneInfo.Utc);
        MonitoringMessage message = new(
            Failure,
            "EX-3F7K",
            new IncidentContext(ModuleCodes.Expenses, TelegramUserId: 42),
            "Помилка обробки витрати: таблиця не відповідає",
            new DateTimeOffset(2026, 9, 17, 14, 32, 0, TimeSpan.Zero));

        string[] lines = formatter.Format(message).Split('\n');

        Assert.Equal(3, lines.Length);
        Assert.Equal("🔴 Витрати · 14:32 · tg:42 · без об'єкта", lines[0]);
        Assert.Equal("Помилка обробки витрати: таблиця не відповідає", lines[1]);
        Assert.Equal("Код EX-3F7K", lines[2]);
    }

    [Fact]
    public void ARepeatedMessageCarriesItsCount()
    {
        MonitoringFormatter formatter = new(Texts.CreateDefault(), new EmptyDirectory(), new EmptyDirectory(), TimeZoneInfo.Utc);
        MonitoringMessage message = new(Failure, "EX-3F7K", new IncidentContext(ModuleCodes.Expenses), "щось", DateTimeOffset.UtcNow);

        Assert.Contains("×12", formatter.Format(message, repeated: 12), StringComparison.Ordinal);
        Assert.DoesNotContain("×", formatter.Format(message), StringComparison.Ordinal);
    }

    /// <summary>The colour is the level: a foreman's failure is red, a caveat is yellow, a note is green.</summary>
    [Theory]
    [InlineData(ErrorLevel.Critical, "🔴")]
    [InlineData(ErrorLevel.Error, "🔴")]
    [InlineData(ErrorLevel.Notice, "🟡")]
    [InlineData(ErrorLevel.Info, "🟢")]
    public void TheColourFollowsTheLevel(ErrorLevel level, string expected) =>
        Assert.Equal(expected, (Failure with { Level = level }).Light);

    private static MonitoringMessage Message(EventDefinition definition, DateTimeOffset at) =>
        new(definition, "EX-0", new IncidentContext(definition.ModuleCode), "щось сталося", at);

    /// <summary>Nobody and nothing is known: the formatter still has to produce a readable line.</summary>
    private sealed class EmptyDirectory : IUserDirectory, IObjectDirectory
    {
        public UserInfo? FindByTelegramUserId(long telegramUserId) => null;

        public UserInfo? FindByPhone(string phone) => null;

        UserInfo? IUserDirectory.FindById(long userId) => null;

        IReadOnlyList<UserInfo> IUserDirectory.All() => [];

        public IReadOnlyList<UserInfo> WithRole(string roleCode) => [];

        public IReadOnlyList<UserInfo> AssignedTo(long objectId) => [];

        ObjectInfo? IObjectDirectory.FindById(long objectId) => null;

        public ObjectInfo? FindByCode(string code) => null;

        public ObjectInfo? FindByName(string name) => null;

        public IReadOnlyList<ObjectInfo> Active() => [];

        IReadOnlyList<ObjectInfo> IObjectDirectory.All() => [];

        public IReadOnlyList<ObjectInfo> ForUser(long userId) => [];
    }
}
