using System.Globalization;
using System.Text.RegularExpressions;

namespace IBK.Bots.Ai.Vision;

/// <summary>Result of <c>tesseract --psm 0</c> (orientation and script detection).</summary>
internal sealed record TesseractOrientation(int RotateDegrees, double Confidence)
{
    public static readonly TesseractOrientation Upright = new(0, 0);

    /// <summary>Clockwise rotation that makes the text upright, or 0 when the image should be left alone.</summary>
    public int RotationToApply(double minimumConfidence) =>
        RotateDegrees is 90 or 180 or 270 && Confidence >= minimumConfidence ? RotateDegrees : 0;
}

internal static partial class TesseractOrientationParser
{
    public static TesseractOrientation Parse(string? osdOutput)
    {
        if (string.IsNullOrWhiteSpace(osdOutput))
        {
            return TesseractOrientation.Upright;
        }

        Match rotate = RotateRegex().Match(osdOutput);
        Match confidence = ConfidenceRegex().Match(osdOutput);
        if (!rotate.Success)
        {
            return TesseractOrientation.Upright;
        }

        int degrees = int.Parse(rotate.Groups[1].Value, CultureInfo.InvariantCulture) % 360;
        double parsedConfidence = confidence.Success &&
            double.TryParse(confidence.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                ? value
                : 0;

        return new TesseractOrientation(degrees, parsedConfidence);
    }

    [GeneratedRegex(@"^\s*Rotate:\s*(\d+)", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex RotateRegex();

    [GeneratedRegex(@"^\s*Orientation confidence:\s*([\d.]+)", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex ConfidenceRegex();
}
