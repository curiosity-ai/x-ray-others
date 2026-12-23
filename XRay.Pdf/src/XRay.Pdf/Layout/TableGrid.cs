namespace XRay.Pdf.Layout;

/// <summary>Lays a table, and the parts that continue it, out as a dense grid of text.</summary>
/// <remarks>ISO 32000-2 §14.8.4.8.3 (Table 371) and §14.8.5.7 (Table 384, <c>RowSpan</c> and <c>ColSpan</c>).</remarks>
internal static class TableGrid
{
    /// <summary>Builds the grid of <paramref name="table"/> and the parts after it; <paramref name="headerRows"/> is how many of its first rows are header rows.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> Build(LayoutTable table, CsvSpanMode spans, out int headerRows)
    {
        LayoutNode root = RootOf(table);
        var rows = new List<Slot[]>();
        string[][]? header = null;
        headerRows = 0;
        for (LayoutTable? part = table; part is not null; part = part.NextPart is { } next && ReferenceEquals(RootOf(next), root) ? next : null)
        {
            Slot[][] slots = Place(part, out int partHeaderRows);
            int skip = 0;
            if (header is null)
            {
                headerRows = partHeaderRows;
                header = [.. slots.Take(partHeaderRows).Select(static row => Texts(row, CsvSpanMode.Repeat))];
            }
            else if (header.Length > 0 && slots.Length >= header.Length
                && header.Select((texts, index) => SameTexts(texts, Texts(slots[index], CsvSpanMode.Repeat))).All(static same => same))
            {
                // A header repeated at the top of a later part.
                skip = header.Length;
            }

            rows.AddRange(slots.Skip(skip));
        }

        int columns = rows.Count == 0 ? 0 : rows.Max(static row => row.Length);
        if (columns == 0)
        {
            headerRows = 0;
            return [];
        }

        var grid = new IReadOnlyList<string>[rows.Count];
        for (int row = 0; row < rows.Count; row++)
        {
            string[] texts = Texts(rows[row], spans);
            if (texts.Length < columns)
            {
                // A ragged row, or a narrower part: padded with empty fields.
                Array.Resize(ref texts, columns);
                Array.Fill(texts, string.Empty, rows[row].Length, columns - rows[row].Length);
            }

            grid[row] = texts;
        }

        return grid;
    }

    /// <summary>A cell's text with each line break, and the white space around it, folded to one space.</summary>
    public static string Fold(string text)
    {
        if (text.AsSpan().IndexOfAny('\r', '\n') < 0)
        {
            return text.Trim();
        }

        return string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>Places the cells of one part in a grid of its own; <paramref name="headerRows"/> counts its first rows whose cells are all header cells.</summary>
    private static Slot[][] Place(LayoutTable part, out int headerRows)
    {
        var cells = new List<LayoutTableCell>();
        int rows = part.RowCount;
        int columns = part.ColumnCount;
        foreach (LayoutNode child in part.Children)
        {
            if (child.Kind != LayoutNodeKind.TableRow)
            {
                continue;
            }

            foreach (LayoutNode node in child.Children)
            {
                if (node is LayoutTableCell { Row: >= 0, Column: >= 0 } cell)
                {
                    cells.Add(cell);
                    rows = Math.Max(rows, cell.Row + Math.Max(1, cell.RowSpan));
                    columns = Math.Max(columns, cell.Column + Math.Max(1, cell.ColumnSpan));
                }
            }
        }

        if (columns == 0)
        {
            headerRows = 0;
            return [];
        }

        var slots = new Slot[rows][];
        for (int row = 0; row < rows; row++)
        {
            slots[row] = new Slot[columns];
        }

        var starting = new int[rows];
        var headers = new int[rows];
        foreach (LayoutTableCell cell in cells)
        {
            starting[cell.Row]++;
            headers[cell.Row] += cell.IsHeader ? 1 : 0;
            string text = Fold(cell.Text);
            for (int row = cell.Row; row < Math.Min(rows, cell.Row + Math.Max(1, cell.RowSpan)); row++)
            {
                for (int column = cell.Column; column < Math.Min(columns, cell.Column + Math.Max(1, cell.ColumnSpan)); column++)
                {
                    if (slots[row][column].Text is null)
                    {
                        slots[row][column] = new Slot(text, row == cell.Row && column == cell.Column);
                    }
                }
            }
        }

        headerRows = 0;
        while (headerRows < rows && starting[headerRows] > 0 && headers[headerRows] == starting[headerRows])
        {
            headerRows++;
        }

        return slots;
    }

    private static string[] Texts(Slot[] row, CsvSpanMode spans)
    {
        var texts = new string[row.Length];
        for (int column = 0; column < row.Length; column++)
        {
            Slot slot = row[column];
            texts[column] = slot.Text is null || (spans == CsvSpanMode.FirstCellOnly && !slot.Origin) ? string.Empty : slot.Text;
        }

        return texts;
    }

    private static bool SameTexts(string[] header, string[] row)
    {
        int columns = Math.Max(header.Length, row.Length);
        for (int column = 0; column < columns; column++)
        {
            string left = column < header.Length ? header[column] : string.Empty;
            string right = column < row.Length ? row[column] : string.Empty;
            if (!string.Equals(left, right, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static LayoutNode RootOf(LayoutNode node)
    {
        while (node.Parent is { } parent)
        {
            node = parent;
        }

        return node;
    }

    /// <summary>A grid position: the text of the cell covering it (<see langword="null"/> when none does), and whether the cell starts there.</summary>
    private readonly record struct Slot(string? Text, bool Origin);
}
