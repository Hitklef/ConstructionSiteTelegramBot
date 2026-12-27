namespace IBK.Bots.Host;

/// <summary>
/// A startup failure with a ready human explanation: the process prints <see cref="Exception.Message"/>
/// and exits with code 1 without a stack trace (plan/01 §5).
/// </summary>
internal sealed class StartupException : Exception
{
    public StartupException()
    {
    }

    public StartupException(string message)
        : base(message)
    {
    }

    public StartupException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
