using IBK.Bots.Ai.Vision;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Resilience;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace IBK.Bots.Ai.Tests.Vision;

/// <summary>
/// The pipeline on the two golden images with the real Tesseract and ImageMagick (plan/11 §7 A01, A02). When a tool is
/// not on the machine the test says so and asserts nothing — xUnit 2 has no runtime skip — the image has both.
/// </summary>
public sealed class VisionPipelineTests(ITestOutputHelper output)
{
    private static readonly string Receipt = Path.Combine(AppContext.BaseDirectory, "Assets", "receipt-sample.jpg");
    private static readonly string Invoice = Path.Combine(AppContext.BaseDirectory, "Assets", "invoice-sample.png");

    [Fact]
    public async Task TheReceiptReadsAsItDidBeforeTheMoveAndLeavesNothingBehindAsync()
    {
        if (!await ToolsAsync())
        {
            return;
        }

        string work = Path.Combine(Path.GetTempPath(), "ibk-ai-tests", Guid.NewGuid().ToString("N"));
        VisionPipeline pipeline = Pipeline(new VisionOptions { WorkDirectory = work, Languages = "eng", TimeoutSeconds = 120 });

        string workFolder;
        using (VisionResult result = await pipeline.AnalyseAsync(new VisionRequest(DocumentProfiles.Receipt, [Receipt], ModuleCodes.Expenses)))
        {
            output.WriteLine(result.Summary);
            output.WriteLine(result.Text);

            Assert.False(result.IsRejected);
            VisionPage page = Assert.Single(result.Pages);
            Assert.Null(page.FailureCode);
            Assert.True(page.HasText);
            Assert.Contains("TOTAL", page.Text, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(3505.50m, page.Total);
            Assert.True(page.MeanConfidence > 50, $"mean confidence {page.MeanConfidence}");
            Assert.True(page.PriceLikeLines >= 5, $"price lines {page.PriceLikeLines}");
            Assert.True(page.IsUsable);
            Assert.True(page.Preprocessed);
            Assert.Contains(page.PageSegmentationMode, DocumentProfile.Receipt.PageSegmentationModes);

            // OCR was good enough: the receipt profile shows the model nothing (owner: OCR first).
            Assert.Empty(result.ImagesForModel);

            // Whatever the model would read lives in the run's own folder, never beside the original.
            workFolder = result.WorkDirectory!;
            Assert.StartsWith(Path.GetFullPath(work), workFolder, StringComparison.Ordinal);
            Assert.All(page.ModelImagePaths, path => Assert.StartsWith(workFolder, path, StringComparison.Ordinal));
            Assert.NotEmpty(Directory.GetFiles(workFolder));
        }

        Assert.False(Directory.Exists(workFolder), "the derived files must go with the result");
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(Receipt)!, "receipt-sample*"));
    }

    [Fact]
    public async Task TheInvoiceIsReadWithTheInvoiceProfileAndTheModelAlwaysGetsTheImageAsync()
    {
        if (!await ToolsAsync() || !await LanguageAsync("ukr"))
        {
            return;
        }

        VisionPipeline pipeline = Pipeline(new VisionOptions { WorkDirectory = Path.Combine(Path.GetTempPath(), "ibk-ai-tests", Guid.NewGuid().ToString("N")), TimeoutSeconds = 120 });

        using VisionResult result = await pipeline.AnalyseAsync(new VisionRequest(DocumentProfiles.Invoice, [Invoice], ModuleCodes.Materials));
        output.WriteLine(result.Summary);
        output.WriteLine(result.Text);

        VisionPage page = Assert.Single(result.Pages);
        Assert.Null(page.FailureCode);
        Assert.Contains("РН-4512", page.Text, StringComparison.Ordinal);
        Assert.Contains("Будпостач", page.Text, StringComparison.Ordinal);
        Assert.Equal(1, page.TileCount);
        Assert.Single(result.ImagesForModel);
        Assert.StartsWith(result.WorkDirectory!, result.ImagesForModel[0], StringComparison.Ordinal);
        Assert.True(File.Exists(result.ImagesForModel[0]));
    }

    [Fact]
    public async Task ABlurredOrDarkPhotoIsRefusedBeforeAnythingIsSpentAsync()
    {
        if (!await ToolsAsync())
        {
            return;
        }

        string directory = Path.Combine(Path.GetTempPath(), "ibk-ai-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string blurred = Path.Combine(directory, "blurred.jpg");
        string dark = Path.Combine(directory, "dark.jpg");
        ProcessRunner runner = new(NullLogger<ProcessRunner>.Instance);
        await runner.RunAsync(new ProcessRequest("convert", [Receipt, "-blur", "0x4", blurred], TimeSpan.FromSeconds(30)), CancellationToken.None);
        await runner.RunAsync(new ProcessRequest("convert", [Receipt, "-fill", "black", "-colorize", "95%", dark], TimeSpan.FromSeconds(30)), CancellationToken.None);
        VisionPipeline pipeline = Pipeline(new VisionOptions { WorkDirectory = directory, TimeoutSeconds = 60 });

        try
        {
            using VisionResult blurry = await pipeline.AnalyseAsync(new VisionRequest(DocumentProfiles.Receipt, [blurred], ModuleCodes.Expenses));
            Assert.Equal(VisionCodes.PhotoBlurry, blurry.RejectionCode);
            Assert.Empty(blurry.Pages);

            using VisionResult tooDark = await pipeline.AnalyseAsync(new VisionRequest(DocumentProfiles.Receipt, [dark], ModuleCodes.Expenses));
            Assert.Equal(VisionCodes.PhotoTooDark, tooDark.RejectionCode);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MissingToolsDegradeInsteadOfFailingAsync()
    {
        string missing = "definitely-missing-" + Guid.NewGuid().ToString("N");
        string directory = Path.Combine(Path.GetTempPath(), "ibk-ai-tests", Guid.NewGuid().ToString("N"));
        VisionPipeline pipeline = Pipeline(new VisionOptions { WorkDirectory = directory, TesseractPath = missing, ImageMagickPath = missing, TimeoutSeconds = 30 });

        using VisionResult result = await pipeline.AnalyseAsync(new VisionRequest(DocumentProfiles.Receipt, [Receipt], ModuleCodes.Expenses));

        VisionPage page = Assert.Single(result.Pages);
        Assert.Equal(VisionCodes.OcrUnavailable, page.FailureCode);
        Assert.False(page.Preprocessed);
        Assert.False(page.IsUsable);
        // Weak text, receipt profile: the model gets the photo — a copy in the work folder.
        string image = Assert.Single(result.ImagesForModel);
        Assert.StartsWith(result.WorkDirectory!, image, StringComparison.Ordinal);
        Assert.Equal(new FileInfo(Receipt).Length, new FileInfo(image).Length);
    }

    [Fact]
    public async Task AFileThatIsNotThereIsAPageThatFailedAsync()
    {
        VisionPipeline pipeline = Pipeline(new VisionOptions { WorkDirectory = Path.Combine(Path.GetTempPath(), "ibk-ai-tests", Guid.NewGuid().ToString("N")) });

        using VisionResult result = await pipeline.AnalyseAsync(new VisionRequest(DocumentProfiles.Invoice, ["/nowhere/page.png"], ModuleCodes.Materials));

        Assert.Equal(VisionCodes.FileNotFound, Assert.Single(result.Pages).FailureCode);
        Assert.Empty(result.ImagesForModel); // nothing exists to show
    }

    [Fact]
    public void TheFallbackRuleIsAlwaysWeakOrNever()
    {
        VisionPage strong = new(Receipt, "text", true, null, 80, 4, 0, 3, 10m, "4", true, 0, 1, [Receipt], 1);
        VisionPage weak = strong with { IsUsable = false, ModelImagePaths = [Invoice] };

        Assert.Equal([Receipt, Invoice], VisionPipeline.ImagesForModel([strong, weak], ImageFallbackMode.Always));
        Assert.Equal([Invoice], VisionPipeline.ImagesForModel([strong, weak], ImageFallbackMode.WhenOcrLooksWeak));
        Assert.Empty(VisionPipeline.ImagesForModel([strong, weak], ImageFallbackMode.Never));
    }

    private static VisionPipeline Pipeline(VisionOptions vision)
    {
        ProcessRunner runner = new(NullLogger<ProcessRunner>.Instance);
        return new VisionPipeline(
            Options.Create(new AiOptions { Vision = vision }),
            new PhotoQualityGate(runner, NullLogger<PhotoQualityGate>.Instance),
            new ImagePreprocessor(runner, NullLogger<ImagePreprocessor>.Instance),
            new TesseractOcr(runner, NullLogger<TesseractOcr>.Instance),
            new NoJobs(),
            new NoIncidents(),
            new NoTimer(),
            new ThirtyMegapixels(),
            NullLogger<VisionPipeline>.Instance);
    }

    private async Task<bool> ToolsAsync()
    {
        ProcessRunner runner = new(NullLogger<ProcessRunner>.Instance);
        bool tesseract = (await runner.RunAsync(new ProcessRequest("tesseract", ["--version"], TimeSpan.FromSeconds(20)), CancellationToken.None)).Succeeded;
        bool imageMagick = (await runner.RunAsync(new ProcessRequest("convert", ["-version"], TimeSpan.FromSeconds(20)), CancellationToken.None)).Succeeded;
        if (!tesseract || !imageMagick)
        {
            output.WriteLine($"tesseract={tesseract}, imagemagick={imageMagick}: the tools are not installed here; the vision check did not run.");
        }

        return tesseract && imageMagick;
    }

    private async Task<bool> LanguageAsync(string language)
    {
        ProcessRunner runner = new(NullLogger<ProcessRunner>.Instance);
        ProcessResult result = await runner.RunAsync(new ProcessRequest("tesseract", ["--list-langs"], TimeSpan.FromSeconds(20)), CancellationToken.None);
        bool present = (result.StandardOutput + result.StandardError).Split('\n', StringSplitOptions.TrimEntries).Contains(language, StringComparer.Ordinal);
        if (!present)
        {
            output.WriteLine($"tesseract has no '{language}' data here; the invoice check did not run.");
        }

        return present;
    }

    private sealed class NoJobs : IJobs
    {
        public Task<long> EnqueueAsync(NewJob job, CancellationToken cancellationToken = default) => Task.FromResult(1L);
    }

    /// <summary>The one setting the pipeline reads (part 24: the pixel cap), at its catalogue default.</summary>
    private sealed class ThirtyMegapixels : ISettings
    {
        public T Resolve<T>(string key, long? userId = null, long? objectId = null) => (T)(object)(key == VisionPipeline.MaxMegapixelsSetting ? 30 : 0);

        public string? ResolveRaw(string key, long? userId = null, long? objectId = null) => Resolve<int>(key).ToString(System.Globalization.CultureInfo.InvariantCulture);

        public IReadOnlyList<SettingDescriptor> All() => [];

        public SettingDescriptor? Describe(string key) => null;
    }

    private sealed class NoIncidents : IIncidentService
    {
        public Task<Incident> RecordAsync(AppError failure, IncidentContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Incident("CO-TEST", 1, failure.Detail, failure.Level));

        public Task<Incident> RecordAsync(Exception exception, IncidentContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Incident("CO-TEST", 1, exception.Message, ErrorLevel.Error));

        public Task<IncidentRecord?> ResolveAsync(string code, CancellationToken cancellationToken = default) => Task.FromResult<IncidentRecord?>(null);
    }

    private sealed class NoTimer : IOperationTimer
    {
        public IDisposable Track(string operation) => new Nothing();

        public void Record(string operation, TimeSpan duration)
        {
        }

        public IReadOnlyList<OperationStatistics> Snapshot() => [];

        private sealed class Nothing : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
