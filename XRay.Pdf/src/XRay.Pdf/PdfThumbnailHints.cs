namespace XRay.Pdf;

/// <summary>The thumbnail hint table of a linearized file: each thumbnail image, in page order, and the thumbnail shared objects.</summary>
/// <remarks>ISO 32000-2 F.4.4, Tables F.7 and F.8.</remarks>
public sealed class PdfThumbnailHints
{
    internal PdfThumbnailHints(IReadOnlyList<PdfThumbnailHint> thumbnails, PdfGenericHint? sharedObjects)
    {
        Thumbnails = thumbnails;
        SharedObjects = sharedObjects;
    }

    /// <summary>Gets one entry per page that has a thumbnail image, in page order starting with page 0.</summary>
    /// <remarks>ISO 32000-2 Table F.7, item 3, and Table F.8.</remarks>
    public IReadOnlyList<PdfThumbnailHint> Thumbnails { get; }

    /// <summary>Gets the thumbnail shared objects section, or <see langword="null"/> when the table states none.</summary>
    /// <remarks>ISO 32000-2 Table F.7, items 9 to 12.</remarks>
    public PdfGenericHint? SharedObjects { get; }
}
