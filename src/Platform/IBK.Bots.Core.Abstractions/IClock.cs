namespace IBK.Bots.Core.Abstractions;

/// <summary>
/// The only source of "now" for application code, so that time-dependent behaviour is testable
/// (<c>ControllableClock</c> in <c>IBK.Bots.Testing</c>). The database stores UTC; display conversion
/// to Europe/Kyiv is a rendering concern (00_OVERVIEW §5.4).
/// </summary>
public interface IClock
{
    /// <summary>Current instant in UTC.</summary>
    DateTimeOffset UtcNow { get; }
}
