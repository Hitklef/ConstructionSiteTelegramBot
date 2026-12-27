using System.Globalization;
using Serilog.Events;
using Serilog.Formatting;

namespace IBK.Bots.Core.Logging;

/// <summary>
/// A text formatter that runs another formatter and passes its output through <see cref="SecretMasker"/> before it
/// reaches the sink (SECURITY §4, part 24). The database sink and the monitoring formatter scrub what they store on
/// their own; this is for the sinks that write text — the console the container runtime collects — so that no sink
/// is the one that kept the token.
/// </summary>
public sealed class ScrubbingFormatter(ITextFormatter inner) : ITextFormatter
{
    private readonly ITextFormatter _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public void Format(LogEvent logEvent, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(output);

        using StringWriter buffer = new(CultureInfo.InvariantCulture);
        _inner.Format(logEvent, buffer);
        output.Write(SecretMasker.Scrub(buffer.ToString()));
    }
}
