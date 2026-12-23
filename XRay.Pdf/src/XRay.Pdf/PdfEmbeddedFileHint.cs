namespace XRay.Pdf;

/// <summary>One embedded file stream group in the embedded file stream hint table: the stream, its objects and the shared objects it uses.</summary>
/// <remarks>ISO 32000-2 F.4.7, Table F.12.</remarks>
public sealed class PdfEmbeddedFileHint
{
    internal PdfEmbeddedFileHint(int streamObjectNumber, int firstObjectNumber, int objectCount, long offset, long length, IReadOnlyList<int> sharedObjects)
    {
        StreamObjectNumber = streamObjectNumber;
        FirstObjectNumber = firstObjectNumber;
        ObjectCount = objectCount;
        Offset = offset;
        Length = length;
        SharedObjects = sharedObjects;
    }

    /// <summary>Gets the object number of the embedded file stream the group is associated with.</summary>
    /// <remarks>ISO 32000-2 Table F.12, item 1.</remarks>
    public int StreamObjectNumber { get; }

    /// <summary>
    /// Gets the object number of the group's first object: Table F.11 item 1 for the first group, then accumulated over the groups
    /// before (the objects of a group have adjacent numbers).
    /// </summary>
    /// <remarks>ISO 32000-2 Table F.11, item 1, and Table F.12, item 2.</remarks>
    public int FirstObjectNumber { get; }

    /// <summary>Gets the number of objects in the group; 0 when the group is only shared object references.</summary>
    /// <remarks>ISO 32000-2 Table F.12, item 2.</remarks>
    public int ObjectCount { get; }

    /// <summary>Gets the absolute offset of the group's first object: Table F.11 item 2, then accumulated group lengths (F.4.1).</summary>
    /// <remarks>ISO 32000-2 Table F.11, item 2, and Table F.12, item 3.</remarks>
    public long Offset { get; }

    /// <summary>Gets the length of the group in bytes; 0 when the group is only shared object references.</summary>
    /// <remarks>ISO 32000-2 Table F.12, item 3.</remarks>
    public long Length { get; }

    /// <summary>Gets the shared object identifiers the group uses: indexes into <see cref="PdfLinearizationHints.SharedObjects"/>.</summary>
    /// <remarks>ISO 32000-2 Table F.12, items 4 and 5.</remarks>
    public IReadOnlyList<int> SharedObjects { get; }
}
