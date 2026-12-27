namespace IBK.Bots.Core.Data.Startup;

/// <summary>
/// The database cannot be reached, migrated or trusted (plan/04 §5): the Host prints <see cref="Exception.Message"/>, logs the
/// cause and exits with code 2, so that <c>docker compose logs</c> explains the failed start and the orchestrator restarts.
/// </summary>
public sealed class DatabaseStartupException : Exception
{
    /// <summary>Process exit code reserved for database failures (1 = configuration, plan/01 §5).</summary>
    public const int ExitCode = 2;

    public DatabaseStartupException()
    {
    }

    public DatabaseStartupException(string message)
        : base(message)
    {
    }

    public DatabaseStartupException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
