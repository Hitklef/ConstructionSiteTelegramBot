using System.Globalization;

namespace IBK.Bots.Core.Abstractions.Ai;

/// <summary>
/// The document profiles the vision pipeline knows (plan/11 §4). A profile decides how a photo is read: whether a tall
/// image is cut into bands, which page-segmentation modes Tesseract tries, what "the text is good enough" means and
/// whether the model sees the image anyway.
/// </summary>
public static class DocumentProfiles
{
    /// <summary>A shop receipt: long and narrow, OCR first, the image goes to the model only when the text is weak.</summary>
    public const string Receipt = "receipt";

    /// <summary>An A4 delivery note with a table: no tiling, the model always gets the image because tables rarely survive OCR.</summary>
    public const string Invoice = "invoice";

    public static IReadOnlyList<string> All { get; } = [Receipt, Invoice];

    public static bool IsKnown(string? profile) => profile is Receipt or Invoice;
}

/// <summary>The stable codes of what the pipeline can say about a photo; module texts hang off them.</summary>
public static class VisionCodes
{
    /// <summary>The quality gate refused it: the photo is too dark to read.</summary>
    public const string PhotoTooDark = "vision.photo_too_dark";

    /// <summary>The quality gate refused it: the photo is blurred.</summary>
    public const string PhotoBlurry = "vision.photo_blurry";

    /// <summary>More pixels than <c>limits.photo_max_megapixels</c> allows — refused from the header, before a single pixel is decoded (SECURITY §4).</summary>
    public const string PhotoTooLarge = "vision.photo_too_large";

    public const string FileNotFound = "vision.file_not_found";

    public const string OcrTimeout = "vision.ocr_timeout";

    /// <summary>Tesseract cannot be started on this machine.</summary>
    public const string OcrUnavailable = "vision.ocr_unavailable";

    public const string OcrFailed = "vision.ocr_failed";

    /// <summary>ImageMagick cannot be started; the original went to OCR and the model as it was.</summary>
    public const string PrepareUnavailable = "vision.prepare_unavailable";

    public const string PrepareTimeout = "vision.prepare_timeout";

    public const string PrepareFailed = "vision.prepare_failed";
}

/// <summary>One photo to read, or several pages of one document, under one profile.</summary>
/// <param name="Profile">One of <see cref="DocumentProfiles"/>.</param>
/// <param name="ImagePaths">The stored files, in page order; they are never modified or deleted.</param>
/// <param name="ModuleCode">Whose work it is — for the log and the per-module tool limits.</param>
public sealed record VisionRequest(string Profile, IReadOnlyList<string> ImagePaths, string ModuleCode);

/// <summary>What the pipeline read from one image.</summary>
/// <param name="ImagePath">The stored original.</param>
/// <param name="Text">The OCR text, normalised and truncated for a prompt; <see langword="null"/> when OCR failed.</param>
/// <param name="IsUsable">Whether the text alone is good enough for the model to work from, by the profile's rule.</param>
/// <param name="FailureCode">One of <see cref="VisionCodes"/> when the text is missing because of a failure.</param>
/// <param name="MeanConfidence">Tesseract's mean word confidence (0–100) of the winning run.</param>
/// <param name="TextLength">Characters that are not whitespace.</param>
/// <param name="DigitCount">Decimal digits in the text.</param>
/// <param name="PriceLikeLines">Lines with something that looks like a price.</param>
/// <param name="Total">The grand total the profile's parser found in the text, if any.</param>
/// <param name="PageSegmentationMode">The <c>--psm</c> that won.</param>
/// <param name="Preprocessed">Whether ImageMagick prepared the image (or OCR read the original).</param>
/// <param name="RotationDegrees">The rotation applied to make the text upright.</param>
/// <param name="TileCount">How many bands the image was cut into (1 = none).</param>
/// <param name="ModelImagePaths">The files the model should look at for this page: the prepared copies when there are any, else the original.</param>
/// <param name="DurationMs">How long the page took.</param>
public sealed record VisionPage(
    string ImagePath,
    string? Text,
    bool IsUsable,
    string? FailureCode,
    double? MeanConfidence,
    int TextLength,
    int DigitCount,
    int PriceLikeLines,
    decimal? Total,
    string? PageSegmentationMode,
    bool Preprocessed,
    int RotationDegrees,
    int TileCount,
    IReadOnlyList<string> ModelImagePaths,
    long DurationMs)
{
    public bool HasText => !string.IsNullOrWhiteSpace(Text);

    /// <summary>Compact one-line diagnostics: <c>ocr conf 71 · usable · psm 4 · prep · 2 tiles · total 3505.5 · 1.8s</c>.</summary>
    public string Summary
    {
        get
        {
            if (FailureCode is not null)
            {
                return "ocr " + FailureCode;
            }

            List<string> parts = ["ocr"];
            parts.Add(MeanConfidence is { } confidence
                ? string.Create(CultureInfo.InvariantCulture, $"conf {confidence:0}")
                : "conf n/a");
            parts.Add(IsUsable ? "usable" : "weak");
            if (PageSegmentationMode is not null)
            {
                parts.Add("psm " + PageSegmentationMode);
            }

            parts.Add(Preprocessed ? "prep" : "raw");
            if (RotationDegrees != 0)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"rot {RotationDegrees}°"));
            }

            if (TileCount > 1)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{TileCount} tiles"));
            }

            if (Total is { } total)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"total {total:0.##}"));
            }

            if (DurationMs > 0)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{DurationMs / 1000d:0.0}s"));
            }

            return string.Join(" · ", parts);
        }
    }

    /// <summary>A page that could not be read at all.</summary>
    public static VisionPage Failed(string imagePath, string code, long durationMs = 0) =>
        new(imagePath, null, false, code, null, 0, 0, 0, null, null, false, 0, 1, [imagePath], durationMs);
}

/// <summary>
/// What the pipeline made of a request. It owns the files it derived (prepared copies, tiles) — they live in a
/// folder of their own until the caller disposes the result, which is after the model has looked at them. The
/// originals are never touched.
/// </summary>
public sealed class VisionResult : IDisposable
{
    private readonly Action? _cleanup;
    private int _disposed;

    public VisionResult(
        string profile,
        IReadOnlyList<VisionPage> pages,
        IReadOnlyList<string> imagesForModel,
        string? rejectionCode,
        string? rejectionDetail,
        string? workDirectory,
        Action? cleanup)
    {
        Profile = profile;
        Pages = pages;
        ImagesForModel = imagesForModel;
        RejectionCode = rejectionCode;
        RejectionDetail = rejectionDetail;
        WorkDirectory = workDirectory;
        _cleanup = cleanup;
    }

    public string Profile { get; }

    public IReadOnlyList<VisionPage> Pages { get; }

    /// <summary>
    /// The files the model is to read, by the profile's fallback rule: every page's images for <c>Always</c>, only
    /// the weak pages' for <c>WhenOcrLooksWeak</c>, none for <c>Never</c>. All inside <see cref="WorkDirectory"/>.
    /// </summary>
    public IReadOnlyList<string> ImagesForModel { get; }

    /// <summary>Set when the quality gate refused a photo before anything was spent on it.</summary>
    public string? RejectionCode { get; }

    public string? RejectionDetail { get; }

    /// <summary>The folder the derived files live in — the only directory the model is given.</summary>
    public string? WorkDirectory { get; }

    public bool IsRejected => RejectionCode is not null;

    /// <summary>The text of every page that has one, in page order.</summary>
    public string Text => string.Join(Environment.NewLine + Environment.NewLine, Pages.Where(page => page.HasText).Select(page => page.Text));

    /// <summary>The first grand total any page found.</summary>
    public decimal? Total => Pages.Select(page => page.Total).FirstOrDefault(total => total is > 0);

    public string Summary =>
        IsRejected
            ? RejectionDetail ?? RejectionCode!
            : string.Join(" | ", Pages.Select(page => page.Summary))
                + (ImagesForModel.Count > 0
                    ? string.Create(CultureInfo.InvariantCulture, $" · {ImagesForModel.Count} img→model")
                    : " · text only");

    /// <summary>Deletes the derived files; the originals stay. Safe to call twice.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _cleanup?.Invoke();
        }
    }
}

/// <summary>
/// Vision work handed to the scheduler (plan/11 §4): the pipeline runs as the job <c>ai.vision</c> behind the module's
/// heavy-operation gate, and the result is handed to the module's <see cref="IVisionResultHandler"/> named here.
/// </summary>
/// <param name="Handler">The <see cref="IVisionResultHandler.Code"/> that gets the result.</param>
/// <param name="Profile">One of <see cref="DocumentProfiles"/>.</param>
/// <param name="ImagePaths">The stored files, in page order.</param>
/// <param name="ModuleCode">Whose work it is; decides the gate and the accounting.</param>
/// <param name="TelegramUserId">Whose photo it is; the per-person heavy limit counts it.</param>
/// <param name="Payload">Anything the module needs to find its own record again (its id, say); opaque to the platform.</param>
/// <param name="DedupeKey">Makes enqueueing idempotent — a photo processed twice is money spent twice.</param>
/// <param name="CorrelationId">The trail; the ambient one when default.</param>
public sealed record VisionJob(
    string Handler,
    string Profile,
    IReadOnlyList<string> ImagePaths,
    string ModuleCode,
    long TelegramUserId,
    string? Payload = null,
    string? DedupeKey = null,
    Guid CorrelationId = default);

/// <summary>What a module registers to receive the results of its <see cref="VisionJob"/>s; called inside the job.</summary>
public interface IVisionResultHandler
{
    /// <summary>Unique across modules; <c>&lt;module&gt;.&lt;what&gt;</c>.</summary>
    string Code { get; }

    /// <summary>
    /// The result is disposed when this returns, so anything the model must read happens in here — typically the
    /// <see cref="IAi"/> call whose attachments are <see cref="VisionResult.ImagesForModel"/>.
    /// </summary>
    Task HandleAsync(VisionJob job, VisionResult result, CancellationToken cancellationToken);
}

/// <summary>
/// The shared computer-vision pipeline (plan/11 §4): quality gate → orientation → preparation → tiling → Tesseract →
/// usability → the decision whether the model needs the image too. One implementation, two profiles; a module never
/// runs Tesseract itself.
/// </summary>
public interface IVision
{
    /// <summary>
    /// Runs the pipeline now, on the calling thread's time. For a job or a module worker that already is off the tap
    /// path; a flow enqueues instead. Dispose the result when the model has seen the images.
    /// </summary>
    Task<VisionResult> AnalyseAsync(VisionRequest request, CancellationToken cancellationToken = default);

    /// <summary>Schedules the pipeline as a heavy job and returns the job id; the module's handler gets the result.</summary>
    Task<long> EnqueueAsync(VisionJob job, CancellationToken cancellationToken = default);
}
