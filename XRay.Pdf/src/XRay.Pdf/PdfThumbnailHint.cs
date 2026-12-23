namespace XRay.Pdf;

/// <summary>One page's thumbnail image in the thumbnail hint table: which page it belongs to and where its objects are.</summary>
/// <remarks>ISO 32000-2 F.4.4, Table F.8.</remarks>
public sealed class PdfThumbnailHint
{
    internal PdfThumbnailHint(int pageIndex, int firstObjectNumber, int objectCount, long offset, long length)
    {
        PageIndex = pageIndex;
        FirstObjectNumber = firstObjectNumber;
        ObjectCount = objectCount;
        Offset = offset;
        Length = length;
    }

    /// <summary>
    /// Gets the zero-based index of the page the thumbnail belongs to, counted from page 0 whatever the first page is: the pages
    /// lacking a thumbnail before it (item 1) are skipped.
    /// </summary>
    /// <remarks>ISO 32000-2 Table F.8, item 1.</remarks>
    public int PageIndex { get; }

    /// <summary>Gets the object number of the thumbnail image's first object: Table F.7 item 1, then accumulated over the thumbnails before.</summary>
    /// <remarks>ISO 32000-2 Table F.7, item 1, and Table F.8, item 2.</remarks>
    public int FirstObjectNumber { get; }

    /// <summary>Gets the number of objects of the thumbnail image.</summary>
    /// <remarks>ISO 32000-2 Table F.8, item 2.</remarks>
    public int ObjectCount { get; }

    /// <summary>Gets the absolute offset of the thumbnail image's first object, corrected for the primary hint stream (F.4.1).</summary>
    /// <remarks>ISO 32000-2 Table F.7, item 2, and Table F.8, item 3 (accumulated thumbnail lengths).</remarks>
    public long Offset { get; }

    /// <summary>Gets the length of the thumbnail image in bytes.</summary>
    /// <remarks>ISO 32000-2 Table F.8, item 3.</remarks>
    public long Length { get; }
}
