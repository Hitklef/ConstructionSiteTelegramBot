using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Configuration;

namespace IBK.Bots.Ai.Vision;

/// <summary>When the model sees the image as well as the OCR text.</summary>
public enum ImageFallbackMode
{
    /// <summary>Only the pages whose text the profile judged weak.</summary>
    WhenOcrLooksWeak = 0,

    /// <summary>Every page, always — tables rarely survive OCR.</summary>
    Always = 1,

    /// <summary>Never; the model works from text alone.</summary>
    Never = 2,
}

/// <summary>
/// How one kind of document is read (plan/11 §4). Everything in here was calibrated on real photos of
/// receipts and invoices and is deliberately not configuration: a threshold an
/// admin can change is a threshold nobody can reason about when recognition gets worse.
/// </summary>
/// <param name="Code">One of <see cref="DocumentProfiles"/>.</param>
/// <param name="PageSegmentationModes">Tesseract <c>--psm</c> values to try; the run with the most confident words wins.</param>
/// <param name="TileWhenAspectAbove">Cut into horizontal bands when height/width exceeds this; 0 = never.</param>
/// <param name="TileOverlapPercent">Overlap between bands, so no line is cut in half.</param>
/// <param name="MaxTiles">At most this many bands.</param>
/// <param name="MinimumTextLength">Non-whitespace characters below which the text is weak.</param>
/// <param name="MinimumDigitCount">Digits below which the text is weak (a document without numbers is not this document).</param>
/// <param name="MinimumPriceLikeLines">Lines with a price-like token, below which the text is weak.</param>
/// <param name="MinimumTableRows">Lines with at least two numbers, below which a table did not survive OCR (0 = not required).</param>
/// <param name="MinimumMeanConfidence">Tesseract's mean word confidence below which the text is weak.</param>
/// <param name="RequireTotalLine">Whether a text without a grand-total line is weak, however good it looks.</param>
/// <param name="DefaultFallback">When the model gets the image, unless configuration says otherwise.</param>
public sealed record DocumentProfile(
    string Code,
    IReadOnlyList<string> PageSegmentationModes,
    double TileWhenAspectAbove,
    int TileOverlapPercent,
    int MaxTiles,
    int MinimumTextLength,
    int MinimumDigitCount,
    int MinimumPriceLikeLines,
    int MinimumTableRows,
    double MinimumMeanConfidence,
    bool RequireTotalLine,
    ImageFallbackMode DefaultFallback)
{
    /// <summary>The photo is unreadable below this mean brightness (0–1).</summary>
    public const double MinBrightness = 0.08;

    /// <summary>
    /// The photo is unreadable below this sharpness (standard deviation of the Laplacian). Readable receipts measure
    /// ≈ 0.006–0.013, hopeless ones below 0.003; this rejects only what Tesseract and the model could not read either.
    /// </summary>
    public const double MinSharpness = 0.0035;

    /// <summary>Tesseract's orientation confidence below which a suggested rotation is ignored.</summary>
    public const double MinimumOrientationConfidence = 3.0;

    /// <summary>ImageMagick preparation: upscale factor and the longest side it may produce.</summary>
    public const double UpscaleFactor = 2.0;

    public const int MaxLongSidePx = 2500;

    /// <summary>How much OCR text of one page goes into a prompt.</summary>
    public const int MaxPromptCharacters = 6000;

    /// <summary>
    /// A shop receipt: long and narrow, so tall ones are cut into bands; PSM 4 (columns) then 6 (block); the text is
    /// usable when it is confident, has prices and the total line was read — a receipt whose total cannot be found
    /// was almost certainly read badly. The image goes to the model only when the text is weak (owner: OCR first).
    /// </summary>
    public static DocumentProfile Receipt { get; } = new(
        DocumentProfiles.Receipt,
        ["4", "6"],
        TileWhenAspectAbove: 2.5,
        TileOverlapPercent: 10,
        MaxTiles: 3,
        MinimumTextLength: 24,
        MinimumDigitCount: 2,
        MinimumPriceLikeLines: 2,
        MinimumTableRows: 0,
        MinimumMeanConfidence: 60,
        RequireTotalLine: true,
        ImageFallbackMode.WhenOcrLooksWeak);

    /// <summary>
    /// An A4 delivery note: never tiled; PSM 6 (block) then 4; usable when at least three rows carry two numbers
    /// each — a table that survived. The model gets the image anyway by default, because the text of a table is
    /// context for it, not a replacement.
    /// </summary>
    public static DocumentProfile Invoice { get; } = new(
        DocumentProfiles.Invoice,
        ["6", "4"],
        TileWhenAspectAbove: 0,
        TileOverlapPercent: 0,
        MaxTiles: 1,
        MinimumTextLength: 24,
        MinimumDigitCount: 2,
        MinimumPriceLikeLines: 0,
        MinimumTableRows: 3,
        MinimumMeanConfidence: 50,
        RequireTotalLine: false,
        ImageFallbackMode.Always);

    /// <summary>The profile for a code; unknown codes are refused loudly — a module that misspells one has a bug.</summary>
    public static DocumentProfile For(string code) => code switch
    {
        DocumentProfiles.Receipt => Receipt,
        DocumentProfiles.Invoice => Invoice,
        _ => throw new ArgumentException($"Unknown document profile \"{code}\"; one of: {string.Join(", ", DocumentProfiles.All)}.", nameof(code)),
    };

    /// <summary>The fallback rule in force: configuration's override for this profile, else the profile's own default.</summary>
    public ImageFallbackMode Fallback(VisionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string configured = Code == DocumentProfiles.Invoice ? options.InvoiceImageFallbackMode : options.ReceiptImageFallbackMode;
        return Enum.TryParse(configured.Trim(), ignoreCase: true, out ImageFallbackMode parsed) ? parsed : DefaultFallback;
    }
}
