using System.Runtime.CompilerServices;
using XRay.Pdf.Caching;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Rendering;

/// <summary>
/// A decoded image XObject (with its masks) or stencil mask in the document's image cache, or the knowledge that it
/// cannot be painted (both <see langword="null"/>; its reason is already a diagnostic).
/// </summary>
/// <param name="owner">The document's owner.</param>
/// <param name="epoch">The document's epoch read before decoding.</param>
/// <param name="image">The image, for a key that is not a stencil.</param>
/// <param name="mask">The mask, for a stencil key.</param>
/// <remarks>ISO 32000-2 §8.9.5.1.</remarks>
internal sealed class DisplayImageEntry(CosOwner owner, long epoch, DisplayImage? image, DisplayImageMask? mask) : EpochEntry(owner, epoch)
{
    /// <summary>The bytes charged for an entry beyond what it holds.</summary>
    public const long Overhead = 64;

    /// <summary>The cache slot of an image XObject painted as an image: the key is its stream.</summary>
    public const int ImageSlot = -2;

    /// <summary>The cache slot of an image XObject painted as a stencil mask: the key is its stream.</summary>
    public const int StencilSlot = -1;

    /// <summary>Gets the image; <see langword="null"/> for a stencil or an image that cannot be painted.</summary>
    public DisplayImage? Image { get; } = image;

    /// <summary>Gets the stencil mask; <see langword="null"/> for an image or a mask that cannot be painted.</summary>
    public DisplayImageMask? Mask { get; } = mask;

    /// <inheritdoc/>
    public override long Bytes { get; } = Overhead + (image?.RetainedBytes ?? 0) + (mask?.RetainedBytes ?? 0);
}

/// <summary>
/// The samples of an image kept encoded in a display list, decoded at one reduction when it was drawn, in the
/// document's image cache under the image and the reduction. Always current: the image is immutable, so its samples are too.
/// </summary>
/// <param name="samples">The samples.</param>
/// <remarks>ISO 32000-2 §8.9.5.1.</remarks>
internal sealed class DisplayImageSamplesEntry(DecodedImage samples) : IBudgetedEntry
{
    /// <summary>Gets the samples.</summary>
    public DecodedImage Samples { get; } = samples;

    /// <inheritdoc/>
    public long Bytes { get; } = DisplayImageEntry.Overhead + samples.RetainedBytes;

    /// <inheritdoc/>
    public bool IsCurrent => true;
}

/// <summary>
/// A glyph outline in the document's glyph cache: the path a font program gave for a glyph id, empty when it gave none.
/// A program never changes once parsed (a changed font file parses into a new program), so the entry is always current.
/// </summary>
/// <param name="verbs">The path's verbs.</param>
/// <param name="points">The path's points.</param>
/// <remarks>ISO 32000-2 §9.9.1.</remarks>
internal sealed class GlyphOutlineEntry(PathVerb[] verbs, PathPoint[] points) : IBudgetedEntry
{
    /// <summary>The bytes charged for an entry beyond its path.</summary>
    public const long Overhead = 64;

    /// <summary>Gets the outline in glyph space.</summary>
    public PathView Path => new(verbs, points);

    /// <inheritdoc/>
    public long Bytes { get; } = Overhead + ((long)verbs.Length * Unsafe.SizeOf<PathVerb>()) + ((long)points.Length * Unsafe.SizeOf<PathPoint>());

    /// <inheritdoc/>
    public bool IsCurrent => true;

    /// <summary>Returns the bytes an entry for <paramref name="path"/> would be charged, before copying it.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The bytes.</returns>
    public static long BytesOf(PathView path) =>
        Overhead + ((long)path.Verbs.Length * Unsafe.SizeOf<PathVerb>()) + ((long)path.Points.Length * Unsafe.SizeOf<PathPoint>());
}

/// <summary>A page's display list in the document's display-list cache, current while the document is unchanged.</summary>
/// <param name="owner">The document's owner.</param>
/// <param name="epoch">The document's epoch read before building.</param>
/// <param name="list">The list.</param>
internal sealed class DisplayListEntry(CosOwner owner, long epoch, DisplayList list) : EpochEntry(owner, epoch)
{
    /// <summary>The bytes charged for an entry beyond its list.</summary>
    public const long Overhead = 64;

    /// <summary>Gets the list.</summary>
    public DisplayList List { get; } = list;

    /// <inheritdoc/>
    public override long Bytes { get; } = Overhead + list.RetainedBytes;
}

/// <summary>What a kept display list was built from besides the document: the page, its layers and intent, and the content limits.</summary>
/// <param name="Page">The page object.</param>
/// <param name="Layers">The layers in the list.</param>
/// <param name="Intent">The intent the annotations were chosen for.</param>
/// <param name="MaxOperands">The content limit on operands.</param>
/// <param name="MaxSaveDepth">The content limit on the graphics state stack.</param>
/// <param name="MaxNestingDepth">The content limit on nested streams.</param>
/// <param name="MaxNestedContentLength">The content limit on the nested content one run executes: a list built under a lower limit may
/// lack streams a higher one runs, so lists built under different limits are kept apart.</param>
/// <param name="TransientFieldAppearances">Whether widgets without an appearance were drawn with a display-only one.</param>
/// <param name="RedactionPreview">Whether Redact annotations were drawn as they will look once applied.</param>
internal readonly record struct DisplayListKey(
    CosDictionary Page,
    DisplayLayers Layers,
    DisplayIntent Intent,
    int MaxOperands,
    int MaxSaveDepth,
    int MaxNestingDepth,
    long MaxNestedContentLength,
    bool TransientFieldAppearances = false,
    bool RedactionPreview = false)
{
    /// <summary>
    /// Compares field by field, the page first. A viewer looks its list up for every tile it draws, and the equality the compiler writes
    /// for a record goes through a default comparer for each field.
    /// </summary>
    /// <param name="other">The other key.</param>
    /// <returns>Whether both name the same list.</returns>
    public bool Equals(DisplayListKey other) =>
        ReferenceEquals(Page, other.Page)
        && Layers == other.Layers
        && Intent == other.Intent
        && MaxOperands == other.MaxOperands
        && MaxSaveDepth == other.MaxSaveDepth
        && MaxNestingDepth == other.MaxNestingDepth
        && MaxNestedContentLength == other.MaxNestedContentLength
        && TransientFieldAppearances == other.TransientFieldAppearances
        && RedactionPreview == other.RedactionPreview;

    /// <summary>Hashes what tells a document's kept lists apart in practice; the limits, nearly always the defaults, are only compared.</summary>
    /// <returns>The hash code.</returns>
    public override int GetHashCode() => (((RuntimeHelpers.GetHashCode(Page) * 397) ^ (int)Layers) * 397) ^ (int)Intent;
}
