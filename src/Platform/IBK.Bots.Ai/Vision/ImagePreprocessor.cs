using System.Globalization;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Resilience;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Ai.Vision;

/// <summary>
/// The files prepared for one page. <see cref="OcrInputPaths"/> are what Tesseract reads (the processed copy, cut into
/// bands for a tall receipt); <see cref="ModelInputPaths"/> are what the model gets when it needs to see the page (the
/// original pixels, rotated and cut the same way). Everything is inside the run's work folder — the original is never
/// touched, and the model is never shown the folder it came from.
/// </summary>
internal sealed record ImagePreparation(
    string OriginalPath,
    IReadOnlyList<string> OcrInputPaths,
    IReadOnlyList<string> ModelInputPaths,
    bool Preprocessed,
    int RotationDegrees,
    int Width,
    int Height,
    string? FailureCode)
{
    public int TileCount => OcrInputPaths.Count;
}

/// <summary>
/// ImageMagick as the darkroom (driven by <see cref="DocumentProfile"/>):
/// auto-orient by EXIF → rotate by what Tesseract's OSD said → grayscale → upscale → normalise → deskew → local adaptive
/// threshold → light sharpen; then, for a receipt profile, cut into overlapping bands. Every step is fail-soft: when
/// ImageMagick is missing or fails, OCR and the model receive a copy of the original.
/// </summary>
internal sealed partial class ImagePreprocessor(IProcessRunner processes, ILogger<ImagePreprocessor> logger)
{
    private const int MinimumThresholdWindow = 25;
    private const int MaximumThresholdWindow = 61;
    private const int ThresholdWindowDivisor = 30;
    private const int ThresholdOffsetPercent = 10;

    private int _unavailabilityLogged;

    /// <summary>Whether ImageMagick has been seen to be missing since the process started — one warning, then debug lines.</summary>
    public bool ToolUnavailable => Volatile.Read(ref _unavailabilityLogged) == 1;

    public async Task<ImagePreparation> PrepareAsync(
        string imageMagick,
        string originalPath,
        int rotationDegrees,
        DocumentProfile profile,
        string workDirectory,
        int pageIndex,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        string prefix = Path.Combine(workDirectory, "p" + pageIndex.ToString(CultureInfo.InvariantCulture));

        try
        {
            (int Width, int Height)? originalSize = await MeasureAsync(imageMagick, originalPath, rotationDegrees, timeout, cancellationToken);
            if (originalSize is null)
            {
                return await PassthroughAsync(originalPath, prefix, ToolUnavailable ? VisionCodes.PrepareUnavailable : VisionCodes.PrepareFailed, cancellationToken);
            }

            double scale = ResolveScale(originalSize.Value.Width, originalSize.Value.Height);
            int thresholdWindow = Math.Clamp(
                (int)Math.Round(originalSize.Value.Width * scale / ThresholdWindowDivisor),
                MinimumThresholdWindow,
                MaximumThresholdWindow);

            string ocrPath = prefix + ".ocr.png";
            ProcessResult main = await processes.RunAsync(
                new ProcessRequest(imageMagick, BuildMainArguments(originalPath, rotationDegrees, scale, thresholdWindow, ocrPath), timeout),
                cancellationToken);
            if (!main.Succeeded)
            {
                LogFailure(main, "main pipeline", originalPath, imageMagick);
                return await PassthroughAsync(originalPath, prefix, FailureCode(main), cancellationToken);
            }

            (int width, int height) = ParseSize(main.StandardOutput) ?? (0, 0);
            IReadOnlyList<ImageTile> tiles = width > 0 && height > 0
                ? ImageTiling.Compute(width, height, profile.TileWhenAspectAbove, profile.TileOverlapPercent, profile.MaxTiles)
                : [new ImageTile(0, height)];

            IReadOnlyList<string> ocrInputs = [ocrPath];
            IReadOnlyList<string>? modelInputs = null;

            if (tiles.Count > 1)
            {
                IReadOnlyList<string>? ocrTiles = await CutTilesAsync(imageMagick, ocrPath, prefix, rotationDegrees: 0, width, tiles, "ocr", "png", timeout, cancellationToken);
                if (ocrTiles is not null)
                {
                    ocrInputs = ocrTiles;
                    modelInputs = await CutModelTilesAsync(imageMagick, originalPath, prefix, rotationDegrees, height, tiles, timeout, cancellationToken);
                }
            }
            else if (rotationDegrees != 0)
            {
                string rotatedPath = prefix + ".model.jpg";
                ProcessResult rotated = await processes.RunAsync(
                    new ProcessRequest(imageMagick, [originalPath, "-auto-orient", "-rotate", Invariant(rotationDegrees), "-quality", "92", rotatedPath], timeout),
                    cancellationToken);
                if (rotated.Succeeded)
                {
                    modelInputs = [rotatedPath];
                }
                else
                {
                    LogFailure(rotated, "rotation of the model copy", originalPath, imageMagick);
                }
            }

            // The model may need the page as photographed: a copy inside the work folder, never the original's folder.
            modelInputs ??= [await CopyOriginalAsync(originalPath, prefix, cancellationToken)];

            LogPrepared(logger, originalPath, width, height, rotationDegrees, scale, thresholdWindow, ocrInputs.Count);
            return new ImagePreparation(originalPath, ocrInputs, modelInputs, Preprocessed: true, rotationDegrees, width, height, FailureCode: null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            LogPreparationFailed(logger, exception, originalPath);
            return await PassthroughAsync(originalPath, prefix, VisionCodes.PrepareFailed, cancellationToken);
        }
    }

    /// <summary>The original, copied into the work folder, for both OCR and the model when preparation is off or failed.</summary>
    public static async Task<ImagePreparation> PassthroughAsync(string originalPath, string prefix, string? failureCode, CancellationToken cancellationToken)
    {
        string copy = await CopyOriginalAsync(originalPath, prefix, cancellationToken);
        return new ImagePreparation(originalPath, [copy], [copy], Preprocessed: false, RotationDegrees: 0, Width: 0, Height: 0, failureCode);
    }

    private static async Task<string> CopyOriginalAsync(string originalPath, string prefix, CancellationToken cancellationToken)
    {
        string extension = Path.GetExtension(originalPath) is { Length: > 0 } ext ? ext.ToLowerInvariant() : ".jpg";
        string copy = prefix + ".model" + extension;
        if (!File.Exists(copy))
        {
            await using FileStream source = new(originalPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using FileStream target = new(copy, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous);
            await source.CopyToAsync(target, cancellationToken);
        }

        return copy;
    }

    private async Task<(int Width, int Height)?> MeasureAsync(string imageMagick, string path, int rotationDegrees, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ProcessResult measure = await processes.RunAsync(
            new ProcessRequest(imageMagick, [path, "-auto-orient", "-rotate", Invariant(rotationDegrees), "-format", "%w %h", "info:"], timeout),
            cancellationToken);
        if (!measure.Succeeded)
        {
            LogFailure(measure, "measuring", path, imageMagick);
            return null;
        }

        return ParseSize(measure.StandardOutput);
    }

    private async Task<IReadOnlyList<string>?> CutModelTilesAsync(
        string imageMagick,
        string originalPath,
        string prefix,
        int rotationDegrees,
        int processedHeight,
        IReadOnlyList<ImageTile> processedTiles,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        // The model gets the original pixels (colour, no thresholding) cut at the same relative positions as the OCR bands.
        (int Width, int Height)? size = await MeasureAsync(imageMagick, originalPath, rotationDegrees, timeout, cancellationToken);
        if (size is not { } modelSize || modelSize.Height <= 0 || processedHeight <= 0)
        {
            return null;
        }

        double ratio = (double)modelSize.Height / processedHeight;
        ImageTile[] modelTiles = [.. processedTiles.Select(tile => new ImageTile((int)Math.Round(tile.Top * ratio), Math.Max(1, (int)Math.Round(tile.Height * ratio))))];
        return await CutTilesAsync(imageMagick, originalPath, prefix, rotationDegrees, modelSize.Width, modelTiles, "model", "jpg", timeout, cancellationToken);
    }

    private async Task<IReadOnlyList<string>?> CutTilesAsync(
        string imageMagick,
        string sourcePath,
        string prefix,
        int rotationDegrees,
        int width,
        IReadOnlyList<ImageTile> tiles,
        string kind,
        string extension,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        List<string> arguments = [sourcePath, "-auto-orient"];
        if (rotationDegrees != 0)
        {
            arguments.AddRange(["-rotate", Invariant(rotationDegrees)]);
        }

        List<string> outputs = new(tiles.Count);
        for (int index = 0; index < tiles.Count; index++)
        {
            string output = $"{prefix}.{kind}-{Invariant(index + 1)}.{extension}";
            outputs.Add(output);
            arguments.AddRange(["(", "+clone", "-crop", string.Create(CultureInfo.InvariantCulture, $"{width}x{tiles[index].Height}+0+{tiles[index].Top}"), "+repage"]);
            if (extension == "jpg")
            {
                arguments.AddRange(["-quality", "90"]);
            }

            arguments.AddRange(["-write", output, "+delete", ")"]);
        }

        arguments.Add("null:");

        ProcessResult result = await processes.RunAsync(new ProcessRequest(imageMagick, arguments, timeout), cancellationToken);
        if (result.Succeeded && outputs.All(File.Exists))
        {
            return outputs;
        }

        LogFailure(result, $"cutting {kind} tiles", sourcePath, imageMagick);
        return null;
    }

    private static List<string> BuildMainArguments(string originalPath, int rotationDegrees, double scale, int thresholdWindow, string ocrPath)
    {
        List<string> arguments = [originalPath, "-auto-orient"];
        if (rotationDegrees != 0)
        {
            arguments.AddRange(["-rotate", Invariant(rotationDegrees)]);
        }

        arguments.AddRange(["-colorspace", "Gray"]);
        if (Math.Abs(scale - 1) > 0.01)
        {
            arguments.AddRange(["-resize", string.Create(CultureInfo.InvariantCulture, $"{scale * 100:0.##}%")]);
        }

        arguments.AddRange(
        [
            "-normalize",
            "-deskew", "40%", "+repage",
            "-lat", string.Create(CultureInfo.InvariantCulture, $"{thresholdWindow}x{thresholdWindow}-{ThresholdOffsetPercent}%"),
            "-sharpen", "0x1",
            "-write", ocrPath,
            "-format", "%w %h", "info:",
        ]);
        return arguments;
    }

    private static double ResolveScale(int width, int height)
    {
        int longSide = Math.Max(width, height);
        if (longSide <= 0)
        {
            return 1;
        }

        double maxScale = (double)DocumentProfile.MaxLongSidePx / longSide;
        return Math.Max(0.1, Math.Min(DocumentProfile.UpscaleFactor, maxScale));
    }

    private static (int Width, int Height)? ParseSize(string output)
    {
        string[] parts = output.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2
            && int.TryParse(parts[^2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int width)
            && int.TryParse(parts[^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int height)
            && width > 0
            && height > 0
                ? (width, height)
                : null;
    }

    private static string FailureCode(ProcessResult result) =>
        result.CouldNotStart || LooksLikeWrongExecutable(result) ? VisionCodes.PrepareUnavailable
        : result.TimedOut ? VisionCodes.PrepareTimeout
        : VisionCodes.PrepareFailed;

    /// <summary>On Windows <c>convert</c> resolves to the NTFS conversion tool when ImageMagick is not installed.</summary>
    private static bool LooksLikeWrongExecutable(ProcessResult result) =>
        result.StandardOutput.Contains("Invalid Parameter", StringComparison.OrdinalIgnoreCase)
        || result.StandardError.Contains("Invalid Parameter", StringComparison.OrdinalIgnoreCase);

    private void LogFailure(ProcessResult result, string step, string path, string imageMagick)
    {
        if (result.CouldNotStart || LooksLikeWrongExecutable(result))
        {
            if (Interlocked.Exchange(ref _unavailabilityLogged, 1) == 0)
            {
                LogUnavailable(logger, imageMagick, Truncate(result.FailureDetail));
            }
            else
            {
                LogStillUnavailable(logger, step, path);
            }

            return;
        }

        if (result.TimedOut)
        {
            LogTimedOut(logger, step, path, result.Elapsed.TotalSeconds);
            return;
        }

        LogStepFailed(logger, step, path, result.ExitCode, Truncate(result.StandardError));
    }

    private static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Truncate(string value)
    {
        string trimmed = value.Trim();
        return trimmed.Length <= 500 ? trimmed : trimmed[..500];
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ImageMagick ({Executable}) is not available: {Error}. Photos go to OCR and the model unprocessed; install ImageMagick or set Ai:Vision:ImageMagickPath (\"magick\" on Windows)")]
    private static partial void LogUnavailable(ILogger logger, string executable, string error);

    [LoggerMessage(Level = LogLevel.Debug, Message = "ImageMagick still not available while {Step} for {Path}")]
    private static partial void LogStillUnavailable(ILogger logger, string step, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ImageMagick timed out while {Step} for {Path} after {Elapsed:0.0} s")]
    private static partial void LogTimedOut(ILogger logger, string step, string path, double elapsed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ImageMagick failed while {Step} for {Path} with exit code {ExitCode}: {Error}")]
    private static partial void LogStepFailed(ILogger logger, string step, string path, int exitCode, string error);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Image prepared: {Path} → {Width}x{Height}, rotation {Rotation}°, scale {Scale:0.##}, threshold window {Window}, tiles {Tiles}")]
    private static partial void LogPrepared(ILogger logger, string path, int width, int height, int rotation, double scale, int window, int tiles);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Image preparation failed for {Path}; OCR and the model get the original")]
    private static partial void LogPreparationFailed(ILogger logger, Exception exception, string path);
}
