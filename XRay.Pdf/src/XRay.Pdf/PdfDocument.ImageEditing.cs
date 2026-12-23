using XRay.Pdf.Images;
using XRay.Pdf.Images.Editing;

namespace XRay.Pdf;

/// <content>Replacing and removing an image XObject everywhere in the document: ISO 32000-2 §7.8.3, §8.8 and §8.9.5.</content>
public sealed partial class PdfDocument
{
    /// <summary>
    /// Replaces every use of an image XObject: each <c>XObject</c> resource entry that names <paramref name="image"/> (in pages, forms,
    /// soft-mask groups, tiling patterns, annotation appearances and Type 3 fonts) is retargeted to <paramref name="replacement"/>.
    /// </summary>
    /// <param name="image">The image XObject to replace, from this document.</param>
    /// <param name="replacement">The image painted instead: an image XObject of this document or another one (copied in first).</param>
    /// <returns>The number of resource entries retargeted.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="image"/> is from another document, or either image is an inline image.</exception>
    /// <remarks>
    /// ISO 32000-2 §7.8.3 and §8.9.5. The image is painted under the same CTMs, so the replacement fills the same unit squares. The old
    /// image stream is not changed, so existing <see cref="PdfImage"/> views of it stay valid; nothing refers to it any more
    /// once no other object does, and a save with <see cref="PdfSaveOptions.WithRemoveUnreachableObjects"/> drops it. An image used as
    /// another's soft mask or alternate is not a resource entry and is not retargeted. A mutation.
    /// </remarks>
    public int ReplaceImage(PdfImage image, PdfImage replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        return ImageEditing.ReplaceEverywhere(this, image, replacement);
    }

    /// <summary>
    /// Removes every use of an image XObject: each <c>Do</c> that paints it (in pages, forms, soft-mask groups, tiling patterns and
    /// annotation appearances), with a marked-content sequence it is the only paint of, then the resource entries that name it.
    /// </summary>
    /// <param name="image">The image XObject to remove, from this document.</param>
    /// <returns>The number of resource entries removed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="image"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="image"/> is from another document, or is an inline image.</exception>
    /// <remarks>
    /// ISO 32000-2 §7.8.3, §8.9.5, §14.6 and §14.7.5. Forms are rewritten in place, since every use of them loses the image. A removed
    /// marked-content sequence leaves the structure tree, and a <c>Figure</c> element left with no content is removed. Type 3 glyph
    /// procedures are not rewritten, so a Type 3 font's resource entry for the image stays. A mutation.
    /// </remarks>
    public int RemoveImage(PdfImage image) => ImageEditing.RemoveEverywhere(this, image);
}
