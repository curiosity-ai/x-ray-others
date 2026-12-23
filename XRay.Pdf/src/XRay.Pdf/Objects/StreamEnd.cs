namespace XRay.Pdf.Objects;

/// <summary>
/// What separates a stream's data, as its <c>Length</c> gives it, from the <c>endstream</c> keyword in the file. ISO 32000-2 §7.3.8.1
/// says an end-of-line marker should; ISO 19005-2 §6.1.7.1 (veraPDF rules 6.1.7.1-1 and 6.1.7.1-2) says one shall, outside the length.
/// </summary>
/// <remarks>ISO 32000-2 §7.3.8.1; ISO 19005-2 §6.1.7.1.</remarks>
internal enum StreamEnd : byte
{
    /// <summary>An end-of-line marker, or a stream not read from a file.</summary>
    EndOfLine,

    /// <summary>Nothing, and the data's last byte is an end-of-line marker: the <c>Length</c> counts the marker before <c>endstream</c>.</summary>
    LengthCountsEndOfLine,

    /// <summary>No end-of-line marker: <c>endstream</c> follows the data directly, or after other white-space.</summary>
    NoEndOfLine,
}
