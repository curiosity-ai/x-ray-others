namespace XRay.Pdf.Layout;

/// <summary>How a table's grid (<see cref="LayoutTable.ToGrid"/>) and its CSV fill the positions a cell spanning rows or columns covers.</summary>
/// <remarks>ISO 32000-2 §14.8.4.8.3 (Table 371) and §14.8.5.7 (Table 384, <c>RowSpan</c> and <c>ColSpan</c>).</remarks>
public enum CsvSpanMode
{
    /// <summary>Every grid position the cell covers holds its text.</summary>
    Repeat = 0,

    /// <summary>Only the first position the cell covers (its row and column) holds its text; the others are empty.</summary>
    FirstCellOnly = 1,
}
