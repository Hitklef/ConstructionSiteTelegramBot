using System.Text;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Testing;

namespace IBK.Bots.Core.Tests.Dispatch;

/// <summary>
/// The things that protect the process and the things a user could forge (UI_KIT §3, SECURITY §4): the callback
/// layout, the prefix table, the flood guard, the handler limits and the heavy-operation gate. None of these needs a
/// database, and all of them are the kind of code that is only ever exercised on a bad day — so they are tested on a
/// good one.
/// </summary>
public sealed class CallbackAndLimitTests
{
    [Theory]
    [InlineData("ex:ok:17", "ex", "ok", 17L, null)]
    [InlineData("co:page:0:next", "co", "page", 0L, "next")]
    [InlineData("ap:approve:9912", "ap", "approve", 9912L, null)]
    public void AWellFormedPayloadIsReadBack(string text, string prefix, string action, long id, string? argument)
    {
        Assert.True(CallbackData.TryParse(text, out CallbackData? data));
        Assert.Equal(new CallbackData(prefix, action, id, argument), data);
        Assert.Equal(text, data!.Render());
    }

    /// <summary>SECURITY §4: no input may make the parser throw, and nothing malformed may be accepted.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(":")]
    [InlineData("ex")]
    [InlineData("ex:ok")]
    [InlineData("zz:ok:1")]                       // a prefix nobody owns
    [InlineData("ex:ok:-1")]                      // ids are never negative
    [InlineData("ex:ok:9999999999999999999999")]  // not a number at all
    [InlineData("ex:OK:1")]                       // actions are lower case
    [InlineData("ex:ok:1:a:b")]                   // an argument may not contain a colon
    [InlineData("ex:ok:1:'; DROP TABLE core.users--")]
    [InlineData("ex:пуск:1")]
    public void AnythingElseIsSimplyNotACallback(string? text)
    {
        Assert.False(CallbackData.TryParse(text, out CallbackData? data));
        Assert.Null(data);
    }

    [Fact]
    public void APayloadThatWouldNotFitOnAButtonIsRefusedWhenItIsBuilt()
    {
        CallbackData tooLong = new("ex", new string('a', 17), 1);
        Assert.False(tooLong.IsRenderable(out string? problem));
        Assert.Contains("1-16 characters", problem, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => tooLong.Render());
    }

    [Fact]
    public void EveryRenderablePayloadFitsInTelegramsSixtyFourBytes()
    {
        string payload = CallbackData.Render("mt", "confirm_item", long.MaxValue, "page_10");
        Assert.True(Encoding.UTF8.GetByteCount(payload) <= CallbackData.MaxBytes);
    }

    [Fact]
    public void ThePrefixTableAndTheModuleCodesAgree()
    {
        Assert.Equal(ModuleCodes.Expenses, CallbackPrefixes.ModuleOf("ex"));
        Assert.Equal(ModuleCodes.Core, CallbackPrefixes.ModuleOf("ap"));
        Assert.Equal(ModuleCodes.Core, CallbackPrefixes.ModuleOf(null));
        Assert.All(CallbackPrefixes.All, prefix => Assert.Equal(CallbackData.PrefixLength, prefix.Length));
    }

    [Fact]
    public void TwoHandlersClaimingOnePrefixStopTheProcess()
    {
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(
            () => new CallbackRouter([new Handler("ex"), new Handler("ex")]));
        Assert.Contains("\"ex\"", failure.Message, StringComparison.Ordinal);

        Assert.Throws<InvalidOperationException>(() => new CallbackRouter([new Handler("zz")]));
    }

    [Fact]
    public void TheRouterFindsTheOwnerAndAdmitsWhenThereIsNone()
    {
        CallbackRouter router = new([new Handler("ex")]);
        Assert.Equal(["ex"], router.Prefixes);

        Assert.True(router.TryRoute(TestUpdates.Callback("ex:ok:1"), out ICallbackHandler? handler, out CallbackData? data));
        Assert.Equal("ex", handler!.Prefix);
        Assert.Equal("ok", data!.Action);

        Assert.False(router.TryRoute(TestUpdates.Callback("st:ok:1"), out _, out _));
        Assert.False(router.TryRoute(TestUpdates.Callback("nonsense"), out _, out _));
        Assert.False(router.TryRoute(TestUpdates.Text("not a callback"), out _, out _));
    }

    /// <summary>SECURITY §4: twenty updates in ten seconds, and the twenty-first is dropped rather than queued.</summary>
    [Fact]
    public void TheFloodGuardDropsWhatIsOverTheLimitAndSaysSoOnceAMinute()
    {
        ControllableClock clock = new();
        FloodGuard guard = new(new FixedSettings(), clock);

        for (int index = 0; index < 20; index++)
        {
            Assert.True(guard.Check(TestUpdates.Text($"{index}")).Allowed);
        }

        FloodDecision refused = guard.Check(TestUpdates.Text("one too many"));
        Assert.False(refused.Allowed);
        Assert.True(refused.Notify);

        // The notice itself must not become the flood.
        Assert.False(guard.Check(TestUpdates.Text("and another")).Notify);

        // The window slides: ten seconds later the same person is served again.
        clock.Advance(TimeSpan.FromSeconds(11));
        Assert.True(guard.Check(TestUpdates.Text("later")).Allowed);
    }

    [Fact]
    public void ThreeMinutesOfFloodingIsReportedOnce()
    {
        ControllableClock clock = new();
        FloodGuard guard = new(new FixedSettings(), clock);
        List<bool> reported = [];

        for (int minute = 0; minute < 4; minute++)
        {
            for (int index = 0; index < 25; index++)
            {
                FloodDecision decision = guard.Check(TestUpdates.Text($"{minute}:{index}"));
                if (!decision.Allowed && decision.Abuse)
                {
                    reported.Add(true);
                }
            }

            clock.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.Single(reported);
    }

    [Fact]
    public void PhotosHaveTheirOwnSlowerLimit()
    {
        ControllableClock clock = new();
        FloodGuard guard = new(new FixedSettings(), clock);

        for (int index = 0; index < 5; index++)
        {
            Assert.True(guard.Check(TestUpdates.Photo($"file-{index}")).Allowed);
        }

        Assert.False(guard.Check(TestUpdates.Photo("file-6")).Allowed);
        // Text still gets through: the person is not silenced, only their camera is.
        Assert.True(guard.Check(TestUpdates.Text("can I still write?")).Allowed);
    }

    [Fact]
    public void QuietAccountsAreForgotten()
    {
        ControllableClock clock = new();
        FloodGuard guard = new(new FixedSettings(), clock);

        guard.Check(TestUpdates.Text("hello", telegramUserId: 1));
        Assert.Equal(1, guard.Watching);

        clock.Advance(FloodGuard.Idle + TimeSpan.FromMinutes(1));
        guard.Sweep();
        Assert.Equal(0, guard.Watching);
    }

    /// <summary>The limits are settings, so an admin raising one takes effect without a restart.</summary>
    [Fact]
    public async Task AHandlerLimitRaisedAtRuntimeAdmitsTheNextWaiterAsync()
    {
        FixedSettings settings = new() { ModuleHandlers = 1 };
        HandlerLimits limits = new(settings);

        IDisposable first = await limits.EnterAsync(ModuleCodes.Expenses, CancellationToken.None);
        Task<IDisposable> second = limits.EnterAsync(ModuleCodes.Expenses, CancellationToken.None);
        Assert.False(second.IsCompleted);

        settings.ModuleHandlers = 4;
        first.Dispose();
        (await second).Dispose();

        Assert.Equal(0, limits.InFlight);
    }

    /// <summary>One module at its limit does not take slots from another (the reason the module gate comes first).</summary>
    [Fact]
    public async Task OneBusyModuleDoesNotBlockAnotherAsync()
    {
        FixedSettings settings = new() { ModuleHandlers = 1, TotalHandlers = 8 };
        HandlerLimits limits = new(settings);

        using IDisposable expenses = await limits.EnterAsync(ModuleCodes.Expenses, CancellationToken.None);
        Task<IDisposable> queued = limits.EnterAsync(ModuleCodes.Expenses, CancellationToken.None);
        using IDisposable staffing = await limits.EnterAsync(ModuleCodes.Staffing, CancellationToken.None);

        Assert.False(queued.IsCompleted);
        Assert.Equal(2, limits.InFlight);
    }

    /// <summary>SECURITY §4: a person with three photos in flight is told to wait, not queued behind themselves.</summary>
    [Fact]
    public async Task TheHeavyGateRefusesAFourthPhotoFromTheSamePersonAsync()
    {
        FixedSettings settings = new() { HeavyPerUser = 3, HeavyPerModule = 8 };
        HeavyOpGate gate = new(settings);

        List<IDisposable> leases = [];
        for (int index = 0; index < 3; index++)
        {
            IDisposable? lease = await gate.TryAcquireAsync(ModuleCodes.Expenses, 42, CancellationToken.None);
            Assert.NotNull(lease);
            leases.Add(lease!);
        }

        Assert.Null(await gate.TryAcquireAsync(ModuleCodes.Expenses, 42, CancellationToken.None));
        // Somebody else is unaffected.
        Assert.NotNull(await gate.TryAcquireAsync(ModuleCodes.Expenses, 43, CancellationToken.None));

        leases[0].Dispose();
        Assert.NotNull(await gate.TryAcquireAsync(ModuleCodes.Expenses, 42, CancellationToken.None));
    }

    /// <summary>Part 12: the platform's own jobs have no person to protect — they only meet the module limit.</summary>
    [Fact]
    public async Task ThePlatformItselfHasNoPerPersonCapButStillWaitsForAModuleSlotAsync()
    {
        FixedSettings settings = new() { HeavyPerUser = 1, HeavyPerModule = 2 };
        HeavyOpGate gate = new(settings);

        IDisposable? first = await gate.TryAcquireAsync(ModuleCodes.Core, HeavyOpCallers.Platform, CancellationToken.None);
        IDisposable? second = await gate.TryAcquireAsync(ModuleCodes.Core, HeavyOpCallers.Platform, CancellationToken.None);
        Assert.NotNull(first);
        Assert.NotNull(second); // a person would have been refused here
        Assert.Equal(2, gate.InFlight);

        // The module's two slots are taken: the third waits instead of being refused.
        Task<IDisposable?> third = gate.TryAcquireAsync(ModuleCodes.Core, HeavyOpCallers.Platform, CancellationToken.None);
        await Task.Delay(100);
        Assert.False(third.IsCompleted);
        first!.Dispose();
        Assert.NotNull(await third);

        second!.Dispose();
        (await third)!.Dispose();
        Assert.Equal(0, gate.InFlight);
    }

    private sealed class Handler(string prefix) : ICallbackHandler
    {
        public string Prefix => prefix;

        public Task<string?> HandleAsync(CallbackData data, IncomingUpdate update, CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);
    }

    /// <summary>The settings the limits read, without a database; every value is changeable during a test.</summary>
    private sealed class FixedSettings : ISettings
    {
        public int ModuleHandlers { get; set; } = 8;

        public int TotalHandlers { get; set; } = 32;

        public int HeavyPerModule { get; set; } = 2;

        public int HeavyPerUser { get; set; } = 3;

        public T Resolve<T>(string key, long? userId = null, long? objectId = null)
        {
            int value = key switch
            {
                HandlerLimits.ModuleKey => ModuleHandlers,
                HandlerLimits.TotalKey => TotalHandlers,
                HeavyOpGate.ModuleKey => HeavyPerModule,
                HeavyOpGate.PerUserKey => HeavyPerUser,
                FloodGuard.UpdatesKey => 20,
                FloodGuard.PhotosKey => 5,
                _ => 0,
            };
            return (T)Convert.ChangeType(value, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
        }

        public string? ResolveRaw(string key, long? userId = null, long? objectId = null) => null;

        public IReadOnlyList<SettingDescriptor> All() => [];

        public SettingDescriptor? Describe(string key) => null;
    }
}
