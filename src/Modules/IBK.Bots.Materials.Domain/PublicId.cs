using System.Globalization;

namespace IBK.Bots.Materials.Domain;

/// <summary>
/// The number a request is called by (DB_SCHEMA §4): the object's code, a dash, and a five-digit sequence —
/// <c>SON-00045</c>. It is what a foreman reads out on the phone and what the office types into a search box, so it
/// is short, says which site it belongs to, and never changes.
/// </summary>
public static class PublicId
{
    /// <summary>How many digits the sequence is padded to; the 100 000th request of one site simply gets six.</summary>
    public const int Digits = 5;

    /// <summary>The longest id the column holds — an object code of 16 plus the dash plus a long sequence.</summary>
    public const int MaximumLength = 32;

    /// <summary>Builds the number. The code is upper-cased, because a site's code is written in capitals.</summary>
    public static string Of(string objectCode, long sequence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(objectCode);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sequence);

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{objectCode.Trim().ToUpperInvariant()}-{sequence.ToString(CultureInfo.InvariantCulture).PadLeft(Digits, '0')}");
    }

    /// <summary>The counter key this object's numbers come from (<c>ICounters</c>, one row per object).</summary>
    public static string CounterKey(long objectId) =>
        string.Create(CultureInfo.InvariantCulture, $"materials.request.{objectId}");
}
