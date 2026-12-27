using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Ai.Vision;

/// <summary>
/// <see cref="IVision"/> (plan/11 §4): quality gate → orientation → preparation → tiling → Tesseract → usability →
/// the fallback decision, once, for every document the platform reads. A run gets a folder of its own for the files
/// it derives; the result owns that folder and the model is shown nothing else. Every tool is optional at runtime —
/// a missing Tesseract means the photo goes to the model unread, a missing ImageMagick means it goes as photographed —
/// and each absence is said once to the monitoring group, because it costs money and reads worse.
/// </summary>
internal sealed partial class VisionPipeline(
    IOptions<AiOptions> options,
    PhotoQualityGate gate,
    ImagePreprocessor preprocessor,
    TesseractOcr ocr,
    IJobs jobs,
    IIncidentService incidents,
    IOperationTimer timer,
    ISettings limits,
    ILogger<VisionPipeline> logger) : IVision
{
    /// <summary>The pixel cap of SECURITY §4, an admin setting (plan/05 §4).</summary>
    public const string MaxMegapixelsSetting = "limits.photo_max_megapixels";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private int _toolsReported;

    public async Task<VisionResult> AnalyseAsync(VisionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        DocumentProfile profile = DocumentProfile.For(request.Profile);
        VisionOptions settings = options.Value.Vision;

        string workDirectory = CreateWorkDirectory(settings);
        Action cleanup = () => DeleteWorkDirectory(workDirectory);
        Stopwatch elapsed = Stopwatch.StartNew();
        TimeSpan budget = TimeSpan.FromSeconds(settings.TimeoutSeconds);
        // Never negative: a page that comes after the budget is spent gets zero, which every tool reads as "do not start".
        TimeSpan Remaining() => budget - elapsed.Elapsed is { Ticks: > 0 } left ? left : TimeSpan.Zero;

        using IDisposable measurement = timer.Track("vision." + profile.Code);
        bool handedOver = false;
        try
        {
            List<VisionPage> pages = new(request.ImagePaths.Count);
            for (int index = 0; index < request.ImagePaths.Count; index++)
            {
                string path = request.ImagePaths[index];
                if (!File.Exists(path))
                {
                    pages.Add(VisionPage.Failed(path, VisionCodes.FileNotFound));
                    continue;
                }

                if (settings.Preprocess && !string.IsNullOrWhiteSpace(settings.ImageMagickPath))
                {
                    // The header first (SECURITY §4): a file with more pixels than the cap is refused before a pixel is decoded.
                    int maxMegapixels = limits.Resolve<int>(MaxMegapixelsSetting);
                    if (await gate.MeasureSizeAsync(settings.ImageMagickPath, path, Remaining(), cancellationToken) is { } size
                        && PhotoQualityGate.IsTooLarge(size.Width, size.Height, maxMegapixels))
                    {
                        string detail = $"{size.Width}x{size.Height} px, the cap is {maxMegapixels} MP";
                        LogRejected(logger, path, detail);
                        handedOver = true;
                        return new VisionResult(profile.Code, pages, [], VisionCodes.PhotoTooLarge, detail, workDirectory, cleanup);
                    }

                    PhotoQuality quality = await gate.MeasureAsync(settings.ImageMagickPath, path, Remaining(), cancellationToken);
                    if (quality.IsRejected)
                    {
                        // Nothing else is spent on it: the person can fix this one with a better photo.
                        LogRejected(logger, path, quality.Summary);
                        handedOver = true;
                        return new VisionResult(profile.Code, pages, [], quality.RejectionCode, quality.Summary, workDirectory, cleanup);
                    }
                }

                pages.Add(await ReadPageAsync(profile, settings, path, index, workDirectory, Remaining, cancellationToken));
            }

            IReadOnlyList<string> forModel = ImagesForModel(pages, profile.Fallback(settings));
            VisionResult result = new(profile.Code, pages, forModel, null, null, workDirectory, cleanup);
            LogAnalysed(logger, profile.Code, pages.Count, result.Summary);
            await ReportMissingToolsAsync(settings, cancellationToken);
            handedOver = true;
            return result;
        }
        finally
        {
            // A run that did not produce a result leaves nothing behind; one that did hands the folder to its result.
            if (!handedOver)
            {
                cleanup();
            }
        }
    }

    public Task<long> EnqueueAsync(VisionJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentException.ThrowIfNullOrWhiteSpace(job.Handler);
        DocumentProfile.For(job.Profile);

        return jobs.EnqueueAsync(
            new NewJob(
                VisionJobs.Kind,
                JsonSerializer.Serialize(job, Json),
                DueAt: null,
                job.ModuleCode,
                job.DedupeKey,
                job.CorrelationId == default ? CorrelationScope.Id ?? CorrelationScope.New() : job.CorrelationId),
            cancellationToken);
    }

    /// <summary>What a queued job carries, read back by the handler.</summary>
    internal static VisionJob? ReadJob(string? payload) =>
        payload is null ? null : JsonSerializer.Deserialize<VisionJob>(payload, Json);

    private async Task<VisionPage> ReadPageAsync(
        DocumentProfile profile,
        VisionOptions settings,
        string path,
        int index,
        string workDirectory,
        Func<TimeSpan> remaining,
        CancellationToken cancellationToken)
    {
        Stopwatch pageTime = Stopwatch.StartNew();
        bool ocrEnabled = !string.IsNullOrWhiteSpace(settings.TesseractPath);
        string prefix = Path.Combine(workDirectory, "p" + index.ToString(CultureInfo.InvariantCulture));

        int rotation = ocrEnabled ? await ocr.DetectRotationAsync(settings.TesseractPath, path, remaining(), cancellationToken) : 0;

        ImagePreparation preparation = settings.Preprocess && !string.IsNullOrWhiteSpace(settings.ImageMagickPath)
            ? await preprocessor.PrepareAsync(settings.ImageMagickPath, path, rotation, profile, workDirectory, index, remaining(), cancellationToken)
            : await ImagePreprocessor.PassthroughAsync(path, prefix, null, cancellationToken);

        if (!ocrEnabled)
        {
            return new VisionPage(path, null, false, VisionCodes.OcrUnavailable, null, 0, 0, 0, null, null,
                preparation.Preprocessed, preparation.RotationDegrees, preparation.TileCount, preparation.ModelInputPaths, pageTime.ElapsedMilliseconds);
        }

        OcrRun run = await ocr.ReadAsync(settings.TesseractPath, settings.Languages, preparation.OcrInputPaths, profile, remaining, cancellationToken);
        if (!run.Succeeded)
        {
            return new VisionPage(path, null, false, run.FailureCode ?? VisionCodes.OcrFailed, null, 0, 0, 0, null, null,
                preparation.Preprocessed, preparation.RotationDegrees, preparation.TileCount, preparation.ModelInputPaths, pageTime.ElapsedMilliseconds);
        }

        string text = TesseractOcr.NormalizeForPrompt(run.Text);
        TextQuality quality = TextQualityEvaluator.Evaluate(text, profile, run.MeanConfidence);
        return new VisionPage(
            path,
            text,
            quality.IsUsable,
            FailureCode: null,
            quality.MeanConfidence,
            quality.TextLength,
            quality.DigitCount,
            quality.PriceLikeLines,
            quality.Total,
            run.Mode,
            preparation.Preprocessed,
            preparation.RotationDegrees,
            preparation.TileCount,
            preparation.ModelInputPaths,
            pageTime.ElapsedMilliseconds);
    }

    /// <summary>The fallback rule (plan/11 §4): every page, the weak pages, or none.</summary>
    internal static IReadOnlyList<string> ImagesForModel(IReadOnlyList<VisionPage> pages, ImageFallbackMode mode) =>
        mode switch
        {
            ImageFallbackMode.Never => [],
            ImageFallbackMode.Always => [.. pages.SelectMany(static page => page.ModelImagePaths).Where(File.Exists).Distinct(StringComparer.Ordinal)],
            _ => [.. pages.Where(static page => !page.IsUsable).SelectMany(static page => page.ModelImagePaths).Where(File.Exists).Distinct(StringComparer.Ordinal)],
        };

    private async Task ReportMissingToolsAsync(VisionOptions settings, CancellationToken cancellationToken)
    {
        bool missing = (ocr.ToolUnavailable && !string.IsNullOrWhiteSpace(settings.TesseractPath))
            || (preprocessor.ToolUnavailable && settings.Preprocess);
        if (missing && Interlocked.Exchange(ref _toolsReported, 1) == 0)
        {
            string which = string.Join(" and ", new[]
            {
                ocr.ToolUnavailable ? $"tesseract (\"{settings.TesseractPath}\")" : null,
                preprocessor.ToolUnavailable ? $"imagemagick (\"{settings.ImageMagickPath}\")" : null,
            }.Where(static tool => tool is not null));
            await incidents.RecordAsync(
                new AppError(CoreEvents.VisionToolUnavailable, ErrorLevel.Notice, $"{which} could not be started; photos go to the model unread"),
                new IncidentContext(),
                cancellationToken);
        }
    }

    private static string CreateWorkDirectory(VisionOptions settings)
    {
        string root = string.IsNullOrWhiteSpace(settings.WorkDirectory)
            ? Path.Combine(Path.GetTempPath(), "ibk-vision")
            : Path.GetFullPath(settings.WorkDirectory);
        string directory = Path.Combine(root, Guid.CreateVersion7().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void DeleteWorkDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // A file still open by a dying tool; the startup sweep takes what is left.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Photo {Path} rejected before OCR: {Summary}")]
    private static partial void LogRejected(ILogger logger, string path, string summary);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Vision ({Profile}) read {Pages} page(s): {Summary}")]
    private static partial void LogAnalysed(ILogger logger, string profile, int pages, string summary);
}
