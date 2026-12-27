using IBK.Bots.Core.Abstractions;

namespace IBK.Bots.Core.Time;

/// <summary>Production <see cref="IClock"/>: the machine clock in UTC.</summary>
public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
