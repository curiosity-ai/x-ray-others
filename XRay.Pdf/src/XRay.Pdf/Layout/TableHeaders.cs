namespace XRay.Pdf.Layout;

/// <summary>Finds the header cells of a table cell that names none: the implicit algorithm of tagged PDF.</summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §14.8.4.8.3, the algorithm after Table 371, and §14.8.5.7, Table 384 (<c>Scope</c>, <c>Headers</c>). From the cell's
/// position the search goes towards the first cell of its row, then towards the first cell of its column. A header cell on the way
/// whose scope is <c>Both</c> or the direction searched (<c>Row</c> along the row, <c>Column</c> up the column) is added, so each
/// list runs from the most specific header to the most general. The search ends at the edge of the table, at a data cell that
/// comes after a header cell, and at a header cell with a <c>Headers</c> attribute, whose named headers are added.
/// </para>
/// <para>
/// The search runs over the grid the structure gives (rows in order, cells in order, spans placed), which is the logical order
/// whatever <c>WritingMode</c> says: the first cell of a row is its start, the first cell of a column its top in block progression.
/// A data cell passes its search on to the data cell before it in the same row (or above it in the same column), which finds the
/// same headers, so the cells of a long column share one list instead of each walking to the top.
/// </para>
/// </remarks>
internal static class TableHeaders
{
    private static readonly LayoutTableCell[] None = [];

    /// <summary>The scope a header cell has when it names none (Table 384): from its place in the first row and the first column.</summary>
    public static string AssumedScope(LayoutTableCell cell) =>
        cell.Row == 0 && cell.Column == 0 ? "Both"
        : cell.Row == 0 ? "Column"
        : cell.Column == 0 ? "Row"
        : "Both";

    /// <summary>The headers the implicit algorithm finds for <paramref name="cell"/>: those of its row, then those of its column.</summary>
    public static LayoutTableCell[] Find(LayoutTableCell cell)
    {
        if (cell.Row < 0 || cell.Column < 0 || cell.Parent?.Parent is not LayoutTable table)
        {
            return None;
        }

        Index index = table.HeaderIndex;
        LayoutTableCell[] row = Search(cell, index, alongRow: true);
        LayoutTableCell[] column = Search(cell, index, alongRow: false);
        if (column.Length == 0)
        {
            return row;
        }

        if (row.Length == 0)
        {
            return column;
        }

        var all = new List<LayoutTableCell>(row.Length + column.Length);
        all.AddRange(row);
        foreach (LayoutTableCell header in column)
        {
            if (!all.Contains(header))
            {
                all.Add(header);
            }
        }

        return [.. all];
    }

    /// <summary>The row headers (or the column headers) of <paramref name="cell"/>, shared with the data cells before it that find the same.</summary>
    private static LayoutTableCell[] Search(LayoutTableCell cell, Index index, bool alongRow)
    {
        if (cell.ImplicitHeaders(alongRow) is { } known)
        {
            return known;
        }

        List<LayoutTableCell>? sharing = null;
        LayoutTableCell current = cell;
        LayoutTableCell[] found;
        while (true)
        {
            LayoutTableCell? before = Before(current, index, alongRow, alongRow ? current.Column - 1 : current.Row - 1, out _);
            if (before is { IsHeader: false } && (alongRow ? before.Row == current.Row : before.Column == current.Column))
            {
                // A data cell before any header cell: the search goes on from it as its own search does.
                if (before.ImplicitHeaders(alongRow) is { } shared)
                {
                    found = shared;
                    break;
                }

                (sharing ??= []).Add(current);
                current = before;
                continue;
            }

            found = Scan(current, index, alongRow);
            break;
        }

        current.SetImplicitHeaders(alongRow, found);
        if (sharing is not null)
        {
            foreach (LayoutTableCell other in sharing)
            {
                other.SetImplicitHeaders(alongRow, found);
            }
        }

        return found;
    }

    /// <summary>The search of §14.8.4.8.3 from <paramref name="cell"/>'s position, towards the first cell of its row or of its column.</summary>
    private static LayoutTableCell[] Scan(LayoutTableCell cell, Index index, bool alongRow)
    {
        List<LayoutTableCell>? headers = null;
        bool headerSeen = false;
        int position = alongRow ? cell.Column - 1 : cell.Row - 1;
        while (position >= 0)
        {
            LayoutTableCell? before = Before(cell, index, alongRow, position, out position);
            if (before is null)
            {
                break;
            }

            if (before.IsHeader)
            {
                headerSeen = true;
                if (before.Scope is "Both" || before.Scope == (alongRow ? "Row" : "Column"))
                {
                    Add(ref headers, before, cell);
                }

                if (before.HasHeadersAttribute)
                {
                    // "a header cell has the Headers attribute set — the headers that are specified are appended to the row/column
                    // list that is being built", and the search ends.
                    foreach (LayoutTableCell named in before.Headers)
                    {
                        Add(ref headers, named, cell);
                    }

                    break;
                }
            }
            else if (headerSeen)
            {
                // "a data cell is found after a header cell".
                break;
            }

            position = (alongRow ? before.Column : before.Row) - 1;
        }

        return headers is null ? None : [.. headers];
    }

    private static void Add(ref List<LayoutTableCell>? headers, LayoutTableCell header, LayoutTableCell cell)
    {
        if (!ReferenceEquals(header, cell) && !(headers ??= []).Contains(header))
        {
            headers.Add(header);
        }
    }

    /// <summary>
    /// The nearest cell at or before <paramref name="from"/> in <paramref name="cell"/>'s row (or column), other than the cell
    /// itself, skipping grid positions no cell covers; <paramref name="position"/> is where it was found.
    /// </summary>
    private static LayoutTableCell? Before(LayoutTableCell cell, Index index, bool alongRow, int from, out int position)
    {
        for (position = from; position >= 0; position--)
        {
            LayoutTableCell? found = alongRow ? index.At(cell.Row, position) : index.At(position, cell.Column);
            if (found is not null && !ReferenceEquals(found, cell))
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// Which cell covers a grid position: the cells that start in each row, in column order, and the cells that span rows. Holds each
    /// cell once, so a damaged table with huge spans costs no more memory than its cells.
    /// </summary>
    internal sealed class Index
    {
        private readonly LayoutTableCell[]?[] _rows;
        private readonly LayoutTableCell[] _spanning;

        public Index(LayoutTable table)
        {
            var rows = new List<LayoutTableCell[]?>();
            var spanning = new List<LayoutTableCell>();
            foreach (LayoutNode row in table.Children)
            {
                if (row.Kind != LayoutNodeKind.TableRow)
                {
                    continue;
                }

                List<LayoutTableCell>? cells = null;
                int index = -1;
                foreach (LayoutNode child in row.Children)
                {
                    if (child is LayoutTableCell { Row: >= 0, Column: >= 0 } cell)
                    {
                        (cells ??= []).Add(cell);
                        index = cell.Row;
                        if (cell.RowSpan > 1)
                        {
                            spanning.Add(cell);
                        }
                    }
                }

                if (cells is null)
                {
                    continue;
                }

                while (rows.Count <= index)
                {
                    rows.Add(null);
                }

                cells.Sort(static (x, y) => x.Column.CompareTo(y.Column));
                rows[index] = [.. cells];
            }

            _rows = [.. rows];
            _spanning = [.. spanning];
        }

        /// <summary>The cell that covers grid position (<paramref name="row"/>, <paramref name="column"/>), or <see langword="null"/>.</summary>
        public LayoutTableCell? At(int row, int column)
        {
            if (row < 0 || column < 0)
            {
                return null;
            }

            if (row < _rows.Length && _rows[row] is { } cells)
            {
                // The last cell that starts at or before the column.
                int low = 0;
                int high = cells.Length - 1;
                while (low <= high)
                {
                    int middle = (low + high) >>> 1;
                    if (cells[middle].Column <= column)
                    {
                        low = middle + 1;
                    }
                    else
                    {
                        high = middle - 1;
                    }
                }

                if (high >= 0 && column - cells[high].Column < cells[high].ColumnSpan)
                {
                    return cells[high];
                }
            }

            foreach (LayoutTableCell cell in _spanning)
            {
                if (cell.Row < row && row - cell.Row < cell.RowSpan && cell.Column <= column && column - cell.Column < cell.ColumnSpan)
                {
                    return cell;
                }
            }

            return null;
        }
    }
}
