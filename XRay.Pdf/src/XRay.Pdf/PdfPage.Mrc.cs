using XRay.Pdf.Images;

namespace XRay.Pdf;

/// <content>Mixed raster content compression of scanned pages: ISO 32000-2 §8.9.6.3, §7.4.6 and §7.4.8.</content>
public sealed partial class PdfPage
{
    /// <summary>
    /// Replaces each full-page color or gray scan on this page with its mixed raster content (MRC) layers: a sharp bitonal text mask
    /// and two low-resolution JPEG color layers, usually many times smaller than the scan.
    /// </summary>
    /// <param name="options">The layers' resolutions and JPEG quality; <see langword="null"/> for the defaults (300 dpi mask, 100 dpi color at quality 50).</param>
    /// <returns>How many images were replaced.</returns>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §8.9.6.3 (explicit masking), §8.9.6.2, §8.10.1, §7.4.6 (<c>CCITTFaxDecode</c> Group 4, the mask) and §7.4.8
    /// (<c>DCTDecode</c>, the color layers). A candidate is an image XObject this page paints (as <see cref="ExtractImages()"/> finds
    /// it) over at least 80% of the crop box. It is split when it is an 8-bit Gray or RGB image (device, CIE-based or ICC-based)
    /// with no mask, soft mask or <c>Decode</c> array, and replaced only when the three layers together are smaller than the image.
    /// </para>
    /// <para>
    /// The text mask is found with locally adaptive (Sauvola) thresholds, cleaned of specks and of picture-sized regions, and kept at
    /// up to <see cref="PdfMrcOptions.MaskResolution"/>. The background is the scan with the text painted out from its surroundings;
    /// the foreground holds each character's color; both are reduced to <see cref="PdfMrcOptions.BackgroundResolution"/>.
    /// </para>
    /// <para>
    /// The image is replaced by a form XObject that paints the background, then the foreground through the mask, over the image's
    /// unit square. Every <c>XObject</c> resource entry in the document that names the image is pointed at the form, so an image shown
    /// on several pages is replaced once for all of them, and the content streams, with their marked content (a <c>Figure</c>, an
    /// artifact), stay as they are. The image's optional content (<c>OC</c>) moves to the form. The image stream itself is not changed, so views of it stay valid; a
    /// save with <see cref="PdfSaveOptions.WithRemoveUnreachableObjects"/> leaves it out once nothing refers to it. Records PDF 1.3 (an image's
    /// <c>Mask</c>). A candidate that is kept, and why, is reported as
    /// <see cref="Diagnostics.ImageDiagnostics.MrcCompressionSkipped"/> (Information); a decode failure leaves the page unchanged. A
    /// mutation.
    /// </para>
    /// </remarks>
    public int CompressScannedImages(PdfMrcOptions? options = null) => MrcCompressor.Compress(this, options ?? new PdfMrcOptions());
}
