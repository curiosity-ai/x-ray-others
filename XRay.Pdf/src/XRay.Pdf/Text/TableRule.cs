namespace XRay.Pdf.Text;

/// <summary>A table found by its header cells among the tables of the document's layout tree.</summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §14.8.4.8.3 (Table 371): the tables are <see cref="Layout.LayoutTree.Tables"/>, from the structure tree when the
/// document is tagged and detected from the page geometry otherwise, each laid out as <see cref="Layout.LayoutTable.ToGrid"/> lays it
/// out (a table split over pages is one grid).
/// </para>
/// <para>
/// A table matches when one row of its grid has a cell for each of <see cref="Headers"/>, compared with case ignored and runs of
/// white space folded to one space. The result (<see cref="ExtractedTable.Rows"/>) is that row and every row after it, cut to the
/// matched columns in the order of <see cref="Headers"/>. Every matching table, in reading order, is a result.
/// </para>
/// </remarks>
public sealed class TableRule : ExtractionRule
{
    /// <summary>Creates a rule for a table.</summary>
    /// <param name="name">The table's name.</param>
    /// <param name="headers">The header cells to find, in the order the result's columns take.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is <see langword="null"/>, empty or white space; <paramref name="headers"/> is empty or holds an empty or white-space header.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="headers"/> is <see langword="null"/>.</exception>
    /// <remarks>ISO 32000-2 §14.8.4.8.3.</remarks>
    public TableRule(string name, IReadOnlyList<string> headers)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(headers);
        if (headers.Count == 0)
        {
            throw new ArgumentException("A table rule needs at least one header.", nameof(headers));
        }

        var copy = new string[headers.Count];
        for (int index = 0; index < copy.Length; index++)
        {
            if (string.IsNullOrWhiteSpace(headers[index]))
            {
                throw new ArgumentException("A header shall not be empty or white space.", nameof(headers));
            }

            copy[index] = headers[index];
        }

        Headers = copy;
    }

    /// <summary>Gets the header cells to find.</summary>
    public IReadOnlyList<string> Headers { get; }
}
