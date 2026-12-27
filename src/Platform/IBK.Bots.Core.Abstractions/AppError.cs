namespace IBK.Bots.Core.Abstractions;

/// <summary>
/// A failure the application knows how to talk about: a stable code from the event catalogue
/// (part 06, e.g. <c>expenses.write_failed</c>), a level, and a technical detail for logs.
/// The human text for users lives in resources under the code (and <c>&lt;code&gt;.next</c> for the next step),
/// never here.
/// </summary>
/// <param name="Code">Stable code in the form <c>domain.problem</c>.</param>
/// <param name="Level">Severity.</param>
/// <param name="Detail">Technical description without jargon and without secrets; stack traces never go here.</param>
public sealed record AppError(string Code, ErrorLevel Level, string Detail)
{
    /// <summary>Root cause for logs only; never rendered to a user.</summary>
    public Exception? Cause { get; init; }

    public override string ToString() => $"[{Code}/{Level}] {Detail}";
}
