namespace IBK.Bots.Core.Abstractions;

/// <summary>
/// Severity of an <see cref="AppError"/> or of a message shown to a user.
/// Rendering for users (UI_KIT §9): <see cref="Success"/> → ✅, <see cref="Info"/> → plain text,
/// <see cref="Notice"/> → ⚠️, <see cref="Error"/> and <see cref="Critical"/> → ❌ (Critical also alerts the admins).
/// </summary>
public enum ErrorLevel
{
    /// <summary>The operation succeeded; used for confirmations.</summary>
    Success = 0,

    /// <summary>Informational, no consequences.</summary>
    Info = 1,

    /// <summary>The operation succeeded with a caveat the user should see.</summary>
    Notice = 2,

    /// <summary>The operation failed; the user needs a next step.</summary>
    Error = 3,

    /// <summary>The operation failed and an administrator has to look at it.</summary>
    Critical = 4,
}
