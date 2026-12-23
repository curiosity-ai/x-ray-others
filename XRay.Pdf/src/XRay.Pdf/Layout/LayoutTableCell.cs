using XRay.Pdf.Structure;

namespace XRay.Pdf.Layout;

/// <summary>A cell of a table: a header or data cell, with its place in the table's grid, its spans and its header cells.</summary>
/// <remarks>
/// ISO 32000-2 §14.8.4.8.3 (Table 371, <c>TH</c> and <c>TD</c>, and the algorithm that finds a cell's headers) and §14.8.5.7
/// (Table 384, <c>RowSpan</c>, <c>ColSpan</c>, <c>Headers</c>, <c>Scope</c>).
/// </remarks>
public sealed class LayoutTableCell : LayoutNode
{
    private static readonly LayoutTableCell[] NoHeaders = [];
    private List<LayoutTableCell>? _headers;

    /// <summary>
    /// The headers found for the cell, made when the first is asked for: most cells are never asked, and a tree of tables holds
    /// thousands of cells, so a cell carries one reference for them rather than one each.
    /// </summary>
    private FoundHeaders? _found;

    /// <summary>The cell's <c>Scope</c> attribute: 0 for none, else 1 <c>Row</c>, 2 <c>Column</c>, 3 <c>Both</c>.</summary>
    private byte _scope;

    internal LayoutTableCell(PdfStructureElement? element, bool isHeader, int rowSpan, int columnSpan)
        : base(LayoutNodeKind.TableCell, element)
    {
        IsHeader = isHeader;
        RowSpan = rowSpan;
        ColumnSpan = columnSpan;
    }

    /// <summary>Gets a value indicating whether the cell is a header cell (<c>TH</c>) rather than a data cell (<c>TD</c>).</summary>
    /// <remarks>ISO 32000-2 Table 371.</remarks>
    public bool IsHeader { get; }

    /// <summary>Gets the number of rows the cell spans, at least 1 and at most the rows left in the table.</summary>
    /// <remarks>ISO 32000-2 Table 384 (<c>RowSpan</c>, default 1).</remarks>
    public int RowSpan { get; internal set; }

    /// <summary>Gets the number of columns the cell spans, at least 1.</summary>
    /// <remarks>ISO 32000-2 Table 384 (<c>ColSpan</c>, default 1).</remarks>
    public int ColumnSpan { get; }

    /// <summary>
    /// Gets the index of the grid row the cell starts in, counting the table's rows from 0; -1 when the cell is not in a row of a table.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.8.4.8.3: rows in order; a cell above whose row span reaches this row takes its place.</remarks>
    public int Row { get; internal set; } = -1;

    /// <summary>
    /// Gets the index of the grid column the cell starts in, from 0: the first column of its row that no cell before it, in its row
    /// or spanning down from a row above, occupies; -1 when the cell is not in a row of a table.
    /// </summary>
    /// <remarks>ISO 32000-2 Table 384 (<c>RowSpan</c>, <c>ColSpan</c>).</remarks>
    public int Column { get; internal set; } = -1;

    /// <summary>Gets the header cells the cell's <c>Headers</c> attribute names by their element IDs, in the order given; empty when it names none.</summary>
    /// <remarks>
    /// ISO 32000-2 Table 384 (<c>Headers</c>) and §14.8.4.8.3. IDs that name no header cell of the tree are skipped. Headers found by
    /// the implicit algorithm of §14.8.4.8.3 (from <c>Scope</c> and position) are not added: <see cref="EffectiveHeaders"/> has them.
    /// </remarks>
    public IReadOnlyList<LayoutTableCell> Headers => (IReadOnlyList<LayoutTableCell>?)_headers ?? NoHeaders;

    /// <summary>
    /// Gets what a header cell is a header of: <c>Row</c>, <c>Column</c> or <c>Both</c>. It is the cell's <c>Scope</c> attribute,
    /// else the value assumed from its position: <c>Both</c> in the first row and column, else <c>Column</c> in the first row,
    /// else <c>Row</c> in the first column, else <c>Both</c>. <see langword="null"/> for a data cell.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.8.5.7, Table 384 (<c>Scope</c>); the first row and column are those of the table's grid.</remarks>
    public string? Scope => !IsHeader ? null : ExplicitScope ?? TableHeaders.AssumedScope(this);

    /// <summary>
    /// Gets the header cells associated with the cell. When its <c>Headers</c> attribute is set: the cells it names, and those the
    /// header cells among them name in turn. Otherwise the cells the implicit algorithm finds: the headers of its row, then those of
    /// its column, each from the most specific to the most general. Empty when the cell has none.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §14.8.4.8.3 (the algorithm after Table 371) and Table 384 (<c>Headers</c>: "the headers associated with any cell
    /// shall be those in its Headers array plus those in the Headers array of any TH cells in that array, and so on recursively").
    /// The search starts from the cell's position in the grid and runs to the first cell of its row and of its column; a header
    /// cell on the way counts when its <see cref="Scope"/> is <c>Both</c> or the direction searched. Found on first use and kept;
    /// only cells of the tree are listed. Safe to read from several threads.
    /// </remarks>
    public IReadOnlyList<LayoutTableCell> EffectiveHeaders
    {
        get
        {
            FoundHeaders found = Found;
            if (Volatile.Read(ref found.Effective) is { } headers)
            {
                return headers;
            }

            headers = HasHeadersAttribute ? NamedHeaders() : TableHeaders.Find(this);
            return Interlocked.CompareExchange(ref found.Effective, headers, null) ?? headers;
        }
    }

    /// <summary>The cell's <c>Scope</c> attribute when it has a valid one (Table 384).</summary>
    internal string? ExplicitScope
    {
        get => _scope switch
        {
            1 => "Row",
            2 => "Column",
            3 => "Both",
            _ => null,
        };
        set => _scope = value switch
        {
            "Row" => 1,
            "Column" => 2,
            "Both" => 3,
            _ => 0,
        };
    }

    /// <summary>Whether the cell has a <c>Headers</c> attribute, even one that names no header cell of the tree.</summary>
    internal bool HasHeadersAttribute { get; set; }

    internal void AddHeader(LayoutTableCell header) => (_headers ??= []).Add(header);

    internal void KeepHeaders(Predicate<LayoutTableCell> keep) => _headers?.RemoveAll(header => !keep(header));

    /// <summary>The row headers (or column headers) the implicit algorithm found for the cell, once it has run.</summary>
    internal LayoutTableCell[]? ImplicitHeaders(bool alongRow) =>
        Volatile.Read(ref _found) is { } found ? Volatile.Read(ref alongRow ? ref found.Row : ref found.Column) : null;

    internal void SetImplicitHeaders(bool alongRow, LayoutTableCell[] headers)
    {
        FoundHeaders found = Found;
        Volatile.Write(ref alongRow ? ref found.Row : ref found.Column, headers);
    }

    private FoundHeaders Found
    {
        get
        {
            if (Volatile.Read(ref _found) is { } found)
            {
                return found;
            }

            found = new FoundHeaders();
            return Interlocked.CompareExchange(ref _found, found, null) ?? found;
        }
    }

    /// <summary>The cells <c>Headers</c> names, then those the header cells among them name, and so on (Table 384); each once.</summary>
    private LayoutTableCell[] NamedHeaders()
    {
        var all = new List<LayoutTableCell>(Headers);
        for (int index = 0; index < all.Count; index++)
        {
            foreach (LayoutTableCell named in all[index].Headers)
            {
                if (!ReferenceEquals(named, this) && !all.Contains(named))
                {
                    all.Add(named);
                }
            }
        }

        return [.. all];
    }

    /// <summary>What has been found for a cell: its <see cref="EffectiveHeaders"/>, and the implicit algorithm's row and column headers.</summary>
    private sealed class FoundHeaders
    {
        public LayoutTableCell[]? Effective;
        public LayoutTableCell[]? Row;
        public LayoutTableCell[]? Column;
    }
}
