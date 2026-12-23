using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using XRay.Pdf.Graphics;

namespace XRay.Pdf.Rendering;

/// <summary>
/// Scan-converts one filled shape at a time with analytic anti-aliasing: line segments in device space are clipped to the bitmap,
/// cut at every pixel boundary, and each piece adds its signed height (cover) and the share of its pixel it leaves to its left
/// (area) to the cell of that pixel; a sweep along each row turns the running sum into the fraction of every pixel the shape covers
/// and composites the colour by it.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §10.7.4: device space with pixel boundaries on integer coordinates; shapes are not rounded to pixels. Coverage is the
/// exact area of the pixel inside each edge-bounded region, the cell scheme of FreeType's and Anti-Grain Geometry's scanline
/// rasterizers. The winding value integrated over a pixel decides its coverage: non-zero (§8.5.3.3.2) clamps its magnitude at 1;
/// even-odd (§8.5.3.3.3) folds it into 0..1 by parity. Where several edges cross one pixel, this is the area-weighted estimate every
/// such rasterizer makes; a stroke, whose pieces may overlap, is sampled instead so that it paints their union (<see cref="Union"/>).
/// A shape covering a pixel only partly gives it partial coverage rather than painting it whole; zero-area
/// shapes paint nothing, except for degenerate subpaths, which <see cref="AddPixel"/> handles as §8.5.3.3.1 requires, and, under
/// <see cref="CoverageRule.AnyArea"/>, for subpaths that enclose no area, whose pixels <see cref="AddTouchedLine"/> marks (NOTE 1).
/// </para>
/// <para>
/// Hot path (CLAUDE.md): after warm-up nothing is allocated per shape, segment, cell or scanline. Cells live in pooled arrays that
/// grow by doubling, and are sorted in place by a 64-bit row-and-column key.
/// </para>
/// <para>ISO 32000-2 §10.7.1.</para>
/// </remarks>
internal sealed class ScanlineRasterizer : IDisposable
{
    /// <summary>
    /// The covered share of a pixel below which <see cref="CoverageRule.AnyArea"/> counts it as untouched: the rounding left by
    /// summing the cells' covers and areas, far below anything a shape can cover visibly.
    /// </summary>
    private const double AreaResidue = 1e-9;

    /// <summary>How many sample lines a pixel row is cut into when the shape is painted as a union (<see cref="Union"/>).</summary>
    private const int SampleLines = 4;

    /// <summary>The height of one sample line, in pixels.</summary>
    private const double SampleHeight = 1.0 / SampleLines;

    /// <summary>The slots of one row in a union shape's left-border sums: one per sample line, then the row's mark.</summary>
    private const int BorderStride = SampleLines + 1;

    /// <summary>The fewest pieces a union shape sorts with a radix sort; fewer are cheaper to sort by comparison.</summary>
    private const int RadixThreshold = 64;

    /// <summary>The most crossings at one position whose every order is tried before a shape falls back to the comparison sort.</summary>
    private const int MaxTiedRun = 4;

    /// <summary>The bits of a pixel's position one radix sort pass orders by.</summary>
    private const int RadixBits = 8;

    /// <summary>The buckets of one radix sort pass.</summary>
    private const int RadixBuckets = 1 << RadixBits;

    /// <summary>The fewest cells of a shape that are summed per pixel rather than listed.</summary>
    private const int DenseThreshold = 1 << 18;

    private long[] _keys = ArrayPool<long>.Shared.Rent(1024);
    private Cell[] _cells = ArrayPool<Cell>.Shared.Rent(1024);
    private int _count;

    // One cell per pixel, in place of the list, for a shape with more edges than the area has pixels (GrowCells); null otherwise.
    private Cell[]? _dense;

    // The cells summed into it since, which cost as much time as listed ones.
    private int _denseCount;
    private int _width;
    private int _height;
    private int _lastX = int.MinValue;
    private int _lastY = int.MinValue;
    private bool _sorted;
    private bool _reachesRight;
    private bool _union;
    private bool _resolved;

    // A union shape's edge pieces, one per pixel, before they resolve into cells; and the crossings of one sample line in a pixel.
    private Piece[] _pieces = ArrayPool<Piece>.Shared.Rent(1024);
    private double[] _crossingX = new double[8];
    private double[] _crossingDy = new double[8];

    // Sorting a union shape's pieces, rented on first use: their order, and the radix sort's keys, spare order and sorted keys.
    private int[] _order = [];
    private int[] _spareOrder = [];
    private uint[] _radix = [];
    private uint[] _spareRadix = [];
    private long[] _sortedKeys = [];

    // A union shape's edges on the left border, summed per sample line rather than kept as pieces (BorderStride slots a row: the
    // signed heights of its sample lines, then whether the row has any), and the rows that have some.
    private double[] _border = [];
    private int _borderTop = int.MaxValue;
    private int _borderBottom = -1;

    // A union shape's run of consecutive edges wholly left of the bitmap, not added yet: where it starts and ends, in y.
    private bool _chain;
    private double _chainStart;
    private double _chainEnd;

    /// <summary>
    /// Gets the number of edges every shape of this scan converter was given (<see cref="AddLine"/>), whether or not they reached the
    /// area: what a paint costs, counted instead of timed, for tests that hold a paint to a bound no busy machine can move.
    /// </summary>
    public long EdgesAdded { get; private set; }

    /// <summary>
    /// Gets the number of cells and pieces every shape of this scan converter kept for its sweep, the entries it sorts and walks:
    /// what an edge costs once it reaches the area, counted for the same tests as <see cref="EdgesAdded"/>. Edges summed rather than
    /// kept, such as a union shape's edges on the left border (<see cref="AddBorderPiece"/>), add at most one a row.
    /// </summary>
    public long PiecesKept { get; private set; }

    /// <summary>Gets the width of the area the shape is clipped to, in pixels.</summary>
    public int Width => _width;

    /// <summary>Gets the height of the area the shape is clipped to, in pixels.</summary>
    public int Height => _height;

    /// <summary>Starts a new shape clipped to <c>[0, width) × [0, height)</c>.</summary>
    public void Reset(int width, int height)
    {
        if (_borderBottom >= 0)
        {
            _border.AsSpan(_borderTop * BorderStride, (_borderBottom - _borderTop + 1) * BorderStride).Clear();
            _borderTop = int.MaxValue;
            _borderBottom = -1;
        }

        ReleaseDense();
        _width = width;
        _height = height;
        _count = 0;
        _lastX = int.MinValue;
        _lastY = int.MinValue;
        _sorted = false;
        _reachesRight = false;
        _union = false;
        _resolved = false;
        _chain = false;
    }

    /// <summary>
    /// Gets or sets the clipping path every paint goes through (ISO 32000-2 §8.5.4): <see cref="Fill"/> and <see cref="Paint"/> cut
    /// the shape's coverage by it. <see langword="null"/> clips to the bitmap only.
    /// </summary>
    public RasterClip? Clip { get; set; }

    /// <summary>
    /// Gets or sets how the area a shape covers in a pixel becomes the pixel's coverage, for every sweep (<see cref="Fill"/>,
    /// <see cref="Paint"/> and <see cref="Sweep{TSink}(FillRule, ref TSink)"/>): exact (anti-aliased, the default) or whole pixels only.
    /// </summary>
    public CoverageRule Rule { get; set; }

    /// <summary>
    /// Gets or sets the transparency group paints go into (ISO 32000-2 §11.4), which sees every run of a paint's coverage before the
    /// paint's sink, after the clip: a knockout group or one that keeps its own shape or alpha needs that. <see langword="null"/>
    /// (no group, or a group that needs nothing per paint) hands the runs straight to the sink.
    /// </summary>
    public GroupLayer? Hook { get; set; }

    /// <summary>
    /// Gets or sets whether the shape is painted as the union of its pieces, for a stroke (ISO 32000-2 §8.5.3.1: a stroke paints one
    /// shape, so where its pieces overlap an edge pixel is covered once, not once per piece). Set it on a new shape, before its first
    /// edge; <see cref="Reset"/> turns it off. It takes effect only with the exact <see cref="Rule"/>, and paints with the non-zero
    /// winding rule.
    /// </summary>
    /// <remarks>
    /// Integrating the winding number over a pixel, as the cells do, adds the anti-aliased edges of overlapping pieces before the
    /// non-zero clamp: two pieces each covering half of an edge pixel would paint it whole. A union shape is sampled instead: each
    /// pixel row is cut into <see cref="SampleLines"/> sample lines, an edge crosses each line it reaches once per pixel column, at
    /// the middle of its piece there and with the height of that piece, and a walk along the line, crossings in order of position,
    /// clamps the winding to the line's height between every two of them. Edges are kept as pieces, one per pixel, sorted like cells;
    /// each pixel's clamped coverage becomes one ordinary cell, so the sweep, the clip and the hook stay the same. A shape without
    /// overlaps gets the exact area of every pixel, as before; an overlap is exact along the line and within a sample line across it.
    /// The walk adds about a third to scan conversion (after issue 335 upstream cut it from about as much again), so only strokes use it.
    /// </remarks>
    public bool Union
    {
        get => _union;
        set => _union = value && Rule == CoverageRule.Exact;
    }

    /// <summary>Starts a new shape with the size of the last one.</summary>
    public void Clear() => Reset(_width, _height);

    /// <summary>Gets a value indicating whether the shape has no edges inside the clip.</summary>
    public bool IsEmpty
    {
        get
        {
            EndChain();
            return _count == 0;
        }
    }

    /// <summary>Adds the edge from (x0, y0) to (x1, y1) in device pixels.</summary>
    public void AddLine(double x0, double y0, double x1, double y1)
    {
        EdgesAdded++;
        if (y0 == y1 || !double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(x1) || !double.IsFinite(y1))
        {
            return;
        }

        if (_union && x0 <= 0 && x1 <= 0)
        {
            // Left of the bitmap an edge becomes a vertical edge on its left border with the same rows (below), so a run of them
            // that join end to start adds up to one, from the first one's start to the last one's end (their signed heights in each
            // row telescope). A stroke with a pen far wider than the bitmap outlines most of its pieces out there.
            if (!(_chain && y0 == _chainEnd))
            {
                EndChain();
                _chain = true;
                _chainStart = y0;
            }

            _chainEnd = y1;
            return;
        }

        EndChain();
        AddEdge(x0, y0, x1, y1);
    }

    /// <summary>Adds the run of edges left of the bitmap being collected, if any, as the one edge it adds up to.</summary>
    private void EndChain()
    {
        if (_chain)
        {
            _chain = false;
            if (_chainStart != _chainEnd)
            {
                AddEdge(0, _chainStart, 0, _chainEnd);
            }
        }
    }

    /// <summary>Adds the edge from (x0, y0) to (x1, y1) in device pixels, not horizontal and with finite ends.</summary>
    private void AddEdge(double x0, double y0, double x1, double y1)
    {
        // Rows outside the bitmap never show; the part of the edge in them is dropped (cover only counts in its own row).
        double top = Math.Min(y0, y1);
        double bottom = Math.Max(y0, y1);
        if (bottom <= 0 || top >= _height)
        {
            return;
        }

        if (top < 0 || bottom > _height)
        {
            double t0 = Math.Clamp((0 - y0) / (y1 - y0), 0, 1);
            double t1 = Math.Clamp((_height - y0) / (y1 - y0), 0, 1);
            (double ta, double tb) = (Math.Min(t0, t1), Math.Max(t0, t1));
            double dx = x1 - x0;
            double dy = y1 - y0;
            (x0, y0, x1, y1) = (x0 + (dx * ta), Math.Clamp(y0 + (dy * ta), 0, _height), x0 + (dx * tb), Math.Clamp(y0 + (dy * tb), 0, _height));
        }

        // Columns: what lies right of the bitmap affects only pixels right of it, so it is dropped; what lies left of it still
        // covers every pixel to its right, so it becomes a vertical edge on the left border with the same rows.
        if (x0 >= _width && x1 >= _width)
        {
            _reachesRight = true;
            return;
        }

        if (x0 >= 0 && x1 >= 0 && x0 <= _width && x1 <= _width)
        {
            AddClippedLine(x0, y0, x1, y1);
            return;
        }

        Span<double> cuts = stackalloc double[4];
        int n = 0;
        cuts[n++] = 0;
        if ((x0 < 0) != (x1 < 0))
        {
            cuts[n++] = (0 - x0) / (x1 - x0);
        }

        if ((x0 > _width) != (x1 > _width))
        {
            cuts[n++] = (_width - x0) / (x1 - x0);
        }

        cuts[n++] = 1;
        cuts[..n].Sort();
        for (int i = 0; i + 1 < n; i++)
        {
            double ta = cuts[i];
            double tb = cuts[i + 1];
            if (tb <= ta)
            {
                continue;
            }

            double xa = x0 + ((x1 - x0) * ta);
            double ya = y0 + ((y1 - y0) * ta);
            double xb = x0 + ((x1 - x0) * tb);
            double yb = y0 + ((y1 - y0) * tb);
            double middle = (xa + xb) / 2;
            if (middle < 0)
            {
                AddClippedLine(0, ya, 0, yb);
            }
            else if (middle < _width)
            {
                AddClippedLine(Math.Clamp(xa, 0, _width), ya, Math.Clamp(xb, 0, _width), yb);
            }
            else
            {
                _reachesRight = true;
            }
        }
    }

    /// <summary>
    /// Adds the device pixel under (x, y) as a unit square: the region a degenerate subpath encloses (ISO 32000-2 §8.5.3.3.1).
    /// </summary>
    public void AddPixel(double x, double y)
    {
        if (!(x >= 0 && x < _width && y >= 0 && y < _height))
        {
            return;
        }

        double left = Math.Floor(x);
        double top = Math.Floor(y);
        AddLine(left, top, left, top + 1);
        AddLine(left + 1, top + 1, left + 1, top);
    }

    /// <summary>
    /// Adds every device pixel the line from (x0, y0) to (x1, y1) passes through as wholly covered, whatever the winding there:
    /// what a subpath that encloses no area (a zero-width rectangle, a line closed back onto itself) paints under
    /// <see cref="CoverageRule.AnyArea"/>. Under the other rules it adds nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §10.7.4, NOTE 1 and the EXAMPLE: "a filling region is considered to intersect every pixel through which its
    /// boundary passes, even if the interior of the filling region is empty", so "a zero-width or zero-height rectangle paints a
    /// line 1 pixel wide". A point belongs to the pixel of its floor coordinates (the half-open pixel regions of the clause), and
    /// the line, like every shape, is half-open along its length: it includes its floor end and not its ceiling end, so a line
    /// ending exactly on a pixel boundary does not reach into the next pixel.
    /// </para>
    /// <para>
    /// A marked pixel is a cell whose area is not a number: every sum it enters stays so, and <see cref="Coverage"/> paints such a
    /// pixel whole under either fill rule. Its cover is zero, so the winding of the pixels to its right is untouched.
    /// </para>
    /// </remarks>
    public void AddTouchedLine(double x0, double y0, double x1, double y1)
    {
        if (Rule != CoverageRule.AnyArea || !double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(x1) || !double.IsFinite(y1))
        {
            return;
        }

        if (y1 < y0)
        {
            (x0, y0, x1, y1) = (x1, y1, x0, y0);
        }

        if (y0 == y1)
        {
            // Along a row: [min, max) in x, at least the pixel of its floor end.
            double left = Math.Min(x0, x1);
            MarkPixels((int)Math.Floor(Math.Clamp(y0, -1, _height)), left, Math.Max(left, Math.Max(x0, x1)), openRight: true);
            return;
        }

        double slope = (x1 - x0) / (y1 - y0);
        int first = Math.Max(0, (int)Math.Floor(Math.Max(y0, 0)));
        int last = Math.Min(_height - 1, (int)Math.Ceiling(Math.Min(y1, _height)) - 1);
        for (int row = first; row <= last; row++)
        {
            // The part of the line in this row runs from its floor side (included) to its ceiling side (not included).
            double xa = x0 + ((Math.Max(y0, row) - y0) * slope);
            double xb = x0 + ((Math.Min(y1, row + 1) - y0) * slope);
            if (xb >= xa)
            {
                MarkPixels(row, xa, xb, openRight: true);
            }
            else
            {
                MarkPixels(row, xb, xa, openRight: false);
            }
        }
    }

    /// <summary>
    /// Marks the pixels of <paramref name="row"/> that hold a point of <c>[left, right)</c> (<paramref name="openRight"/>) or
    /// <c>(left, right]</c>, and at least one pixel: the one of the closed end.
    /// </summary>
    private void MarkPixels(int row, double left, double right, bool openRight)
    {
        if ((uint)row >= (uint)_height || right < 0 || left >= _width)
        {
            return;
        }

        int from = (int)Math.Floor(Math.Max(left, 0));
        int to = openRight
            ? Math.Max(from, (int)Math.Ceiling(Math.Min(right, _width)) - 1)
            : (int)Math.Floor(Math.Min(right, _width));
        to = Math.Min(to, _width - 1);
        for (int column = from; column <= to; column++)
        {
            AddCell(column, row, 0, double.NaN);
        }
    }

    /// <summary>
    /// Composites <paramref name="color"/> over <paramref name="bitmap"/> through <paramref name="compositor"/> (constant alpha and
    /// blend mode, ISO 32000-2 §11.3) by the coverage of the shape within <see cref="Clip"/>, then starts a new shape.
    /// </summary>
    /// <param name="bitmap">The target; at least as large as the clip.</param>
    /// <param name="rule">How the winding value decides coverage.</param>
    /// <param name="color">The opaque colour as premultiplied BGRA in memory order.</param>
    /// <param name="compositor">The alpha and blend mode; the default is opaque Normal.</param>
    public void Fill(Bitmap bitmap, FillRule rule, uint color, Compositor compositor = default)
    {
        var sink = new ColorSink(bitmap.Pixels, bitmap.Stride, color, compositor);
        Paint(rule, ref sink);
    }

    /// <summary>
    /// Hands the coverage of the shape, cut by <see cref="Clip"/>, to <paramref name="sink"/> as runs of equal coverage above zero,
    /// then starts a new shape. Every paint (fills, strokes, images, shadings) goes through here or <see cref="Fill"/>, so the
    /// clipping path applies to all of them (ISO 32000-2 §8.5.4).
    /// </summary>
    /// <param name="rule">How the winding value decides coverage.</param>
    /// <param name="sink">What the paint does with each run.</param>
    /// <param name="keep">Whether the shape stays for another paint (an overprint preview paints an image or a shading twice).</param>
    public void Paint<TSink>(FillRule rule, ref TSink sink, bool keep = false)
        where TSink : ICoverageSink, allows ref struct
    {
        EndChain();
        RasterClip? clip = Clip;
        if (_count > 0 && clip?.IsEmpty != true)
        {
            Sweep(rule, ref sink, clip is { IsWholeBitmap: false } ? clip : null, zeros: false, Hook);
        }

        if (!keep)
        {
            Reset(_width, _height);
        }
    }

    /// <summary>
    /// Paints the shape as <see cref="Paint"/> does, from the cell <paramref name="next"/> on, a whole row at a time, until the last row
    /// or, after at least one row, until <see cref="System.Diagnostics.Stopwatch"/> reaches <paramref name="deadline"/> (issue 365 upstream: a
    /// long image paint in slices). The shape is kept either way; <see cref="Reset"/> once done.
    /// </summary>
    /// <param name="rule">The fill rule.</param>
    /// <param name="sink">The sink, which must paint as it did in the earlier calls.</param>
    /// <param name="next">The first cell to paint, 0 at first; on return, where to resume.</param>
    /// <param name="deadline">The timestamp to stop at.</param>
    /// <returns><see langword="true"/> when every row is painted.</returns>
    /// <remarks>Rows are independent (the winding accumulates within a row), so the pixels equal one <see cref="Paint"/>'s.</remarks>
    public bool PaintRows<TSink>(FillRule rule, ref TSink sink, ref int next, long deadline)
        where TSink : ICoverageSink, allows ref struct
    {
        EndChain();
        RasterClip? clip = Clip;
        if (_count == 0 || clip?.IsEmpty == true)
        {
            return true;
        }

        Sort();
        clip = clip is { IsWholeBitmap: false } ? clip : null;
        Span<long> keys = _keys.AsSpan(0, _count);
        Span<Cell> cells = _cells.AsSpan(0, _count);
        int index = next;
        int first = index;
        while (index < cells.Length)
        {
            if (index > first && System.Diagnostics.Stopwatch.GetTimestamp() >= deadline)
            {
                next = index;
                return false;
            }

            int row = (int)(keys[index] >> 32);
            double accumulated = 0;
            while (index < cells.Length && (int)(keys[index] >> 32) == row)
            {
                int x = (int)(uint)keys[index];
                double cover = 0;
                double area = 0;
                do
                {
                    cover += cells[index].Cover;
                    area += cells[index].Area;
                    index++;
                }
                while (index < cells.Length && keys[index] == keys[index - 1]);

                Emit(ref sink, clip, false, Hook, row, x, 1, Coverage(accumulated + cover - area, rule, Rule));
                accumulated += cover;
                int following = index < cells.Length && (int)(keys[index] >> 32) == row ? (int)(uint)keys[index] : _width;
                if (following > x + 1)
                {
                    Emit(ref sink, clip, false, Hook, row, x + 1, following - x - 1, Coverage(accumulated, rule, Rule));
                }
            }
        }

        next = index;
        return true;
    }

    /// <summary>
    /// Hands the raw coverage of the shape to <paramref name="sink"/>, not clipped: for every row with an edge, every pixel from the
    /// first edge to the right border, zeros included. The shape stays; <see cref="Reset"/> starts a new one.
    /// </summary>
    public void Sweep<TSink>(FillRule rule, ref TSink sink)
        where TSink : ICoverageSink, allows ref struct
    {
        EndChain();
        if (_count > 0)
        {
            Sweep(rule, ref sink, null, zeros: true, hook: null);
        }
    }

    /// <summary>
    /// Composites <paramref name="color"/> over <paramref name="bitmap"/> by runs of coverage computed earlier (a cached glyph mask),
    /// moved by <paramref name="left"/> and <paramref name="top"/>, within <see cref="Clip"/>, as <see cref="Fill"/> composites a shape.
    /// </summary>
    /// <param name="bitmap">The target; at least as large as the clip.</param>
    /// <param name="spans">The runs, relative to the mask.</param>
    /// <param name="left">The bitmap column of the mask's first column.</param>
    /// <param name="top">The bitmap row of the mask's first row.</param>
    /// <param name="color">The opaque colour as premultiplied BGRA in memory order.</param>
    /// <param name="compositor">The alpha and blend mode.</param>
    public void FillSpans(Bitmap bitmap, ReadOnlySpan<CoverageSpan> spans, int left, int top, uint color, Compositor compositor)
    {
        var sink = new ColorSink(bitmap.Pixels, bitmap.Stride, color, compositor);
        PaintSpans(spans, left, top, ref sink);
    }

    /// <summary>
    /// Hands runs of coverage computed earlier (a cached glyph mask), moved by <paramref name="left"/> and <paramref name="top"/> and
    /// cut to the bitmap, to <paramref name="sink"/> through <see cref="Clip"/> and <see cref="Hook"/>, exactly as <see cref="Paint"/>
    /// hands over the runs of its sweep. The shape being built is left as it is.
    /// </summary>
    /// <remarks>ISO 32000-2 §8.5.4 (the clip applies to every paint) and §10.7.4.</remarks>
    public void PaintSpans<TSink>(ReadOnlySpan<CoverageSpan> spans, int left, int top, ref TSink sink)
        where TSink : ICoverageSink, allows ref struct
    {
        RasterClip? clip = Clip;
        if (clip?.IsEmpty == true)
        {
            return;
        }

        clip = clip is { IsWholeBitmap: false } ? clip : null;
        GroupLayer? hook = Hook;
        foreach (CoverageSpan span in spans)
        {
            int row = span.Row + top;
            if ((uint)row >= (uint)_height)
            {
                continue;
            }

            int start = Math.Max(span.X + left, 0);
            int end = Math.Min(span.X + left + span.Count, _width);
            if (end > start)
            {
                Emit(ref sink, clip, zeros: false, hook, row, start, end - start, span.Coverage);
            }
        }
    }

    /// <summary>
    /// Returns the pixel rectangle outside which the shape covers nothing: from the first to the last row with an edge, and from the
    /// leftmost edge to the rightmost one, or to the right border when an edge lies beyond it. False when the shape has no edge.
    /// </summary>
    public bool TryGetBounds(out int left, out int top, out int right, out int bottom)
    {
        EndChain();
        if (_count == 0)
        {
            left = top = right = bottom = 0;
            return false;
        }

        Sort();
        if (_count == 0)
        {
            // Every edge was cancelled by another (ListCells keeps no pixel whose sums are zero): nothing is covered.
            left = top = right = bottom = 0;
            return false;
        }

        Span<long> keys = _keys.AsSpan(0, _count);
        top = (int)(keys[0] >> 32);
        bottom = (int)(keys[^1] >> 32) + 1;
        int min = int.MaxValue;
        int max = int.MinValue;
        foreach (long key in keys)
        {
            int x = (int)(uint)key;
            min = Math.Min(min, x);
            max = Math.Max(max, x);
        }

        left = min;
        right = _reachesRight ? _width : max + 1;
        return true;
    }

    /// <summary>Gets or sets the render's work budget, which counts each shape's cells (a stroke's pieces) once, as they are sorted.</summary>
    public RenderWork? Work { get; set; }

    /// <summary>Sorts the cells by row, then column.</summary>
    private void Sort()
    {
        if (_dense is not null)
        {
            ListCells();
        }

        if (!_sorted)
        {
            Work?.AddCells(_count);
        }

        Resolve();
        if (!_sorted)
        {
            _keys.AsSpan(0, _count).Sort(_cells.AsSpan(0, _count));
            _sorted = true;
        }
    }

    /// <summary>The sweep: turns the sorted cells into runs of constant coverage, clipped or not, with or without the zero runs.</summary>
    private void Sweep<TSink>(FillRule rule, ref TSink sink, RasterClip? clip, bool zeros, GroupLayer? hook)
        where TSink : ICoverageSink, allows ref struct
    {
        Sort();
        Span<long> keys = _keys.AsSpan(0, _count);
        Span<Cell> cells = _cells.AsSpan(0, _count);
        int index = 0;
        while (index < cells.Length)
        {
            int row = (int)(keys[index] >> 32);
            double accumulated = 0;
            while (index < cells.Length && (int)(keys[index] >> 32) == row)
            {
                int x = (int)(uint)keys[index];
                double cover = 0;
                double area = 0;
                do
                {
                    cover += cells[index].Cover;
                    area += cells[index].Area;
                    index++;
                }
                while (index < cells.Length && keys[index] == keys[index - 1]);

                Emit(ref sink, clip, zeros, hook, row, x, 1, Coverage(accumulated + cover - area, rule, Rule));
                accumulated += cover;
                int next = index < cells.Length && (int)(keys[index] >> 32) == row ? (int)(uint)keys[index] : _width;
                if (next > x + 1)
                {
                    Emit(ref sink, clip, zeros, hook, row, x + 1, next - x - 1, Coverage(accumulated, rule, Rule));
                }
            }
        }
    }

    private static void Emit<TSink>(ref TSink sink, RasterClip? clip, bool zeros, GroupLayer? hook, int row, int x, int count, int coverage)
        where TSink : ICoverageSink, allows ref struct
    {
        if (coverage <= 0 && !zeros)
        {
            return;
        }

        if (clip is not null)
        {
            clip.Apply(row, x, count, coverage, ref sink, hook);
        }
        else if (hook is not null)
        {
            hook.Span(row, x, count, coverage, ref sink);
        }
        else
        {
            sink.Span(row, x, count, coverage);
        }
    }

    /// <summary>Returns the pooled cell arrays.</summary>
    public void Dispose()
    {
        ArrayPool<long>.Shared.Return(_keys);
        ArrayPool<Cell>.Shared.Return(_cells);
        ArrayPool<Piece>.Shared.Return(_pieces);
        ArrayPool<int>.Shared.Return(_order);
        ArrayPool<int>.Shared.Return(_spareOrder);
        ArrayPool<uint>.Shared.Return(_radix);
        ArrayPool<uint>.Shared.Return(_spareRadix);
        ArrayPool<long>.Shared.Return(_sortedKeys);
        ArrayPool<double>.Shared.Return(_border);
        _keys = [];
        _cells = [];
        _pieces = [];
        _order = [];
        _spareOrder = [];
        _radix = [];
        _spareRadix = [];
        _sortedKeys = [];
        _border = [];
        _borderTop = int.MaxValue;
        _borderBottom = -1;
        ReleaseDense();
        _count = 0;
    }

    /// <summary>Turns a winding value integrated over a pixel into the 8-bit coverage the fill rule and the coverage rule give it.</summary>
    /// <remarks>
    /// A value that is not a number is a pixel <see cref="AddTouchedLine"/> marked: it stays so through either fill rule and is
    /// painted whole under <see cref="CoverageRule.AnyArea"/>, the only rule that marks pixels.
    /// </remarks>
    private static int Coverage(double winding, FillRule rule, CoverageRule coverage)
    {
        double value = Math.Abs(winding);
        if (rule == FillRule.EvenOdd)
        {
            value -= 2 * Math.Floor(value / 2);
            if (value > 1)
            {
                value = 2 - value;
            }
        }
        else if (value > 1)
        {
            value = 1;
        }

        return coverage switch
        {
            CoverageRule.AnyArea => value <= AreaResidue ? 0 : 255,
            CoverageRule.PixelCentre => value >= 0.5 ? 255 : 0,
            _ => (int)((value * 255) + 0.5),
        };
    }

    /// <summary>Adds an edge that lies inside <c>[0, width] × [0, height]</c>, one cell per pixel it crosses.</summary>
    private void AddClippedLine(double x0, double y0, double x1, double y1)
    {
        if (y0 == y1)
        {
            return;
        }


        double sign = y1 > y0 ? 1 : -1;
        double top = Math.Min(y0, y1);
        double bottom = Math.Max(y0, y1);
        double slope = (x1 - x0) / (y1 - y0);
        int first = Math.Max(0, (int)Math.Floor(top));
        int last = Math.Min(_height - 1, (int)Math.Ceiling(bottom) - 1);
        bool border = _union && x0 == 0 && x1 == 0;
        for (int row = first; row <= last; row++)
        {
            double ya = Math.Max(top, row);
            double yb = Math.Min(bottom, row + 1);
            if (yb <= ya)
            {
                continue;
            }

            if (border)
            {
                AddBorderPiece(row, ya, yb, sign);
                continue;
            }

            double xa = x0 + ((ya - y0) * slope);
            double xb = x0 + ((yb - y0) * slope);
            if (_union)
            {
                AddUnionRowPiece(row, Math.Clamp(xa, 0, _width), ya, Math.Clamp(xb, 0, _width), yb, sign);
                continue;
            }

            AddRowPiece(row, Math.Clamp(xa, 0, _width), Math.Clamp(xb, 0, _width), sign * (yb - ya));
        }
    }

    /// <summary>Adds a piece of an edge inside one row, spanning x from <paramref name="xa"/> to <paramref name="xb"/>, with signed height <paramref name="dy"/>.</summary>
    private void AddRowPiece(int row, double xa, double xb, double dy)
    {
        double left = Math.Min(xa, xb);
        double right = Math.Max(xa, xb);
        int column = (int)Math.Floor(left);
        int lastColumn = (int)Math.Ceiling(right) - 1;
        if (lastColumn <= column)
        {
            // Within one pixel column (or exactly on a pixel boundary).
            AddCell(column, row, dy, dy * (((left + right) / 2) - column));
            return;
        }

        double width = right - left;
        for (int x = column; x <= lastColumn; x++)
        {
            double u = Math.Max(left, x);
            double v = Math.Min(right, x + 1);
            if (v <= u)
            {
                continue;
            }

            double part = dy * ((v - u) / width);
            AddCell(x, row, part, part * (((u + v) / 2) - x));
        }
    }

    /// <summary>
    /// Adds the piece of an edge of a union shape inside one row, from (<paramref name="xa"/>, <paramref name="ya"/>) down to
    /// (<paramref name="xb"/>, <paramref name="yb"/>), with the edge's direction <paramref name="sign"/>: one piece per pixel column.
    /// </summary>
    private void AddUnionRowPiece(int row, double xa, double ya, double xb, double yb, double sign)
    {
        double left = Math.Min(xa, xb);
        double right = Math.Max(xa, xb);
        int column = (int)Math.Floor(left);
        int lastColumn = (int)Math.Ceiling(right) - 1;
        if (lastColumn <= column)
        {
            AddPiece(row, column, xa, ya, xb, yb, sign);
            return;
        }

        double slope = (yb - ya) / (xb - xa);
        for (int x = column; x <= lastColumn; x++)
        {
            double u = Math.Max(left, x);
            double v = Math.Min(right, x + 1);
            double yu = ya + ((u - xa) * slope);
            double yv = ya + ((v - xa) * slope);
            if (v > u && yu != yv)
            {
                AddPiece(row, x, u, yu, v, yv, sign);
            }
        }
    }

    /// <summary>Adds the piece of a union shape's edge inside one pixel, kept relative to the pixel and pointing the edge's way.</summary>
    private void AddPiece(int row, int column, double x0, double y0, double x1, double y1, double sign)
    {
        if (column >= _width)
        {
            _reachesRight = true;
            return;
        }

        if (_count == _keys.Length || _count == _cells.Length || _count == _pieces.Length)
        {
            Grow();
        }

        if ((y1 > y0) != (sign > 0))
        {
            (x0, y0, x1, y1) = (x1, y1, x0, y0);
        }

        _keys[_count] = ((long)row << 32) | (uint)column;
        _pieces[_count] = new Piece((float)(y0 - row), (float)(y1 - row), (float)(x0 - column), (float)((x1 - x0) / (y1 - y0)));
        _count++;
        PiecesKept++;
    }

    /// <summary>
    /// Adds the piece of a union shape's edge on the left border inside one row, from height <paramref name="ya"/> to
    /// <paramref name="yb"/> (above it) with the edge's direction <paramref name="sign"/>, to the row's sums: what it adds to each
    /// sample line's winding, exactly as its piece would cross the line.
    /// </summary>
    /// <remarks>
    /// Every such edge crosses every line it reaches at the left edge of the row's first pixel, where the walk along the line covers
    /// nothing before it (<see cref="Walk"/> adds no area at x = 0): the line's coverage depends on the sum of their heights only, not
    /// on their order or number. An outline far left of the bitmap (a stroke with a pen hundreds of pixels wide, issue 620 upstream) puts
    /// thousands of edges there, and as pieces each pixel of the first column would sort and walk them all on every line; summed,
    /// the row costs one placeholder piece, which keeps its first pixel in the shape, and the sums start its walk.
    /// </remarks>
    private void AddBorderPiece(int row, double ya, double yb, double sign)
    {
        int needed = _height * BorderStride;
        if (_border.Length < needed)
        {
            ArrayPool<double>.Shared.Return(_border);
            _border = ArrayPool<double>.Shared.Rent(needed);
            _border.AsSpan().Clear();
        }

        Span<double> sums = _border.AsSpan(row * BorderStride, BorderStride);
        if (sums[SampleLines] == 0)
        {
            sums[SampleLines] = 1;
            _borderTop = Math.Min(_borderTop, row);
            _borderBottom = Math.Max(_borderBottom, row);
            if (_count == _keys.Length || _count == _cells.Length || _count == _pieces.Length)
            {
                Grow();
            }

            // A piece of no height: it crosses no sample line, so the pixel resolves from the sums and its other pieces alone.
            _keys[_count] = (long)row << 32;
            _pieces[_count] = default;
            _count++;
            PiecesKept++;
        }

        // As the piece's Cross would: its heights kept relative to the row in single precision, its part in each sample line.
        double low = (float)(ya - row);
        double high = (float)(yb - row);
        for (int line = 0; line < SampleLines; line++)
        {
            double top = Math.Max(low, line * SampleHeight);
            double bottom = Math.Min(high, (line + 1) * SampleHeight);
            if (bottom > top)
            {
                sums[line] += sign > 0 ? bottom - top : top - bottom;
            }
        }
    }

    /// <summary>
    /// Turns the pieces of a union shape into cells, once. Along each sample line, in order of position, the winding clamped to the
    /// line's height is the line's coverage; every change of it adds to the cell of its pixel. The pieces are sorted by pixel, as the
    /// cells are, so the cells come out sorted.
    /// </summary>
    /// <remarks>
    /// Pieces in different pixels resolve the same in any order, and so do the pieces of one pixel unless two of them cross a sample
    /// line at exactly the same position as different crossings: then the order they are walked in can change the last bit of the
    /// sums. Larger shapes are sorted by a stable radix sort first, several times cheaper than a comparison sort; such a tie is walked
    /// in every order, and should any order end differently (or the tie be too large to try), the shape is resolved again from pieces
    /// sorted by <see cref="MemoryExtensions.Sort{TKey, TValue}(Span{TKey}, Span{TValue})"/>, the order every shape had before. The
    /// cells, and so the pixels, are bit for bit the same whichever sort ran.
    /// </remarks>
    private void Resolve()
    {
        if (!_union || _resolved)
        {
            return;
        }

        _resolved = true;
        if (_order.Length < _count)
        {
            ArrayPool<int>.Shared.Return(_order);
            _order = ArrayPool<int>.Shared.Rent(_count);
        }

        if (_count >= RadixThreshold && TryRadixSort())
        {
            int resolved = ResolvePieces(_sortedKeys.AsSpan(0, _count), _order.AsSpan(0, _count), exact: false);
            if (resolved >= 0)
            {
                (_keys, _sortedKeys) = (_sortedKeys, _keys);
                _count = resolved;
                _sorted = true;
                return;
            }
        }

        // The pieces are sorted through their indices: the sort compares keys only, so it puts them in the same order as sorting
        // the pieces themselves would, while moving a quarter of the bytes.
        Span<long> keys = _keys.AsSpan(0, _count);
        Span<int> order = _order.AsSpan(0, _count);
        for (int i = 0; i < order.Length; i++)
        {
            order[i] = i;
        }

        keys.Sort(order);
        _count = ResolvePieces(keys, order, exact: true);
        _sorted = true;
    }

    /// <summary>
    /// Sorts the pieces' indices into <c>_order</c> by pixel, and their keys into <c>_sortedKeys</c>, with a stable
    /// least-significant-digit radix sort over the pixel's row and column relative to the shape's bounds. False, leaving it to the
    /// comparison sort, when those need more than 32 bits.
    /// </summary>
    private bool TryRadixSort()
    {
        int count = _count;
        ReadOnlySpan<long> keys = _keys.AsSpan(0, count);
        long top = long.MaxValue;
        long bottom = long.MinValue;
        uint left = uint.MaxValue;
        uint right = 0;
        foreach (long key in keys)
        {
            long row = key >> 32;
            uint column = (uint)key;
            top = Math.Min(top, row);
            bottom = Math.Max(bottom, row);
            left = Math.Min(left, column);
            right = Math.Max(right, column);
        }

        int columnBits = 32 - BitOperations.LeadingZeroCount(right - left);
        int rowBits = 64 - BitOperations.LeadingZeroCount((ulong)(bottom - top));
        if (columnBits + rowBits > 32)
        {
            return false;
        }

        if (_radix.Length < count)
        {
            ArrayPool<uint>.Shared.Return(_radix);
            ArrayPool<uint>.Shared.Return(_spareRadix);
            ArrayPool<int>.Shared.Return(_spareOrder);
            _radix = ArrayPool<uint>.Shared.Rent(count);
            _spareRadix = ArrayPool<uint>.Shared.Rent(count);
            _spareOrder = ArrayPool<int>.Shared.Rent(count);
        }

        if (_sortedKeys.Length < count)
        {
            ArrayPool<long>.Shared.Return(_sortedKeys);
            _sortedKeys = ArrayPool<long>.Shared.Rent(count);
        }

        Span<uint> radix = _radix.AsSpan(0, count);
        Span<int> order = _order.AsSpan(0, count);
        for (int i = 0; i < count; i++)
        {
            long key = keys[i];
            radix[i] = ((uint)((key >> 32) - top) << columnBits) | ((uint)key - left);
            order[i] = i;
        }

        Span<uint> spareRadix = _spareRadix.AsSpan(0, count);
        Span<int> spareOrder = _spareOrder.AsSpan(0, count);
        Span<int> histogram = stackalloc int[RadixBuckets];
        for (int shift = 0; shift < columnBits + rowBits; shift += RadixBits)
        {
            histogram.Clear();
            foreach (uint value in radix)
            {
                histogram[(int)((value >> shift) & (RadixBuckets - 1))]++;
            }

            int sum = 0;
            for (int bucket = 0; bucket < RadixBuckets; bucket++)
            {
                (histogram[bucket], sum) = (sum, sum + histogram[bucket]);
            }

            for (int i = 0; i < count; i++)
            {
                uint value = radix[i];
                int target = histogram[(int)((value >> shift) & (RadixBuckets - 1))]++;
                spareRadix[target] = value;
                spareOrder[target] = order[i];
            }

            Span<uint> nextRadix = spareRadix;
            spareRadix = radix;
            radix = nextRadix;
            Span<int> nextOrder = spareOrder;
            spareOrder = order;
            order = nextOrder;
        }

        if (!order.Overlaps(_order))
        {
            order.CopyTo(_order);
        }

        Span<long> sorted = _sortedKeys.AsSpan(0, count);
        for (int i = 0; i < count; i++)
        {
            sorted[i] = keys[_order[i]];
        }

        return true;
    }

    /// <summary>
    /// Resolves the pieces in the order <paramref name="order"/> gives, whose keys <paramref name="keys"/> holds in that order, into
    /// cells: each pixel's key back into <paramref name="keys"/> and its cell into <c>_cells</c>, from the start. Returns the number
    /// of cells, or -1 when <paramref name="exact"/> is false and two crossings of a pixel tie, so that their order could change the
    /// sums (see <see cref="Resolve"/>).
    /// </summary>
    private int ResolvePieces(Span<long> keys, ReadOnlySpan<int> order, bool exact)
    {
        ReadOnlySpan<Piece> pieces = _pieces.AsSpan(0, _count);

        // Each sample line's winding and clamped coverage along the row so far. They live on the stack rather than in eight locals:
        // as locals, together with the walk's temporaries, they outnumber the 16 vector registers a processor without AVX-512 has,
        // and the spills made the resolve 1.4 to 1.8 times slower there.
        Span<double> winding = stackalloc double[SampleLines];
        Span<double> coverage = stackalloc double[SampleLines];
        int resolved = 0;
        long row = -1;
        int index = 0;
        double borderCover = 0;
        while (index < keys.Length)
        {
            long key = keys[index];
            if (key >> 32 != row)
            {
                row = key >> 32;
                winding.Clear();
                coverage.Clear();
                if (row >= _borderTop && row <= _borderBottom)
                {
                    // The edges on the left border come first along every line (see AddBorderPiece); the row's first pixel is its
                    // first column, where its placeholder piece lies.
                    ReadOnlySpan<double> sums = _border.AsSpan((int)row * BorderStride, SampleLines);
                    for (int line = 0; line < SampleLines; line++)
                    {
                        winding[line] = sums[line];
                        coverage[line] = Math.Min(Math.Abs(sums[line]), SampleHeight);
                        borderCover += coverage[line];
                    }
                }
            }

            int end = index + 1;
            while (end < keys.Length && keys[end] == key)
            {
                end++;
            }

            double cover = borderCover;
            double area = 0;
            borderCover = 0;
            if (end - index == 1)
            {
                // One edge in this pixel: only the lines it reaches, in order.
                Piece piece = pieces[order[index]];
                float low = Math.Min(piece.Y0, piece.Y1);
                float high = Math.Max(piece.Y0, piece.Y1);
                int first = Math.Max(0, (int)(low * SampleLines));
                int last = Math.Min(SampleLines - 1, (int)Math.Ceiling(high * SampleLines) - 1);
                if (first <= 0 && last >= 0)
                {
                    One(piece, low, high, 0, ref winding[0], ref coverage[0], ref cover, ref area);
                }

                if (first <= 1 && last >= 1)
                {
                    One(piece, low, high, 1, ref winding[1], ref coverage[1], ref cover, ref area);
                }

                if (first <= 2 && last >= 2)
                {
                    One(piece, low, high, 2, ref winding[2], ref coverage[2], ref cover, ref area);
                }

                if (last >= 3)
                {
                    One(piece, low, high, 3, ref winding[3], ref coverage[3], ref cover, ref area);
                }
            }
            else if (end - index == 2)
            {
                // Two edges, the most common case of several (both sides of a thin line).
                Piece a = pieces[order[index]];
                Piece b = pieces[order[index + 1]];
                bool tied = Two(a, b, 0, ref winding[0], ref coverage[0], ref cover, ref area);
                tied |= Two(a, b, 1, ref winding[1], ref coverage[1], ref cover, ref area);
                tied |= Two(a, b, 2, ref winding[2], ref coverage[2], ref cover, ref area);
                tied |= Two(a, b, 3, ref winding[3], ref coverage[3], ref cover, ref area);
                if (tied && !exact)
                {
                    return -1;
                }
            }
            else
            {
                // Several edges cross this pixel: walk each sample line's crossings in order of position.
                for (int line = 0; line < SampleLines; line++)
                {
                    int crossings = 0;
                    for (int i = index; i < end; i++)
                    {
                        if (pieces[order[i]].Cross(line, out double x, out double dy))
                        {
                            if (crossings == _crossingX.Length)
                            {
                                Array.Resize(ref _crossingX, crossings * 2);
                                Array.Resize(ref _crossingDy, crossings * 2);
                            }

                            _crossingX[crossings] = x;
                            _crossingDy[crossings] = dy;
                            crossings++;
                        }
                    }

                    SortCrossings(_crossingX.AsSpan(0, crossings), _crossingDy.AsSpan(0, crossings));
                    if (!WalkCrossings(_crossingX.AsSpan(0, crossings), _crossingDy.AsSpan(0, crossings), exact, ref winding[line], ref coverage[line], ref cover, ref area))
                    {
                        return -1;
                    }
                }
            }

            keys[resolved] = key;
            _cells[resolved] = new Cell { Cover = cover, Area = area };
            resolved++;
            index = end;
        }

        return resolved;
    }

    /// <summary>Walks sample line <paramref name="line"/> over the one edge of a pixel: <see cref="Piece.Cross"/>, then <see cref="Walk"/>.</summary>
    /// <param name="piece">The edge.</param>
    /// <param name="low">The lesser of its heights in the pixel.</param>
    /// <param name="high">The greater of its heights in the pixel.</param>
    /// <param name="line">The sample line.</param>
    /// <param name="winding">The line's winding so far along the row.</param>
    /// <param name="coverage">The line's clamped coverage so far along the row.</param>
    /// <param name="cover">The pixel's cover.</param>
    /// <param name="area">The pixel's area.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void One(Piece piece, float low, float high, int line, ref double winding, ref double coverage, ref double cover, ref double area)
    {
        double top = Math.Max(low, line * SampleHeight);
        double bottom = Math.Min(high, (line + 1) * SampleHeight);
        if (bottom <= top)
        {
            return;
        }

        double x = piece.X0 + (piece.Slope * (((top + bottom) / 2) - piece.Y0));
        double dy = piece.Y1 > piece.Y0 ? bottom - top : top - bottom;
        Walk(ref winding, ref coverage, x, dy, ref cover, ref area);
    }

    /// <summary>
    /// Walks sample line <paramref name="line"/> over the two edges of a pixel, the left crossing first. Returns whether they cross
    /// it at the same position (or at NaN) without being the same crossing, so that their order matters.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Two(Piece a, Piece b, int line, ref double winding, ref double coverage, ref double cover, ref double area)
    {
        bool crossesA = a.Cross(line, out double xa, out double dya);
        bool crossesB = b.Cross(line, out double xb, out double dyb);
        if (crossesA && crossesB)
        {
            (double startWinding, double startCoverage, double startCover, double startArea) = (winding, coverage, cover, area);

            // The order sorting the two crossings gives (a NaN first, then a swap only when strictly greater), so that the sums
            // come out bit for bit as they always have.
            if ((double.IsNaN(xb) && !double.IsNaN(xa)) || xa > xb)
            {
                Walk(ref winding, ref coverage, xb, dyb, ref cover, ref area);
                Walk(ref winding, ref coverage, xa, dya, ref cover, ref area);
            }
            else
            {
                Walk(ref winding, ref coverage, xa, dya, ref cover, ref area);
                Walk(ref winding, ref coverage, xb, dyb, ref cover, ref area);
            }

            if (xa < xb || xa > xb || Same(xa, dya, xb, dyb))
            {
                return false;
            }

            if (double.IsNaN(xa) || double.IsNaN(xb))
            {
                return true;
            }

            // At one position the walk went a, then b; the order matters only if b, then a, ends anywhere else.
            Walk(ref startWinding, ref startCoverage, xb, dyb, ref startCover, ref startArea);
            Walk(ref startWinding, ref startCoverage, xa, dya, ref startCover, ref startArea);
            return !(Same(startWinding, startCoverage, winding, coverage) && Same(startCover, startArea, cover, area));
        }

        if (crossesA)
        {
            Walk(ref winding, ref coverage, xa, dya, ref cover, ref area);
        }
        else if (crossesB)
        {
            Walk(ref winding, ref coverage, xb, dyb, ref cover, ref area);
        }

        return false;
    }

    /// <summary>Gets whether two crossings are the same bits, so that either order of them walks the same.</summary>
    private static bool Same(double x0, double dy0, double x1, double dy1) =>
        BitConverter.DoubleToInt64Bits(x0) == BitConverter.DoubleToInt64Bits(x1) &&
        BitConverter.DoubleToInt64Bits(dy0) == BitConverter.DoubleToInt64Bits(dy1);

    /// <summary>
    /// Walks a sample line over its crossings in order. Unless <paramref name="exact"/>, crossings at one position that are not the
    /// same bits may have arrived in another order than the comparison sort of <see cref="Resolve"/> would have given them: up to
    /// <see cref="MaxTiedRun"/> of them are walked in every order, which must all end the same; more of them, or a NaN, fail.
    /// </summary>
    /// <returns>False when the order of tied crossings could change the sums.</returns>
    private static bool WalkCrossings(ReadOnlySpan<double> x, ReadOnlySpan<double> dy, bool exact, ref double winding, ref double coverage, ref double cover, ref double area)
    {
        Span<int> permutation = stackalloc int[MaxTiedRun];
        Span<int> counters = stackalloc int[MaxTiedRun];
        int i = 0;
        while (i < x.Length)
        {
            int end = i + 1;
            bool same = true;
            if (!exact)
            {
                while (end < x.Length && !(x[i] < x[end] || x[i] > x[end]))
                {
                    same &= Same(x[i], dy[i], x[end], dy[end]);
                    end++;
                }
            }

            if (end - i == 1 || same)
            {
                for (; i < end; i++)
                {
                    Walk(ref winding, ref coverage, x[i], dy[i], ref cover, ref area);
                }

                continue;
            }

            int run = end - i;
            if (run > MaxTiedRun)
            {
                return false;
            }

            for (int k = i; k < end; k++)
            {
                if (double.IsNaN(x[k]))
                {
                    return false;
                }
            }

            (double startWinding, double startCoverage, double startCover, double startArea) = (winding, coverage, cover, area);
            for (int k = i; k < end; k++)
            {
                Walk(ref winding, ref coverage, x[k], dy[k], ref cover, ref area);
            }

            // Every other order of the run (Heap's algorithm) must end the same.
            for (int k = 0; k < run; k++)
            {
                permutation[k] = k;
                counters[k] = 0;
            }

            int level = 1;
            while (level < run)
            {
                if (counters[level] < level)
                {
                    int other = level % 2 == 0 ? 0 : counters[level];
                    (permutation[other], permutation[level]) = (permutation[level], permutation[other]);
                    (double w, double c, double v, double a) = (startWinding, startCoverage, startCover, startArea);
                    for (int k = 0; k < run; k++)
                    {
                        int at = i + permutation[k];
                        Walk(ref w, ref c, x[at], dy[at], ref v, ref a);
                    }

                    if (!(Same(w, c, winding, coverage) && Same(v, a, cover, area)))
                    {
                        return false;
                    }

                    counters[level]++;
                    level = 1;
                }
                else
                {
                    counters[level] = 0;
                    level++;
                }
            }

            i = end;
        }

        return true;
    }

    /// <summary>
    /// Sorts a sample line's crossings by position, carrying their heights. A few crossings are sorted in place exactly as
    /// <see cref="MemoryExtensions.Sort{TKey, TValue}(Span{TKey}, Span{TValue})"/> sorts up to 16 keys (a compare-and-swap network for
    /// two or three, an insertion sort beyond), without its call and NaN pass; equal positions keep the order that sort gives them, so
    /// the coverage sums stay bit for bit the same. More crossings, or a NaN among them, go to that sort itself.
    /// </summary>
    private static void SortCrossings(Span<double> x, Span<double> dy)
    {
        int n = x.Length;
        if (n <= 1)
        {
            return;
        }

        if (n > 16)
        {
            x.Sort(dy);
            return;
        }

        foreach (double value in x)
        {
            if (double.IsNaN(value))
            {
                x.Sort(dy);
                return;
            }
        }

        if (n == 2)
        {
            SwapIfGreater(x, dy, 0, 1);
            return;
        }

        if (n == 3)
        {
            SwapIfGreater(x, dy, 0, 1);
            SwapIfGreater(x, dy, 0, 2);
            SwapIfGreater(x, dy, 1, 2);
            return;
        }

        for (int i = 0; i < n - 1; i++)
        {
            double key = x[i + 1];
            double value = dy[i + 1];
            int j = i;
            while (j >= 0 && key < x[j])
            {
                x[j + 1] = x[j];
                dy[j + 1] = dy[j];
                j--;
            }

            x[j + 1] = key;
            dy[j + 1] = value;
        }
    }

    private static void SwapIfGreater(Span<double> x, Span<double> dy, int i, int j)
    {
        if (x[i] > x[j])
        {
            (x[i], x[j]) = (x[j], x[i]);
            (dy[i], dy[j]) = (dy[j], dy[i]);
        }
    }

    /// <summary>Steps along a sample line over a crossing: the winding changes, and so may the line's clamped coverage.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Walk(ref double winding, ref double coverage, double x, double dy, ref double cover, ref double area)
    {
        winding += dy;
        double next = Math.Min(Math.Abs(winding), SampleHeight);
        double change = next - coverage;
        cover += change;
        area += change * x;
        coverage = next;
    }

    private void AddCell(int x, int y, double cover, double area)
    {
        if (x >= _width)
        {
            _reachesRight = true;
            return;
        }

        if (_dense is { } dense)
        {
            ref Cell cell = ref dense[(y * _width) + x];
            cell.Cover += cover;
            cell.Area += area;
            _denseCount++;
            return;
        }

        if (x == _lastX && y == _lastY)
        {
            ref Cell last = ref _cells[_count - 1];
            last.Cover += cover;
            last.Area += area;
            return;
        }

        if (_count == _keys.Length || _count == _cells.Length)
        {
            if (_count >= DenseThreshold && !_union && (long)_width * _height <= _count)
            {
                SpreadCells();
                AddCell(x, y, cover, area);
                return;
            }

            Grow();
        }

        _keys[_count] = ((long)y << 32) | (uint)x;
        _cells[_count] = new Cell { Cover = cover, Area = area };
        _count++;
        PiecesKept++;
        _lastX = x;
        _lastY = y;
    }

    /// <summary>
    /// Sums the cells into one per pixel. A path of millions of long lines crosses each pixel thousands of times, and its cells would
    /// take gigabytes as a list; the sums take what the area takes, and are what the sweep would add up.
    /// </summary>
    private void SpreadCells()
    {
        Cell[] dense = WorkingArrays.Rent<Cell>(_width * _height);
        dense.AsSpan(0, _width * _height).Clear();
        for (int i = 0; i < _count; i++)
        {
            ref Cell cell = ref dense[((int)(_keys[i] >> 32) * _width) + (int)(uint)_keys[i]];
            cell.Cover += _cells[i].Cover;
            cell.Area += _cells[i].Area;
        }

        _dense = dense;
        _denseCount = _count;
    }

    /// <summary>Lists the pixels that have edges, in order, from the sums of <see cref="SpreadCells"/>: never more than the list held then.</summary>
    private void ListCells()
    {
        Work?.AddCells(_denseCount);
        ReadOnlySpan<Cell> dense = _dense.AsSpan(0, _width * _height);
        _count = 0;
        for (int i = 0; i < dense.Length; i++)
        {
            // Compared with zero, not tested for a value: a pixel AddTouchedLine marked is not a number.
            if (dense[i].Cover != 0 || dense[i].Area != 0)
            {
                _keys[_count] = ((long)(i / _width) << 32) | (uint)(i % _width);
                _cells[_count++] = dense[i];
            }
        }

        _sorted = true;
        ReleaseDense();
    }

    private void ReleaseDense()
    {
        if (_dense is { } dense)
        {
            _dense = null;
            WorkingArrays.Return(dense);
        }
    }

    /// <summary>
    /// Doubles the arrays the shape needs: keys and cells, and for a union shape its pieces too (its cells hold what they resolve
    /// into, at most one per piece).
    /// </summary>
    private void Grow()
    {
        int size = _count * 2;
        _keys = Grow(_keys, size, _count);
        _cells = Grow(_cells, size, _union ? 0 : _count);
        if (_union)
        {
            _pieces = Grow(_pieces, size, _count);
        }
    }

    private static T[] Grow<T>(T[] array, int size, int live)
    {
        if (array.Length >= size)
        {
            return array;
        }

        T[] grown = ArrayPool<T>.Shared.Rent(size);
        array.AsSpan(0, live).CopyTo(grown);
        ArrayPool<T>.Shared.Return(array);
        return grown;
    }

    /// <summary>Composites an opaque colour by the coverage of each run, through a compositor.</summary>
    private readonly ref struct ColorSink(Span<byte> pixels, int stride, uint color, Compositor compositor) : ICoverageSink
    {
        private readonly Span<byte> _pixels = pixels;

        public void Span(int row, int x, int count, int coverage) =>
            compositor.Fill(MemoryMarshal.Cast<byte, uint>(_pixels.Slice(row * stride, (x + count) * 4)), x, count, coverage, color);
    }

    /// <summary>What the edges crossing one pixel contribute: their signed heights and the parts of the pixel left of them, times height.</summary>
    private struct Cell
    {
        public double Cover;
        public double Area;
    }

    /// <summary>
    /// The piece of a union shape's edge inside one pixel, relative to the pixel: from height <see cref="Y0"/> to <see cref="Y1"/> the
    /// edge's way, starting at <see cref="X0"/> and moving <see cref="Slope"/> across per unit down.
    /// </summary>
    private readonly record struct Piece(float Y0, float Y1, float X0, float Slope)
    {
        /// <summary>Gets where the piece crosses sample line <paramref name="line"/> (the middle of its part there) and the signed height of that part.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Cross(int line, out double x, out double dy)
        {
            double top = Math.Max(Math.Min(Y0, Y1), line * SampleHeight);
            double bottom = Math.Min(Math.Max(Y0, Y1), (line + 1) * SampleHeight);
            if (bottom <= top)
            {
                x = dy = 0;
                return false;
            }

            x = X0 + (Slope * (((top + bottom) / 2) - Y0));
            dy = Y1 > Y0 ? bottom - top : top - bottom;
            return true;
        }
    }
}

/// <summary>How <see cref="ScanlineRasterizer"/> turns the area a shape covers in a pixel into the pixel's coverage.</summary>
/// <remarks>ISO 32000-2 §10.7.4; see <see cref="AntiAliasing"/>.</remarks>
internal enum CoverageRule
{
    /// <summary>The covered share of the pixel, anti-aliased.</summary>
    Exact,

    /// <summary>The whole pixel when the shape covers any of it: the scan-conversion rule for fills, strokes and clips.</summary>
    AnyArea,

    /// <summary>The whole pixel when the shape covers at least half of it (its centre, when one edge crosses it): the rule for images.</summary>
    PixelCentre,
}
