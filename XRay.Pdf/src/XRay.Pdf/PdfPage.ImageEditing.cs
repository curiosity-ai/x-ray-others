using XRay.Pdf.Images;
using XRay.Pdf.Images.Editing;

namespace XRay.Pdf;

/// <content>Replacing and removing images in existing content: ISO 32000-2 §8.9.1, §8.9.5, §8.9.7 and §8.10.1.</content>
public sealed partial class PdfPage
{
    /// <summary>
    /// Replaces one placement of an image on this page, one that <see cref="ExtractImages()"/> returned, with another image: the
    /// painting operator is rewritten to paint <paramref name="replacement"/> under the same CTM.
    /// </summary>
    /// <param name="placement">The placement, from this page's <see cref="ExtractImages()"/> or <see cref="ExtractImages(ImageExtractionOptions)"/>.</param>
    /// <param name="replacement">The image painted instead: an image XObject of this document or another one (copied in first).</param>
    /// <param name="fit">How the replacement fills the old image's unit square.</param>
    /// <exception cref="ArgumentNullException"><paramref name="replacement"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The placement is empty or from another document, or <paramref name="replacement"/> is an inline image.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fit"/> is not a defined value.</exception>
    /// <exception cref="InvalidOperationException">The page's content no longer paints the placement (it changed since extraction).</exception>
    /// <exception cref="NotSupportedException">The placement is painted inside a pattern cell, a soft mask or a Type 3 glyph.</exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §8.9.4, §8.9.5, §8.9.7 and §8.10.1. The page's content runs again to find the paint whose resource name or inline
    /// flag, CTM, image and flags equal the placement's; among equal paints (the same image stacked twice) the one in the placement's
    /// position is taken. Its <c>Do</c> is rewritten to name a new <c>XObject</c> resource entry for the replacement, and an inline image
    /// (<c>BI</c> … <c>EI</c>) becomes such a <c>Do</c>. The marked content and optional content around it are kept.
    /// <see cref="PdfImageFit.Fit"/> and <see cref="PdfImageFit.Fill"/> keep the replacement's aspect ratio with a prepended <c>cm</c>,
    /// and <see cref="PdfImageFit.Fill"/> clips to the unit square.
    /// </para>
    /// <para>
    /// A placement inside a form XObject is replaced in a copy of the form (and of each form on the way to it), so that whatever else
    /// paints the original keeps it; each copy is recorded as <see cref="Diagnostics.ContentDiagnostics.ContentFormCopied"/>. The
    /// replacement keeps its own soft mask; the old image's <c>Alternates</c>, <c>OC</c> and <c>StructParent</c> do not carry over.
    /// Replacing an image mask (stencil) with a color image changes what is painted from the fill color to the image's colors. The
    /// old image stream is not changed, so views of it stay valid. A mutation.
    /// </para>
    /// </remarks>
    public void ReplaceImage(in ExtractedImage placement, PdfImage replacement, PdfImageFit fit = PdfImageFit.Stretch)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        if (!Enum.IsDefined(fit))
        {
            throw new ArgumentOutOfRangeException(nameof(fit), fit, "Not a defined PdfImageFit.");
        }

        ImageEditing.EditPlacement(this, placement, replacement, fit);
    }

    /// <summary>
    /// Removes one placement of an image from this page, one that <see cref="ExtractImages()"/> returned: its painting operator goes,
    /// and so does a marked-content sequence it is the only paint of, with the structure tree's reference to it.
    /// </summary>
    /// <param name="placement">The placement, from this page's <see cref="ExtractImages()"/>.</param>
    /// <exception cref="ArgumentException">The placement is empty or from another document.</exception>
    /// <exception cref="InvalidOperationException">The page's content no longer paints the placement (it changed since extraction).</exception>
    /// <exception cref="NotSupportedException">The placement is painted inside a pattern cell, a soft mask or a Type 3 glyph.</exception>
    /// <remarks>
    /// ISO 32000-2 §8.9.5, §8.9.7, §14.6 and §14.7.5. The paint is found as <see cref="ReplaceImage"/> finds it. When it sits alone in
    /// a marked-content sequence (<c>BDC</c> … <c>EMC</c>), the whole sequence is removed and its MCID's marked-content reference leaves
    /// the structure tree; a <c>Figure</c> element left with no content is removed too. Inside a form the paint is removed from a copy
    /// of the form (<see cref="Diagnostics.ContentDiagnostics.ContentFormCopied"/>), whose structure references are left as they are.
    /// A mutation.
    /// </remarks>
    public void RemoveImage(in ExtractedImage placement) => ImageEditing.EditPlacement(this, placement, replacement: null, PdfImageFit.Stretch);
}
