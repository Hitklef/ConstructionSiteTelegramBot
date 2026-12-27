using System.Globalization;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Resilience;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Ai.Vision;

/// <summary>What the gate measured; <see cref="RejectionCode"/> is set when the photo is not worth the tools' time.</summary>
/// <param name="RejectionCode"><see cref="VisionCodes.PhotoTooDark"/>, <see cref="VisionCodes.PhotoBlurry"/> or <see langword="null"/>.</param>
/// <param name="Brightness">Mean brightness, 0–1; <see langword="null"/> when it could not be measured.</param>
/// <param name="Sharpness">Standard deviation of the Laplacian; <see langword="null"/> when it could not be measured.</param>
internal sealed record PhotoQuality(string? RejectionCode, double? Brightness, double? Sharpness)
{
    /// <summary>The tool was not there or failed: the photo goes on, because a check that cannot run must never block a person.</summary>
    public static readonly PhotoQuality Unknown = new(null, null, null);

    public bool IsRejected => RejectionCode is not null;

    public string Summary => RejectionCode switch
    {
        VisionCodes.PhotoTooDark => string.Create(CultureInfo.InvariantCulture, $"photo too dark (brightness {Brightness:0.00})"),
        VisionCodes.PhotoBlurry => string.Create(CultureInfo.InvariantCulture, $"photo blurred (sharpness {Sharpness:0.0000})"),
        _ => Brightness is null
            ? "photo not measured"
            : string.Create(CultureInfo.InvariantCulture, $"photo ok (brightness {Brightness:0.00}, sharpness {Sharpness:0.0000})"),
    };
}

/// <summary>
/// One ImageMagick call per photo, before anything expensive: mean brightness of the grayscale image and the standard
/// deviation of the Laplacian of the normalised, lightly denoised image — a contrast-independent blur measure. The
/// thresholds (<see cref="DocumentProfile.MinBrightness"/>, <see cref="DocumentProfile.MinSharpness"/>) were calibrated
/// on synthetic receipts and reject only what Tesseract and the model could not read either; the person is told to
/// take another photo rather than being made to wait for a "nothing recognised".
/// </summary>
internal sealed partial class PhotoQualityGate(IProcessRunner processes, ILogger<PhotoQualityGate> logger)
{
    public async Task<PhotoQuality> MeasureAsync(string imageMagick, string imagePath, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ProcessResult result = await processes.RunAsync(
            new ProcessRequest(
                imageMagick,
                [
                    imagePath,
                    "-auto-orient",
                    "-colorspace",
                    "Gray",
                    "-resize",
                    "1000x1000>",
                    "-format",
                    "%[fx:mean] ",
                    "-write",
                    "info:",
                    "-normalize",
                    "-blur",
                    "0x1",
                    "-define",
                    "convolve:scale=!",
                    "-morphology",
                    "Convolve",
                    "Laplacian:0",
                    "-format",
                    "%[fx:standard_deviation]",
                    "info:",
                ],
                timeout),
            cancellationToken);

        if (!result.Succeeded)
        {
            LogNotMeasured(logger, imagePath, result.FailureDetail);
            return PhotoQuality.Unknown;
        }

        string[] parts = result.StandardOutput.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2
            || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double brightness)
            || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double sharpness))
        {
            LogNotMeasured(logger, imagePath, result.StandardOutput);
            return PhotoQuality.Unknown;
        }

        PhotoQuality quality = new(Evaluate(brightness, sharpness), brightness, sharpness);
        LogMeasured(logger, imagePath, quality.Summary);
        return quality;
    }

    /// <summary>
    /// The pixel size from the file header alone (<c>-ping</c> reads no pixel data), so an 80-megapixel file costs the
    /// platform a few milliseconds and nothing else; <see langword="null"/> when ImageMagick could not say.
    /// </summary>
    public async Task<(int Width, int Height)?> MeasureSizeAsync(string imageMagick, string imagePath, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ProcessResult result = await processes.RunAsync(
            new ProcessRequest(imageMagick, [imagePath + "[0]", "-ping", "-format", "%w %h", "info:"], timeout),
            cancellationToken);
        if (!result.Succeeded)
        {
            LogNotMeasured(logger, imagePath, result.FailureDetail);
            return null;
        }

        string[] parts = result.StandardOutput.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length >= 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int width)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int height)
            ? (width, height)
            : null;
    }

    /// <summary>Whether a picture of this size may be worked on at all.</summary>
    public static bool IsTooLarge(int width, int height, int maxMegapixels) =>
        maxMegapixels > 0 && (long)width * height > maxMegapixels * 1_000_000L;

    public static string? Evaluate(double brightness, double sharpness) =>
        brightness < DocumentProfile.MinBrightness ? VisionCodes.PhotoTooDark
        : sharpness < DocumentProfile.MinSharpness ? VisionCodes.PhotoBlurry
        : null;

    [LoggerMessage(Level = LogLevel.Debug, Message = "Photo quality could not be measured for {Path}: {Detail}")]
    private static partial void LogNotMeasured(ILogger logger, string path, string detail);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Photo quality for {Path}: {Summary}")]
    private static partial void LogMeasured(ILogger logger, string path, string summary);
}
