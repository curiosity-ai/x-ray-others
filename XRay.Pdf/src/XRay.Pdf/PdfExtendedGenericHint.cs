namespace XRay.Pdf;

/// <summary>
/// One group of objects stored together that an extended generic hint table describes, with the shared object groups its objects
/// use: the interactive form, logical structure or renditions name tree objects of a linearized file.
/// </summary>
/// <remarks>ISO 32000-2 F.4.6, Table F.10.</remarks>
public sealed class PdfExtendedGenericHint
{
    internal PdfExtendedGenericHint(int firstObjectNumber, int objectCount, long offset, long length, IReadOnlyList<int> sharedObjects)
    {
        FirstObjectNumber = firstObjectNumber;
        ObjectCount = objectCount;
        Offset = offset;
        Length = length;
        SharedObjects = sharedObjects;
    }

    /// <summary>Gets the object number of the group's first object; the others follow it in number order.</summary>
    /// <remarks>ISO 32000-2 Table F.10, item 1.</remarks>
    public int FirstObjectNumber { get; }

    /// <summary>Gets the number of objects in the group.</summary>
    /// <remarks>ISO 32000-2 Table F.10, item 3.</remarks>
    public int ObjectCount { get; }

    /// <summary>Gets the absolute offset of the group's first object in the file, corrected for the primary hint stream (F.4.1).</summary>
    /// <remarks>ISO 32000-2 Table F.10, item 2.</remarks>
    public long Offset { get; }

    /// <summary>Gets the length of the group in bytes.</summary>
    /// <remarks>ISO 32000-2 Table F.10, item 4.</remarks>
    public long Length { get; }

    /// <summary>Gets the shared object identifiers the group's objects use: indexes into <see cref="PdfLinearizationHints.SharedObjects"/>.</summary>
    /// <remarks>ISO 32000-2 Table F.10, items 5 to 7.</remarks>
    public IReadOnlyList<int> SharedObjects { get; }
}
