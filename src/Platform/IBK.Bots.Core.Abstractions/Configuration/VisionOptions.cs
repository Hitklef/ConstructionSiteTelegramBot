namespace IBK.Bots.Core.Abstractions.Configuration;

/// <summary>
/// <c>Ai:Vision</c>: where the two command-line tools of the vision pipeline are and how long they may run (plan/11
/// §4). These are deployment facts — paths, languages installed in the image, a scratch folder — not runtime limits,
/// which is why they are configuration and not <c>core.settings</c>. What a profile does with a photo (tiling,
/// thresholds, page-segmentation modes) is not configurable at all: it was calibrated once, on real receipts.
/// </summary>
public sealed class VisionOptions
{
    /// <summary>Tesseract; empty switches OCR off and every photo goes straight to the model.</summary>
    public string TesseractPath { get; set; } = "tesseract";

    /// <summary>ImageMagick's converter — <c>convert</c> on Debian (ImageMagick 6), <c>magick</c> on Windows and ImageMagick 7.</summary>
    public string ImageMagickPath { get; set; } = "convert";

    /// <summary>The <c>-l</c> argument: traineddata installed in the image (<c>tesseract-ocr-ukr/-rus/-eng</c>).</summary>
    public string Languages { get; set; } = "ukr+rus+eng";

    /// <summary>
    /// Where each run gets a folder of its own for the prepared copies and tiles — the only directory the model is
    /// given to read. Empty = under the system temp folder. Deleted when the run's result is disposed.
    /// </summary>
    public string WorkDirectory { get; set; } = string.Empty;

    /// <summary>The budget of one whole pipeline run (quality gate, orientation, preparation, every OCR pass).</summary>
    public int TimeoutSeconds { get; set; } = 90;

    /// <summary>Whether the quality gate and ImageMagick preparation run at all; off = the original goes to OCR as it is.</summary>
    public bool Preprocess { get; set; } = true;

    /// <summary>
    /// When the model sees the receipt image as well as the OCR text: <c>WhenOcrLooksWeak</c> (default), <c>Always</c>
    /// or <c>Never</c>. Overrides the profile's own default.
    /// </summary>
    public string ReceiptImageFallbackMode { get; set; } = string.Empty;

    /// <summary>The same for invoices; the profile's default is <c>Always</c>, because tables rarely survive OCR.</summary>
    public string InvoiceImageFallbackMode { get; set; } = string.Empty;
}
