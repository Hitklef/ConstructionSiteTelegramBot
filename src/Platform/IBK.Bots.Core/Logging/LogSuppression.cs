namespace IBK.Bots.Core.Logging;

/// <summary>
/// Stops the log from logging about itself. Writing a batch of events goes through Npgsql, Npgsql logs what it did,
/// and those lines would become new events to write — a loop that never settles. Everything the sink does runs inside
/// <see cref="Enter"/>, and events raised on that flow are dropped instead of enqueued.
/// </summary>
internal static class LogSuppression
{
    private static readonly AsyncLocal<bool> Suppressed = new();

    public static bool IsSuppressed => Suppressed.Value;

    public static IDisposable Enter()
    {
        Suppressed.Value = true;
        return new Leave();
    }

    private sealed class Leave : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                Suppressed.Value = false;
                _disposed = true;
            }
        }
    }
}
