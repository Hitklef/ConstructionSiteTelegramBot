namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.counters</c> (DB_SCHEMA §1.2): service-side sequences that are not per object, such as the delivery number.
/// Read and incremented in one statement, so two processes never hand out the same number.
/// </summary>
public sealed class Counter
{
    public required string Key { get; set; }

    public long Value { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
