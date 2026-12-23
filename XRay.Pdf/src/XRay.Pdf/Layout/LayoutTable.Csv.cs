using System.Globalization;
using System.Text;

namespace XRay.Pdf.Layout;

/// <content>The table as a dense grid of text and as CSV: ISO 32000-2 §14.8.4.8.3 and §14.8.5.7, RFC 4180.</content>
public sealed partial class LayoutTable
{
    /// <summary>
    /// Returns the table as a dense grid of text: a row for each grid row and a string for each column, with the rows of the parts
    /// that continue it on later pages (<see cref="NextPart"/>) after its own.
    /// </summary>
    /// <param name="spans">How the positions a cell spanning rows or columns covers are filled.</param>
    /// <returns>The rows, each as wide as the widest; empty when the table has no columns.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="spans"/> is not a defined value.</exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §14.8.4.8.3 (Table 371) and §14.8.5.7 (Table 384). Each cell is placed by its <see cref="LayoutTableCell.Row"/> and
    /// <see cref="LayoutTableCell.Column"/> and covers <see cref="LayoutTableCell.RowSpan"/> by <see cref="LayoutTableCell.ColumnSpan"/>
    /// positions; where two cells claim a position, the one first in reading order keeps it. A position no cell covers is empty, so
    /// ragged rows are padded. A cell's text is its <see cref="LayoutNode.Text"/> with each line break folded to one space, so a
    /// nested table's text is flattened into its cell.
    /// </para>
    /// <para>
    /// A table split over pages is one grid (§14.8.4.8.3: one <c>Table</c> element): each later part's rows follow, without its first
    /// rows when their text equals the table's header rows (its first rows whose cells are all header cells), as a header repeated
    /// on each page is. Called on a later part, the grid starts at that part. The grid is computed on each call from the tree; the
    /// table does not keep it. Safe to call from several threads.
    /// </para>
    /// </remarks>
    public IReadOnlyList<IReadOnlyList<string>> ToGrid(CsvSpanMode spans = CsvSpanMode.FirstCellOnly)
    {
        if (spans is not (CsvSpanMode.Repeat or CsvSpanMode.FirstCellOnly))
        {
            throw new ArgumentOutOfRangeException(nameof(spans), spans, "Not a defined span mode.");
        }

        return TableGrid.Build(this, spans, out _);
    }

    /// <summary>Writes the table as CSV (RFC 4180): a record for each row of its grid (<see cref="ToGrid"/>), fields in column order.</summary>
    /// <param name="writer">Where to write.</param>
    /// <param name="options">How to write; <see langword="null"/> for the defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §14.8.4.8.3 and §14.8.5.7; RFC 4180 §2. Every record, the last too, ends with <see cref="CsvSaveOptions.NewLine"/>,
    /// and has as many fields as the table has columns. A field holding the delimiter, a quotation mark or a line break is enclosed
    /// in quotation marks, each quotation mark inside it doubled. Text is written as extracted: numbers, dates and amounts are not
    /// parsed or reformatted. A table with no columns writes nothing.
    /// </para>
    /// <para>
    /// The parts of a table split over pages are written once, as <see cref="ToGrid"/> joins them. The file is not read again: nothing
    /// is recorded in <see cref="PdfDocument.Diagnostics"/>. Safe to call from several threads.
    /// </para>
    /// </remarks>
    public void SaveCsv(TextWriter writer, CsvSaveOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        options ??= new CsvSaveOptions();
        IReadOnlyList<IReadOnlyList<string>> grid = TableGrid.Build(this, options.Spans, out int headerRows);
        for (int row = options.IncludeHeader ? 0 : headerRows; row < grid.Count; row++)
        {
            IReadOnlyList<string> fields = grid[row];
            for (int column = 0; column < fields.Count; column++)
            {
                if (column > 0)
                {
                    writer.Write(options.Delimiter);
                }

                WriteField(writer, fields[column], options);
            }

            writer.Write(options.NewLine);
        }
    }

    /// <summary>Returns the table as CSV, as <see cref="SaveCsv"/> writes it.</summary>
    /// <param name="options">How to write; <see langword="null"/> for the defaults.</param>
    /// <returns>The CSV; empty for a table with no columns.</returns>
    /// <remarks>ISO 32000-2 §14.8.4.8.3 and §14.8.5.7; RFC 4180. See <see cref="SaveCsv"/>.</remarks>
    public string ToCsv(CsvSaveOptions? options = null)
    {
        using var writer = new StringWriter(new StringBuilder(), CultureInfo.InvariantCulture);
        SaveCsv(writer, options);
        return writer.ToString();
    }

    private static void WriteField(TextWriter writer, string field, CsvSaveOptions options)
    {
        bool quote = field.AsSpan().IndexOfAny('"', '\r', '\n') >= 0
            || field.Contains(options.Delimiter, StringComparison.Ordinal)
            || field.Contains(options.NewLine, StringComparison.Ordinal);
        if (!quote)
        {
            writer.Write(field);
            return;
        }

        writer.Write('"');
        writer.Write(field.Replace("\"", "\"\"", StringComparison.Ordinal));
        writer.Write('"');
    }
}
