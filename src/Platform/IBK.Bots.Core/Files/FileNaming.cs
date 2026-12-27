using System.Globalization;
using System.Text;

namespace IBK.Bots.Core.Files;

/// <summary>
/// What a file is called on Drive and in the buffer (plan/12 §4): <c>&lt;YYYY-MM-DD&gt;_&lt;subject&gt;_p&lt;N&gt;.&lt;ext&gt;</c>,
/// so that a folder listing reads like a ledger — <c>2026-09-11_exp-000123_p1.jpg</c>, <c>2026-09-10_РН-4512_Будпостач_p1.jpg</c>.
/// The subject is the module's, sanitised here (Drive forbids only <c>/</c>, we also drop what
/// a Windows explorer would choke on and every control character); the whole name stays under 100 characters.
/// </summary>
public static class FileNaming
{
    public const int MaxNameLength = 100;

    public const int MaxSubjectLength = 60;

    private const string FallbackSubject = "file";

    /// <summary>The Drive name of a file.</summary>
    public static string DriveName(DateOnly date, string subjectLabel, int pageNo, string mime)
    {
        StringBuilder name = new(MaxNameLength);
        name.Append(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        name.Append('_').Append(Subject(subjectLabel));
        if (pageNo > 0)
        {
            name.Append("_p").Append(pageNo.ToString(CultureInfo.InvariantCulture));
        }

        string extension = Extension(mime);
        if (name.Length + extension.Length > MaxNameLength)
        {
            name.Length = MaxNameLength - extension.Length;
        }

        return name.Append(extension).ToString();
    }

    /// <summary>The month folder of a file: <c>2026-09</c>.</summary>
    public static string MonthFolder(DateOnly date) => date.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>The folder of an object: <c>SON — Сонячний</c>.</summary>
    public static string ObjectFolder(string code, string name) => Subject($"{code} — {name}", 80);

    /// <summary>
    /// The name of the local copy: Telegram's unique id when there is one (the same file twice is the same name), a
    /// fresh id otherwise, and the extension the media type implies — never anything a sender chose.
    /// </summary>
    public static string BufferName(string? telegramFileUniqueId, string mime)
    {
        string stem = string.IsNullOrWhiteSpace(telegramFileUniqueId)
            ? Guid.CreateVersion7().ToString("N")
            : Safe(telegramFileUniqueId, 96);
        return stem + Extension(mime);
    }

    /// <summary>The extension a media type implies; <c>.bin</c> for one nobody expected.</summary>
    public static string Extension(string? mime) => (mime ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant() switch
    {
        "image/jpeg" or "image/jpg" or "image/pjpeg" => ".jpg",
        "image/png" => ".png",
        "image/webp" => ".webp",
        "image/heic" => ".heic",
        "image/heif" => ".heif",
        "image/gif" => ".gif",
        "image/tiff" => ".tiff",
        "image/bmp" => ".bmp",
        "application/pdf" => ".pdf",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" => ".xlsx",
        "text/csv" => ".csv",
        "application/zip" => ".zip",
        "application/octet-stream" => ".bin",
        _ => ".bin",
    };

    /// <summary>The subject as it appears in a name: sanitised, trimmed, never empty.</summary>
    public static string Subject(string? label, int maxLength = MaxSubjectLength)
    {
        string safe = Safe(label, maxLength);
        return safe.Length == 0 ? FallbackSubject : safe;
    }

    private static string Safe(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        StringBuilder cleaned = new(Math.Min(value.Length, maxLength));
        bool lastWasSpace = true;
        foreach (char character in value.Trim())
        {
            if (cleaned.Length >= maxLength)
            {
                break;
            }

            if (char.IsControl(character) || character is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
            {
                cleaned.Append('-');
                lastWasSpace = false;
                continue;
            }

            if (char.IsWhiteSpace(character))
            {
                if (!lastWasSpace)
                {
                    cleaned.Append(' ');
                }

                lastWasSpace = true;
                continue;
            }

            cleaned.Append(character);
            lastWasSpace = false;
        }

        return cleaned.ToString().Trim(' ', '.', '-');
    }
}
