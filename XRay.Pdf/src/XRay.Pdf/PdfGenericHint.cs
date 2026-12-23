namespace XRay.Pdf;

/// <summary>
/// One group of objects stored together that a generic hint table describes: the outline, thread information, named destination,
/// information dictionary or page label objects of a linearized file, or the thumbnail shared objects.
/// </summary>
/// <remarks>ISO 32000-2 F.4.5, Table F.9, and F.4.4, Table F.7 items 9 to 12.</remarks>
public sealed class PdfGenericHint
{
    internal PdfGenericHint(int firstObjectNumber, int objectCount, long offset, long length)
    {
        FirstObjectNumber = firstObjectNumber;
        ObjectCount = objectCount;
        Offset = offset;
        Length = length;
    }

    /// <summary>Gets the object number of the group's first object; the others follow it in number order.</summary>
    /// <remarks>ISO 32000-2 Table F.9, item 1.</remarks>
    public int FirstObjectNumber { get; }

    /// <summary>Gets the number of objects in the group.</summary>
    /// <remarks>ISO 32000-2 Table F.9, item 3.</remarks>
    public int ObjectCount { get; }

    /// <summary>Gets the absolute offset of the group's first object in the file, corrected for the primary hint stream (F.4.1).</summary>
    /// <remarks>ISO 32000-2 Table F.9, item 2.</remarks>
    public long Offset { get; }

    /// <summary>Gets the length of the group in bytes.</summary>
    /// <remarks>ISO 32000-2 Table F.9, item 4.</remarks>
    public long Length { get; }
}
