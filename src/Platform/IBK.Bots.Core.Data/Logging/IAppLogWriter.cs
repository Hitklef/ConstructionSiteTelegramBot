namespace IBK.Bots.Core.Data.Logging;

/// <summary>
/// Where a batch of log rows goes. The batch sink depends on this and not on the store, because the write is the one
/// step that can fail on its own (a database that went away, a server that cannot do binary <c>COPY</c>) and the sink's
/// whole job is to survive that — which is also what makes the behaviour testable without taking a database away.
/// </summary>
public interface IAppLogWriter
{
    /// <summary>Writes the batch and returns how many rows landed; throws when the database is unreachable.</summary>
    Task<int> WriteAsync(IReadOnlyList<AppLogRow> rows, CancellationToken cancellationToken);
}
