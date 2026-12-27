namespace IBK.Bots.Core.Logging;

/// <summary>
/// Closes the database sink while the container can still write to the database. The logger owns the sink and
/// outlives the container, so until part 21's deployment the last batch of every process was collected after the id
/// allocator had been disposed — lost, and reported as lost on the console, on every <c>--migrate-only</c> and every
/// container stop. The container disposes its singletons in the reverse of the order it made them, and the sink asks
/// for this one right after the allocator and the writer, so this one is disposed before either of them.
/// </summary>
public sealed class LogDrain : IAsyncDisposable
{
    private PostgresBatchSink? _sink;

    /// <summary>Called by the sink's background loop once it holds the writer and the allocator.</summary>
    internal void Attach(PostgresBatchSink sink) => _sink = sink;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _sink, null) is { } sink)
        {
            await sink.DisposeAsync();
        }
    }
}
