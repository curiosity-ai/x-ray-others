namespace XRay.Pdf.Rendering;

/// <summary>
/// The work one software render may spend: the points its curves and round joins and caps are flattened into, and the
/// coverage cells its shapes are scan converted into. The backend that renders the page and the backends it renders groups, soft
/// masks, tiling cells and overprint previews with share one, so the budget is the page's.
/// </summary>
/// <remarks>
/// <para>
/// Both budgets count work in the order the display list is replayed, never time, so a render past them is the same however many
/// times, on whatever thread and in however many slices it is drawn. They are far above what real files need: over the corpora
/// (about 5,900 files, up to eight pages each, at 9, 72 and 300 DPI, and the densest and largest pages at 600 and 1200 DPI) a page
/// flattened at most 756,000 points at 300 DPI and 1.04 million at 600 DPI, swept at most 2.65 million cells (a 172-million-pixel
/// page at 600 DPI), and never more than a tenth of a cell per pixel at 72 DPI and above; no render reached either budget.
/// </para>
/// <para>
/// Past the point budget, a curve is flattened into at most <see cref="DegradedSegments"/> segments, and so is a round join or cap:
/// the shape is still painted, more coarsely. Past the cell budget, later fills, strokes and glyphs are not painted, and a later clip
/// path clips everything. Each records one diagnostic per render (<see cref="SoftwareRasterizer.FlatteningBudgetExceededCode"/>,
/// <see cref="SoftwareRasterizer.CoverageBudgetExceededCode"/>).
/// </para>
/// </remarks>
internal sealed class RenderWork
{
    /// <summary>The flattened points one render may spend at full precision: 8,388,608, 11 times the corpora's highest at 300 DPI and 8 at 600.</summary>
    /// <remarks>Lower than the cell budget's margin: past it every shape is still painted, only with coarser curves.</remarks>
    internal const long PointBudget = 1 << 23;

    /// <summary>The most segments a curve, round join or round cap is flattened into once <see cref="PointBudget"/> is spent.</summary>
    internal const int DegradedSegments = 16;

    /// <summary>The cells one render may sweep on top of <see cref="CellsPerPixel"/> per pixel: 16,777,216.</summary>
    /// <remarks>With the per-pixel term at least 30 times the corpora's highest at every resolution measured (at 9 DPI, where a page has
    /// few pixels, the base alone is 66 times the highest).</remarks>
    internal const long CellBudget = 1 << 24;

    /// <summary>The cells one render may sweep per pixel of its bitmap, on top of <see cref="CellBudget"/>.</summary>
    internal const long CellsPerPixel = 2;

    private long _pointBudget = PointBudget;
    private long _cellBase = CellBudget;
    private long _cellsPerPixel = CellsPerPixel;
    private long _cellLimit = CellBudget;
    private bool _pointsReported;
    private bool _cellsReported;

    /// <summary>Gets the points flattened so far.</summary>
    public long Points { get; private set; }

    /// <summary>Gets the cells swept so far.</summary>
    public long Cells { get; private set; }

    /// <summary>Gets whether the point budget is spent: curves, round joins and caps flatten into at most <see cref="DegradedSegments"/>.</summary>
    public bool PointsSpent => Points > _pointBudget;

    /// <summary>Gets the points left at full precision (negative once spent).</summary>
    public long PointsLeft => _pointBudget - Points;

    /// <summary>Gets whether the cell budget is spent: later shapes are not scan converted.</summary>
    public bool CellsSpent => Cells > _cellLimit;

    /// <summary>Gets the most segments a curve or arc is flattened into now: <paramref name="full"/>, or <see cref="DegradedSegments"/> once the points are spent.</summary>
    /// <param name="full">The limit within the budget.</param>
    /// <returns>The limit.</returns>
    public int SegmentLimit(int full) => PointsSpent ? Math.Min(full, DegradedSegments) : full;

    /// <summary>Starts a render of <paramref name="width"/> by <paramref name="height"/> pixels.</summary>
    /// <param name="width">The bitmap's width.</param>
    /// <param name="height">The bitmap's height.</param>
    public void Reset(int width, int height)
    {
        Points = 0;
        Cells = 0;
        _pointsReported = false;
        _cellsReported = false;
        _cellLimit = _cellBase + (_cellsPerPixel * Math.Max(0, width) * (long)Math.Max(0, height));
    }

    /// <summary>Sets smaller budgets for tests, which count what a budget does without spending millions of points: they last until changed.</summary>
    /// <param name="points">The point budget.</param>
    /// <param name="cells">The cell budget's base.</param>
    /// <param name="cellsPerPixel">The cell budget's term per pixel.</param>
    internal void SetBudgets(long points, long cells, long cellsPerPixel)
    {
        _pointBudget = points;
        _cellBase = cells;
        _cellsPerPixel = cellsPerPixel;
    }

    /// <summary>Adds the points one curve or arc was flattened into.</summary>
    /// <param name="count">The points.</param>
    public void AddPoints(int count) => Points += count;

    /// <summary>Adds the cells (or, for a stroke, the pieces) of one shape, once, as it is sorted.</summary>
    /// <param name="count">The cells.</param>
    public void AddCells(int count) => Cells += count;

    /// <summary>Whether the point budget is spent and not yet reported; true once.</summary>
    /// <returns>Whether to report it now.</returns>
    public bool ClaimPointsReport()
    {
        if (!PointsSpent || _pointsReported)
        {
            return false;
        }

        _pointsReported = true;
        return true;
    }

    /// <summary>Whether the cell budget is spent and not yet reported; true once.</summary>
    /// <returns>Whether to report it now.</returns>
    public bool ClaimCellsReport()
    {
        if (!CellsSpent || _cellsReported)
        {
            return false;
        }

        _cellsReported = true;
        return true;
    }
}
