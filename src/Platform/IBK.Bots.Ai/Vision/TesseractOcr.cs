using System.Globalization;
using System.Text.RegularExpressions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Resilience;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Ai.Vision;

/// <summary>One Tesseract pass over every band of a page with one page-segmentation mode.</summary>
internal sealed record OcrRun(
    string Mode,
    int Index,
    string Text,
    double? MeanConfidence,
    int WordCount,
    bool Succeeded,
    string? FailureCode,
    string? FailureDetail)
{
    /// <summary>
    /// Confidence mass above the "coin flip" level: rewards runs that read many words confidently and penalises garbage
    /// words, unlike a plain mean that favours runs which recognise only a handful of easy words.
    /// </summary>
    public double Score => MeanConfidence is { } mean ? WordCount * (mean - 50) : double.NegativeInfinity;

    public static OcrRun Failed(string mode, int index, string code, string? detail) =>
        new(mode, index, string.Empty, null, 0, Succeeded: false, code, detail);
}

/// <summary>
/// The Tesseract CLI, twice per page: <c>--psm 0</c> with the <c>osd</c> data to learn how the photo is rotated, then
/// one <c>tsv</c> run per page-segmentation mode of the profile, over every band, and the run with the most confident
/// words wins. TSV rather than plain text because the per-word confidence is the whole point: it is what decides
/// whether the model needs to see the image.
/// </summary>
internal sealed partial class TesseractOcr(IProcessRunner processes, ILogger<TesseractOcr> logger)
{
    private static readonly IReadOnlyDictionary<string, string> TesseractEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // One thread per process: the pipeline runs modes in parallel and several photos at once; Tesseract's own
        // threads on top of that only fight each other.
        ["OMP_THREAD_LIMIT"] = "1",
    };

    private int _orientationUnavailableLogged;
    private int _unavailableLogged;

    /// <summary>Whether Tesseract has been seen to be missing since the process started.</summary>
    public bool ToolUnavailable => Volatile.Read(ref _unavailableLogged) == 1;

    /// <summary>The clockwise rotation that makes the text upright, or 0 when unsure or when OSD is not installed.</summary>
    public async Task<int> DetectRotationAsync(string tesseract, string path, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (timeout <= TimeSpan.Zero)
        {
            return 0;
        }

        ProcessResult osd = await processes.RunAsync(
            new ProcessRequest(tesseract, [path, "stdout", "-l", "osd", "--psm", "0"], timeout, Environment: TesseractEnvironment),
            cancellationToken);

        if (!osd.Succeeded)
        {
            // Missing osd.traineddata is a deployment issue worth one notice; too little text is normal for a bad photo.
            bool unavailable = osd.CouldNotStart
                || osd.StandardError.Contains("traineddata", StringComparison.OrdinalIgnoreCase)
                || osd.StandardError.Contains("Error opening data file", StringComparison.OrdinalIgnoreCase);
            if (unavailable && Interlocked.Exchange(ref _orientationUnavailableLogged, 1) == 0)
            {
                LogOrientationUnavailable(logger, osd.FailureDetail);
            }
            else
            {
                LogOrientationUnknown(logger, path, osd.StandardError);
            }

            return 0;
        }

        TesseractOrientation orientation = TesseractOrientationParser.Parse(osd.StandardOutput + Environment.NewLine + osd.StandardError);
        int rotation = orientation.RotationToApply(DocumentProfile.MinimumOrientationConfidence);
        LogOrientation(logger, path, orientation.RotateDegrees, orientation.Confidence, rotation);
        return rotation;
    }

    /// <summary>Every mode of the profile over every band; the best run, or the failure of the first one when none worked.</summary>
    public async Task<OcrRun> ReadAsync(
        string tesseract,
        string languages,
        IReadOnlyList<string> bands,
        DocumentProfile profile,
        Func<TimeSpan> remaining,
        CancellationToken cancellationToken)
    {
        OcrRun[] runs = await Task.WhenAll(profile.PageSegmentationModes.Select((mode, index) =>
            RunModeAsync(tesseract, languages, bands, mode, index, remaining, cancellationToken)));

        OcrRun? best = runs
            .Where(static run => run.Succeeded)
            .OrderByDescending(static run => run.Score)
            .ThenBy(static run => run.Index)
            .FirstOrDefault();

        if (best is not null)
        {
            foreach (OcrRun run in runs)
            {
                LogCandidate(logger, run.Mode, run.MeanConfidence, run.WordCount, run.FailureCode);
            }

            return best;
        }

        OcrRun failure = runs.OrderBy(static run => run.Index).First();
        if (failure.FailureCode == VisionCodes.OcrUnavailable && Interlocked.Exchange(ref _unavailableLogged, 1) == 0)
        {
            LogUnavailable(logger, tesseract, failure.FailureDetail ?? string.Empty);
        }
        else
        {
            LogFailed(logger, failure.FailureCode ?? VisionCodes.OcrFailed, failure.FailureDetail);
        }

        return failure;
    }

    /// <summary>Whitespace collapsed, empty lines dropped, and cut to what a prompt can carry.</summary>
    public static string NormalizeForPrompt(string text)
    {
        string normalized = string.Join(
            Environment.NewLine,
            WhitespaceRegex().Replace(text, " ")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(static line => !string.IsNullOrWhiteSpace(line)));

        return normalized.Length <= DocumentProfile.MaxPromptCharacters
            ? normalized
            : normalized[..DocumentProfile.MaxPromptCharacters].TrimEnd() + Environment.NewLine + "[OCR text truncated]";
    }

    private async Task<OcrRun> RunModeAsync(
        string tesseract,
        string languages,
        IReadOnlyList<string> bands,
        string mode,
        int index,
        Func<TimeSpan> remaining,
        CancellationToken cancellationToken)
    {
        List<string?> texts = new(bands.Count);
        double confidenceSum = 0;
        int wordCount = 0;
        ProcessResult? lastFailure = null;
        int failedBands = 0;

        foreach (string band in bands)
        {
            TimeSpan budget = remaining();
            if (budget <= TimeSpan.Zero)
            {
                return OcrRun.Failed(mode, index, VisionCodes.OcrTimeout, null);
            }

            ProcessResult result = await processes.RunAsync(
                new ProcessRequest(
                    tesseract,
                    [band, "stdout", "-l", languages.Trim(), "--psm", mode, "--oem", "1", "--dpi", "300", "-c", "preserve_interword_spaces=1", "tsv"],
                    budget,
                    Environment: TesseractEnvironment),
                cancellationToken);

            if (!result.Succeeded)
            {
                lastFailure = result;
                failedBands++;
                texts.Add(null);
                continue;
            }

            TesseractTsvPage page = TesseractTsvParser.Parse(result.StandardOutput);
            texts.Add(page.Text);
            if (page.MeanWordConfidence is { } mean)
            {
                confidenceSum += mean * page.WordCount;
                wordCount += page.WordCount;
            }
        }

        if (failedBands == bands.Count && lastFailure is not null)
        {
            return lastFailure.CouldNotStart ? OcrRun.Failed(mode, index, VisionCodes.OcrUnavailable, lastFailure.StandardError)
                : lastFailure.TimedOut ? OcrRun.Failed(mode, index, VisionCodes.OcrTimeout, null)
                : OcrRun.Failed(mode, index, VisionCodes.OcrFailed, $"exit code {lastFailure.ExitCode.ToString(CultureInfo.InvariantCulture)}: {lastFailure.StandardError}");
        }

        double? meanConfidence = wordCount == 0 ? null : Math.Round(confidenceSum / wordCount, 1);
        return new OcrRun(mode, index, ImageTiling.MergeTexts(texts), meanConfidence, wordCount, Succeeded: true, null, null);
    }

    [GeneratedRegex(@"[ \t\r\f\v]+")]
    private static partial Regex WhitespaceRegex();

    [LoggerMessage(Level = LogLevel.Information, Message = "Tesseract orientation detection is not available ({Detail}); photos are read as taken. Install tesseract-ocr-osd")]
    private static partial void LogOrientationUnavailable(ILogger logger, string detail);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Orientation could not be detected for {Path}: {Detail}")]
    private static partial void LogOrientationUnknown(ILogger logger, string path, string detail);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Orientation for {Path}: rotate {Rotate}° (confidence {Confidence:0.00}) → applying {Applied}°")]
    private static partial void LogOrientation(ILogger logger, string path, int rotate, double confidence, int applied);

    [LoggerMessage(Level = LogLevel.Debug, Message = "OCR candidate psm {Mode}: confidence {Confidence}, {Words} words, failure {Failure}")]
    private static partial void LogCandidate(ILogger logger, string mode, double? confidence, int words, string? failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tesseract ({Executable}) is not available: {Detail}. Photos go to the model unread; install tesseract-ocr or set Ai:Vision:TesseractPath")]
    private static partial void LogUnavailable(ILogger logger, string executable, string detail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "OCR failed: {Code} {Detail}")]
    private static partial void LogFailed(ILogger logger, string code, string? detail);
}
