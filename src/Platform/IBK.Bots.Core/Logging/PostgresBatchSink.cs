using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using IBK.Bots.Core.Data.Logging;
using IBK.Bots.Core.Data.Startup;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Core;
using Serilog.Events;

namespace IBK.Bots.Core.Logging;

/// <summary>
/// The database sink (plan/06 §4, R1): handlers hand over an event and go on with their work. Events land in a bounded
/// channel; one background loop takes up to <see cref="BatchSize"/> of them, waits at most <see cref="FlushInterval"/>
/// for the batch to fill and writes them in a single binary <c>COPY</c>. Nothing here can block a handler, and nothing
/// here throws at one: when the database is unreachable the events are kept for <see cref="BufferFor"/> and then
/// dropped with one line on the console, because a bot that stops serving because it cannot log is worse than a gap.
/// </summary>
public sealed class PostgresBatchSink : ILogEventSink, IAsyncDisposable
{
    /// <summary>How many events may wait; the oldest are dropped first, because the newest explain what is happening now.</summary>
    public const int Capacity = 10_000;

    public const int BatchSize = 200;

    public static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>How long a database outage may last before the events waiting for it are let go.</summary>
    public static readonly TimeSpan BufferFor = TimeSpan.FromSeconds(60);

    /// <summary>How often to try again while the database is down.</summary>
    public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(1);

    /// <summary>How long <see cref="DisposeAsync"/> gives the last batch.</summary>
    public static readonly TimeSpan ShutdownBudget = TimeSpan.FromSeconds(5);

    private readonly Channel<LogEvent> _channel;
    private readonly IServiceProvider _services;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _loop;
    private readonly List<AppLogRow> _waiting = [];

    private IAppLogWriter? _writer;
    private AppLogIds? _ids;
    private long _dropped;
    private long _written;
    private long _outstanding;
    private DateTimeOffset? _outageSince;
    private volatile MigrationState? _migrations;
    private int _closed;

    /// <summary>
    /// Takes the container, not the services: the sink is created while Serilog itself is being built, and resolving
    /// anything that logs (and everything logs) from inside that callback would re-enter the logger factory. The
    /// background loop resolves what it needs once the container is finished.
    /// </summary>
    public PostgresBatchSink(IServiceProvider services)
    {
        _services = services;
        _channel = Channel.CreateBounded<LogEvent>(
            new BoundedChannelOptions(Capacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
            },
            _ =>
            {
                Interlocked.Increment(ref _dropped);
                Interlocked.Decrement(ref _outstanding);
            });
        _loop = Task.Run(() => RunAsync(_stopping.Token));
    }

    /// <summary>How many events were thrown away because nobody could keep up; <c>/metrics</c> shows it.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>How many events reached the database.</summary>
    public long Written => Interlocked.Read(ref _written);

    /// <summary>Whether the database is currently refusing the writes.</summary>
    public bool InOutage => _outageSince is not null;

    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);

        // Writing the log must never produce more log; see LogSuppression.
        if (LogSuppression.IsSuppressed || IsOwnPlumbing(logEvent))
        {
            return;
        }

        Interlocked.Increment(ref _outstanding);
        if (!_channel.Writer.TryWrite(logEvent))
        {
            // The sink has closed (DisposeAsync): the event reaches the console only.
            Interlocked.Decrement(ref _outstanding);
        }
    }

    /// <summary>
    /// Waits until every event handed over so far has been written or let go. Only the tests need this; the
    /// application relies on the loop and on <see cref="DisposeAsync"/>. It counts events rather than looking at the
    /// channel and the batch: an event the loop has taken from the channel and is still turning into a row is in
    /// neither, and the old test for "both empty" said idle right then — on a slow runner, with a message long enough
    /// to take its time through the secret masker, before the row existed (part 21: the first CI run that got this far).
    /// </summary>
    public async Task<bool> WaitForIdleAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (Interlocked.Read(ref _outstanding) == 0)
            {
                return true;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(10), cancellationToken);
        }

        return Interlocked.Read(ref _outstanding) == 0;
    }

    /// <summary>
    /// Writes what is left and stops. Called twice in an ordinary run — by <see cref="LogDrain"/> while the container
    /// can still write, then by the logger at the very end — and the second call does nothing. An event logged in
    /// between reaches the console only: the database log closes with the container.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1)
        {
            return;
        }

        _channel.Writer.TryComplete();
        if (_migrations is not { Completed: true })
        {
            // The migrations never finished (a start that failed), so there is no table to drain into; waiting the
            // whole budget for it only made every failed start five seconds slower.
            await _stopping.CancelAsync();
        }

        try
        {
            await _loop.WaitAsync(ShutdownBudget);
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
        {
            // The last batch did not make it within the budget; shutting down matters more.
        }

        await _stopping.CancelAsync();
        _stopping.Dispose();
    }

    /// <summary>The database's own chatter about the writes this sink performs is not worth storing (and feeds itself).</summary>
    private static bool IsOwnPlumbing(LogEvent logEvent)
    {
        if (logEvent.Level >= LogEventLevel.Warning)
        {
            return false;
        }

        string? source = logEvent.Properties.TryGetValue("SourceContext", out LogEventPropertyValue? value) && value is ScalarValue scalar
            ? scalar.Value?.ToString()
            : null;
        return source is not null
            && (source.StartsWith("Npgsql", StringComparison.Ordinal)
                || source.StartsWith("Microsoft.EntityFrameworkCore.Database", StringComparison.Ordinal));
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        try
        {
            MigrationState migrations = _migrations = _services.GetRequiredService<MigrationState>();
            _writer = _services.GetRequiredService<IAppLogWriter>();
            _ids = _services.GetRequiredService<AppLogIds>();

            // Made after the writer and the allocator, so the container disposes it — and with it this sink — first.
            _services.GetService<LogDrain>()?.Attach(this);

            // The table exists only after the migrations, which run while the process is already logging.
            await migrations.WaitForCompletionAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException)
        {
            // No database layer in this process (a test host, a tool): the events simply stay unwritten.
            Report($"the log sink has no database to write to: {exception.Message}");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // A batch that could not be written waits here, not on the channel: otherwise a failed flush would
                // only be retried when somebody happened to log again, and a quiet outage would never end.
                if (_waiting.Count == 0 && !await _channel.Reader.WaitToReadAsync(stoppingToken))
                {
                    break;
                }

                await CollectAsync(stoppingToken);
                await FlushAsync(stoppingToken);
                if (InOutage)
                {
                    // A database that refuses a connection refuses it instantly; without this the loop would spin.
                    await Task.Delay(RetryInterval, stoppingToken);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                // The container is disposing around us — the id allocator or the connections have already gone. There
                // is nothing left to write with, so the loop stops instead of reporting the same thing every pass.
                // Shutdown is noisy enough without the log sink complaining about the shutdown.
                break;
            }
            catch (Exception exception)
            {
                // The sink is the last place that may take the process down.
                Report($"the log sink failed and kept going: {exception.Message}");
            }
        }

        await DrainAsync();
    }

    /// <summary>Takes up to a batch, giving stragglers <see cref="FlushInterval"/> to join so a quiet minute is not a write per line.</summary>
    private async Task CollectAsync(CancellationToken stoppingToken)
    {
        using CancellationTokenSource debounce = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        debounce.CancelAfter(FlushInterval);
        try
        {
            while (_waiting.Count < BatchSize)
            {
                if (_channel.Reader.TryRead(out LogEvent? logEvent))
                {
                    _waiting.Add(await ToRowOrLetGoAsync(logEvent, stoppingToken));
                    continue;
                }

                if (!await _channel.Reader.WaitToReadAsync(debounce.Token))
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            // The debounce expired: write what we have.
        }
    }

    /// <summary>An event that cannot become a row (no id, the host stopping) is lost here, and counted as gone.</summary>
    private async Task<AppLogRow> ToRowOrLetGoAsync(LogEvent logEvent, CancellationToken cancellationToken)
    {
        try
        {
            return await ToRowAsync(logEvent, cancellationToken);
        }
        catch
        {
            Interlocked.Decrement(ref _outstanding);
            throw;
        }
    }

    private async Task<AppLogRow> ToRowAsync(LogEvent logEvent, CancellationToken cancellationToken)
    {
        // An incident already told a person its code, so its row keeps the id that code encodes.
        long id = LogEventMapper.PreAssignedId(logEvent) ?? await _ids!.NextAsync(cancellationToken);
        return LogEventMapper.ToRow(logEvent, id);
    }

    private async Task FlushAsync(CancellationToken stoppingToken)
    {
        if (_waiting.Count == 0)
        {
            return;
        }

        using IDisposable _ = LogSuppression.Enter();
        try
        {
            int written = await _writer!.WriteAsync(_waiting, stoppingToken);
            Interlocked.Add(ref _written, written);
            Interlocked.Add(ref _outstanding, -_waiting.Count);
            _waiting.Clear();
            EndOutage();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            BeginOutage(exception);
        }
    }

    private void BeginOutage(Exception exception)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _outageSince ??= now;
        if (now - _outageSince > BufferFor)
        {
            // The events kept for the outage are let go in one piece, with one line that says how many.
            Report($"the database was unreachable for {(now - _outageSince.Value).TotalSeconds:F0} s: {_waiting.Count} log event(s) dropped ({exception.Message})");
            Interlocked.Add(ref _dropped, _waiting.Count);
            Interlocked.Add(ref _outstanding, -_waiting.Count);
            _waiting.Clear();
            _outageSince = now;
        }
    }

    private void EndOutage()
    {
        if (_outageSince is not { } since)
        {
            return;
        }

        Report($"the database is writable again; the log has a gap of {(DateTimeOffset.UtcNow - since).TotalSeconds:F0} s");
        _outageSince = null;
    }

    /// <summary>The last chance to write whatever is left, with its own budget, while the host shuts down.</summary>
    private async Task DrainAsync()
    {
        if (_writer is null || _ids is null)
        {
            return;
        }

        using CancellationTokenSource budget = new(ShutdownBudget);
        try
        {
            while (_channel.Reader.TryRead(out LogEvent? logEvent) && _waiting.Count < Capacity)
            {
                _waiting.Add(await ToRowOrLetGoAsync(logEvent, budget.Token));
            }

            await FlushAsync(budget.Token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Report($"the last log batch was lost during shutdown: {exception.Message}");
        }
        catch (OperationCanceledException)
        {
            Report("the last log batch did not fit into the shutdown budget");
        }
    }

    /// <summary>The console is the only place left when the log itself is the thing that is broken.</summary>
    private static void Report(string message)
    {
        string line = string.Create(CultureInfo.InvariantCulture, $"[{DateTimeOffset.UtcNow:HH:mm:ss} LOG] {message}");
        Console.Error.WriteLine(line);
        Serilog.Debugging.SelfLog.WriteLine("{0}", line);
    }
}
