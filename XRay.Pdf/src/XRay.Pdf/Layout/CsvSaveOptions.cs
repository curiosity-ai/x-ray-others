namespace XRay.Pdf.Layout;

/// <summary>
/// Options for writing a table as CSV (<see cref="LayoutTable.SaveCsv"/>). Immutable: each <c>With*</c> member returns a changed
/// copy, so one instance is safe to share between threads.
/// </summary>
/// <remarks>ISO 32000-2 §14.8.4.8.3 and §14.8.5.7 (the table the grid comes from); RFC 4180 (the CSV format).</remarks>
public sealed class CsvSaveOptions
{
    /// <summary>Initializes a new instance of the <see cref="CsvSaveOptions"/> class with the defaults: commas, spanned text in the first cell only, header rows written, CR LF line ends.</summary>
    public CsvSaveOptions()
    {
    }

    private CsvSaveOptions(CsvSaveOptions other)
    {
        Delimiter = other.Delimiter;
        Spans = other.Spans;
        IncludeHeader = other.IncludeHeader;
        NewLine = other.NewLine;
    }

    /// <summary>Gets the character between the fields of a record. Default <c>,</c> (RFC 4180).</summary>
    public char Delimiter { get; private init; } = ',';

    /// <summary>Gets how the positions a spanning cell covers are filled. Default <see cref="CsvSpanMode.FirstCellOnly"/>.</summary>
    /// <remarks>ISO 32000-2 §14.8.5.7 (Table 384).</remarks>
    public CsvSpanMode Spans { get; private init; } = CsvSpanMode.FirstCellOnly;

    /// <summary>
    /// Gets a value indicating whether the table's header rows (its first rows whose cells are all header cells) are written. Default
    /// <see langword="true"/>.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.8.4.8.3 (Table 371, <c>TH</c>).</remarks>
    public bool IncludeHeader { get; private init; } = true;

    /// <summary>Gets what ends each record. Default CR LF (RFC 4180).</summary>
    public string NewLine { get; private init; } = "\r\n";

    /// <summary>Returns a copy that separates fields with <paramref name="delimiter"/>, such as a tab or a semicolon.</summary>
    /// <param name="delimiter">The field separator.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="delimiter"/> is a quotation mark, a carriage return, a line feed, or a character of <see cref="NewLine"/>.</exception>
    public CsvSaveOptions WithDelimiter(char delimiter)
    {
        if (delimiter is '"' or '\r' or '\n' || NewLine.Contains(delimiter, StringComparison.Ordinal))
        {
            throw new ArgumentOutOfRangeException(nameof(delimiter), delimiter, "A quotation mark, a line break or a character of the record terminator cannot separate fields.");
        }

        return new(this) { Delimiter = delimiter };
    }

    /// <summary>Returns a copy that fills the positions a spanning cell covers as <paramref name="mode"/> says.</summary>
    /// <param name="mode">How spans are written.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> is not a defined value.</exception>
    /// <remarks>ISO 32000-2 §14.8.5.7.</remarks>
    public CsvSaveOptions WithSpans(CsvSpanMode mode)
    {
        if (mode is not (CsvSpanMode.Repeat or CsvSpanMode.FirstCellOnly))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Not a defined span mode.");
        }

        return new(this) { Spans = mode };
    }

    /// <summary>Returns a copy that writes, or leaves out, the table's header rows.</summary>
    /// <param name="include">Whether to write the header rows.</param>
    /// <returns>The changed copy.</returns>
    /// <remarks>ISO 32000-2 §14.8.4.8.3.</remarks>
    public CsvSaveOptions WithHeader(bool include) => new(this) { IncludeHeader = include };

    /// <summary>Returns a copy that ends each record with <paramref name="newLine"/>, such as a line feed alone.</summary>
    /// <param name="newLine">The record terminator.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="newLine"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="newLine"/> is empty, or holds a quotation mark or the delimiter.</exception>
    public CsvSaveOptions WithNewLine(string newLine)
    {
        ArgumentException.ThrowIfNullOrEmpty(newLine);
        if (newLine.Contains('"', StringComparison.Ordinal) || newLine.Contains(Delimiter, StringComparison.Ordinal))
        {
            throw new ArgumentException("A record terminator cannot hold a quotation mark or the delimiter.", nameof(newLine));
        }

        return new(this) { NewLine = newLine };
    }
}
