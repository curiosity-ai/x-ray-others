namespace XRay.Pdf;

/// <summary>One page's entry in the page offset hint table: where the page's objects are and which shared objects it needs.</summary>
/// <remarks>ISO 32000-2 F.4.2, Table F.4.</remarks>
public sealed class PdfPageHint
{
    internal PdfPageHint(int firstObjectNumber, int objectCount, long offset, long length, IReadOnlyList<int> sharedObjects)
    {
        FirstObjectNumber = firstObjectNumber;
        ObjectCount = objectCount;
        Offset = offset;
        Length = length;
        SharedObjects = sharedObjects;
        SharedObjectPositions = [];
    }

    /// <summary>
    /// Gets the object number of the page's first object: the linearization dictionary's <c>O</c> for the first page, 1 for the
    /// second, then accumulated over the object counts of the pages before.
    /// </summary>
    /// <remarks>ISO 32000-2 Table F.4, item 1.</remarks>
    public int FirstObjectNumber { get; }

    /// <summary>Gets the number of objects of the page, the page object included.</summary>
    /// <remarks>ISO 32000-2 Table F.4, item 1.</remarks>
    public int ObjectCount { get; }

    /// <summary>Gets the absolute offset of the page's page object in the file.</summary>
    /// <remarks>ISO 32000-2 Table F.3, item 2, and Table F.4, item 2: the first page's location, then accumulated page lengths.</remarks>
    public long Offset { get; }

    /// <summary>Gets the length of the page in bytes, from its page object to the last byte of its last object.</summary>
    /// <remarks>ISO 32000-2 Table F.4, item 2.</remarks>
    public long Length { get; }

    /// <summary>Gets the shared object identifiers the page references: indexes into <see cref="PdfLinearizationHints.SharedObjects"/>.</summary>
    /// <remarks>ISO 32000-2 Table F.4, items 3 and 4. Empty for the first page in a conforming file.</remarks>
    public IReadOnlyList<int> SharedObjects { get; }

    /// <summary>
    /// Gets, for each of <see cref="SharedObjects"/> in the same order, the numerator of the fractional position in the page's content
    /// stream where the shared object is first referenced, over <see cref="PdfLinearizationHints.SharedObjectPositionDenominator"/>:
    /// <c>0</c> to <c>d - 1</c> a portion of the content stream, <c>d</c> needed before the page's images and other nonshared objects,
    /// above <c>d</c> needed after them. Empty when the table has no item 5 for the page.
    /// </summary>
    /// <remarks>ISO 32000-2 Table F.4, item 5, and Table F.3, items 12 and 13. Acrobat and qpdf write 0-bit numerators (all 0).</remarks>
    public IReadOnlyList<int> SharedObjectPositions { get; internal init; }

    /// <summary>Gets the offset of the page's content stream object from the start of the page, in bytes.</summary>
    /// <remarks>ISO 32000-2 Table F.4, item 6, and Table F.3, item 6. Acrobat and qpdf write 0 here.</remarks>
    public long ContentOffset { get; internal init; }

    /// <summary>Gets the length of the page's content stream in bytes, object overhead included.</summary>
    /// <remarks>ISO 32000-2 Table F.4, item 7, and Table F.3, item 8. Acrobat and qpdf write the page's length here.</remarks>
    public long ContentLength { get; internal init; }
}
