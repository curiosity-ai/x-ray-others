using System.Runtime.InteropServices;
using XRay.Pdf.Graphics;

namespace XRay.Pdf.Rendering;

/// <summary>
/// Drops the parts of a path that cannot touch a device rectangle (a tile, a bitmap, the bounds of the current clip) before a backend
/// fills, strokes or clips with it, so that a path spanning a whole page costs each tile only the pieces near it. Shared by every
/// backend: the software rasterizer compiles it in, and each platform backend links this file (no package grants another its
/// internals).
/// </summary>
/// <remarks>
/// <para>
/// Everything is decided in device pixels: the backend gives the transform from the path's user space to its device pixels and the
/// device rectangle that can show anything. A subpath is bounded by its points, control points included (a Bézier curve lies within
/// the convex hull of its points, ISO 32000-2 §8.5.2.2), mapped through the transform (an affine map keeps a point inside the image
/// of its bounds' corners), and widened by a reach: what the paint can add beyond its points.
/// </para>
/// <list type="bullet">
/// <item><description>
/// Fills (§8.5.3.3) and clips (§8.5.4): whole subpaths whose widened bounds miss the rectangle are dropped. Such a subpath, closed for
/// filling, winds around no point outside its bounds, so its winding contribution under the non-zero and the even-odd rule is zero
/// everywhere inside the rectangle; a degenerate subpath paints the pixel under its point (§8.5.3.3.1), which lies within the
/// margin. A clip whose every subpath is dropped is replaced by the bounding rectangle of its first subpath, which lies wholly
/// outside too, so the clip still becomes empty in every backend.
/// </description></item>
/// <item><description>
/// Strokes (§8.5.3.2): the reach is the pen's largest device radius (at least the half pixel of the thinnest line, plus the half
/// pixel stroke adjustment may add, §10.7.5), times the miter limit for miter joins (§8.4.3.5) or √2 for projecting square caps
/// (§8.4.3.3), plus <see cref="Margin"/>. Whole subpaths outside are dropped. In an open subpath of an undashed stroke without stroke
/// adjustment, every segment (line or curve) whose own widened bounds miss the rectangle is cut out, and the subpath is stroked as
/// the pieces between the cuts: each cut end lies outside by more than the reach, so the joins the cuts remove and the caps they add
/// lie outside the rectangle.
/// </description></item>
/// <item><description>
/// Left whole: dashed strokes, because the dash pattern's phase and the dash budget run along the path, so a cut would move every
/// later dash (only undashed strokes are culled; this is the choice, the phase is not carried across cuts); closed subpaths, whose
/// last segment joins the first (§8.4.3.4), are dropped only whole; and strokes with stroke adjustment or of the thinnest line, whose
/// snapping looks at neighboring segments (§10.7.5), are dropped only whole.
/// </description></item>
/// </list>
/// <para>
/// When nothing is dropped the path is returned as it came, without a copy; otherwise the surviving pieces are copied into buffers
/// this instance keeps and reuses, so a warm culler allocates nothing. The result is valid until the next call. A path of fewer than
/// <see cref="DefaultMinimumPoints"/> points is returned as it came without a look: the backend clips so few edges at least as
/// fast as the culler would bound them, so culling it would only add the culler's fixed cost to the most common paths. A bound that is not
/// a number (a point or transform that is not finite) culls nothing. One instance serves one backend on one thread.
/// </para>
/// </remarks>
internal sealed class PathCuller
{
    /// <summary>
    /// The pixels a paint may reach beyond its exact outline: a pixel of anti-aliasing (a native backend's edge filter or
    /// supersampling) and a pixel for snapping and rounding, as the display list's region replay widens a tile by.
    /// </summary>
    public const double Margin = 2;

    /// <summary>The default of <see cref="MinimumPoints"/>: below it, culling costs more than the edges it saves.</summary>
    public const int DefaultMinimumPoints = 32;

    private const double Sqrt2 = 1.4142135623730951;

    // Empty until the first call that drops something: a backend that never culls (most pages) allocates no buffer.
    private PathVerb[] _verbs = [];
    private PathPoint[] _points = [];
    private int _verbCount;
    private int _pointCount;
    private bool _copying;

    private Matrix _toDevice;
    private double _left;
    private double _top;
    private double _right;
    private double _bottom;
    private double _reach;

    /// <summary>
    /// Gets or sets a value indicating whether the culler drops anything; when false every call returns its path as it came. On by
    /// default; off only to measure what culling saves or to compare its output with the unculled render.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Gets or sets the fewest points a path must have to be culled; smaller paths are returned as they came.</summary>
    /// <remarks><see cref="DefaultMinimumPoints"/> by default; 0 in tests that cull small paths on purpose.</remarks>
    public int MinimumPoints { get; set; } = DefaultMinimumPoints;

    /// <summary>Gets how many subpaths the last call dropped whole.</summary>
    public int CulledSubpaths { get; private set; }

    /// <summary>Gets how many segments the last call cut out of open subpaths it kept.</summary>
    public int CulledSegments { get; private set; }

    /// <summary>Returns the device radius a stroke's outline reaches beyond its path, joins and caps included, plus <see cref="Margin"/>; infinity or NaN when unbounded.</summary>
    /// <param name="style">The line parameters (§8.4.3).</param>
    /// <param name="toDevice">The transform from the stroke's user space to device pixels.</param>
    public static double StrokeReach(in StrokeStyle style, in Matrix toDevice)
    {
        double width = style.LineWidth;
        double radius = width > 0 ? width / 2 * MaxScale(toDevice) : 0;

        // The thinnest line is one pixel wide; stroke adjustment rounds the width up by at most half a pixel (§10.7.5).
        radius = Math.Max(radius, 0.5) + 0.5;
        double factor = 1;
        if (style.LineJoin == LineJoin.Miter)
        {
            factor = Math.Max(factor, style.MiterLimit);
        }

        if (style.LineCap == LineCap.ProjectingSquare)
        {
            factor = Math.Max(factor, Sqrt2);
        }

        return (radius * factor) + Margin;
    }

    /// <summary>Returns <paramref name="path"/> without the subpaths whose fill cannot touch the rectangle (see the remarks); empty when none can.</summary>
    /// <param name="path">The path in user space.</param>
    /// <param name="toDevice">The transform from user space to device pixels.</param>
    /// <param name="left">The left edge of the device rectangle that can show anything.</param>
    /// <param name="top">Its top edge.</param>
    /// <param name="right">Its right edge.</param>
    /// <param name="bottom">Its bottom edge.</param>
    public PathView Fill(PathView path, scoped in Matrix toDevice, double left, double top, double right, double bottom) =>
        Cull(path, toDevice, left, top, right, bottom, Margin, cut: false, clip: false);

    /// <summary>
    /// Returns <paramref name="path"/> without the subpaths that cannot touch the rectangle, for a clip: when none can, a rectangle
    /// that lies wholly outside it instead, so the clip still becomes empty.
    /// </summary>
    /// <param name="path">The path in user space.</param>
    /// <param name="toDevice">The transform from user space to device pixels.</param>
    /// <param name="left">The left edge of the device rectangle that can show anything.</param>
    /// <param name="top">Its top edge.</param>
    /// <param name="right">Its right edge.</param>
    /// <param name="bottom">Its bottom edge.</param>
    public PathView Clip(PathView path, scoped in Matrix toDevice, double left, double top, double right, double bottom) =>
        Cull(path, toDevice, left, top, right, bottom, Margin, cut: false, clip: true);

    /// <summary>Returns the pieces of <paramref name="path"/> whose stroke can touch the rectangle (see the remarks); empty when none can.</summary>
    /// <param name="path">The path in user space.</param>
    /// <param name="style">The line parameters (§8.4.3).</param>
    /// <param name="toDevice">The transform from user space to device pixels.</param>
    /// <param name="left">The left edge of the device rectangle that can show anything.</param>
    /// <param name="top">Its top edge.</param>
    /// <param name="right">Its right edge.</param>
    /// <param name="bottom">Its bottom edge.</param>
    public PathView Stroke(PathView path, scoped in StrokeStyle style, scoped in Matrix toDevice, double left, double top, double right, double bottom)
    {
        CulledSubpaths = 0;
        CulledSegments = 0;
        if (!Enabled || path.Points.Length < MinimumPoints || !style.DashArray.IsEmpty)
        {
            return path;
        }

        double reach = StrokeReach(style, toDevice);
        if (!double.IsFinite(reach))
        {
            return path;
        }

        bool snapping = style.StrokeAdjustment || !(style.LineWidth > 0);
        return Cull(path, toDevice, left, top, right, bottom, reach, cut: !snapping, clip: false);
    }

    /// <summary>
    /// Whether the fill of a glyph's outline lies wholly outside the rectangle, so a backend can skip the glyph without changing a pixel
    /// of it: the bounds of the outline's points (a curve stays within its control points, §8.5.2.2) mapped through
    /// <paramref name="glyphToDevice"/>, widened by <see cref="Margin"/>, miss the rectangle. A glyph run crosses many tiles, and most of
    /// its glyphs miss each one. False when culling is off (<see cref="Enabled"/>), and for an empty outline or anything that is not a
    /// number. Allocates nothing.
    /// </summary>
    /// <remarks>ISO 32000-2 §9.2.4 (glyph outlines are filled), §9.3.6 (text rendering modes that fill).</remarks>
    /// <param name="outline">The glyph's outline in glyph space.</param>
    /// <param name="glyphToDevice">The transform from glyph space to device pixels.</param>
    /// <param name="left">The left edge of the device rectangle that can show anything.</param>
    /// <param name="top">Its top edge.</param>
    /// <param name="right">Its right edge.</param>
    /// <param name="bottom">Its bottom edge.</param>
    public bool MissesGlyph(PathView outline, scoped in Matrix glyphToDevice, double left, double top, double right, double bottom)
    {
        ReadOnlySpan<PathPoint> points = outline.Points;
        if (!Enabled || points.IsEmpty)
        {
            return false;
        }

        Bounds(points, out double minX, out double minY, out double maxX, out double maxY);
        PathPoint a = glyphToDevice.Transform(minX, minY);
        PathPoint b = glyphToDevice.Transform(maxX, minY);
        PathPoint c = glyphToDevice.Transform(maxX, maxY);
        PathPoint d = glyphToDevice.Transform(minX, maxY);

        // NaN compares false everywhere, so an outline that cannot be bounded is drawn.
        return Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X)) + Margin < left
            || Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)) - Margin > right
            || Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)) + Margin < top
            || Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)) - Margin > bottom;
    }

    /// <summary>Returns the largest factor by which the linear part of <paramref name="m"/> stretches a vector.</summary>
    private static double MaxScale(in Matrix m)
    {
        double sum = (m.A * m.A) + (m.B * m.B) + (m.C * m.C) + (m.D * m.D);
        double determinant = (m.A * m.D) - (m.B * m.C);
        double root = Math.Sqrt(Math.Max(0, (sum * sum) - (4 * determinant * determinant)));
        return Math.Sqrt((sum + root) / 2);
    }

    private static int PointCount(PathVerb verb) => verb switch
    {
        PathVerb.MoveTo or PathVerb.LineTo => 1,
        PathVerb.QuadTo => 2,
        PathVerb.CubicTo => 3,
        _ => 0,
    };

    private PathView Cull(PathView path, scoped in Matrix toDevice, double left, double top, double right, double bottom, double reach, bool cut, bool clip)
    {
        CulledSubpaths = 0;
        CulledSegments = 0;
        if (!Enabled || path.Points.Length < MinimumPoints)
        {
            return path;
        }

        ReadOnlySpan<PathVerb> verbs = path.Verbs;
        ReadOnlySpan<PathPoint> points = path.Points;
        _toDevice = toDevice;
        (_left, _top, _right, _bottom, _reach) = (left, top, right, bottom, reach);
        _copying = false;
        _verbCount = 0;
        _pointCount = 0;

        // Every subpath begins with a moveto (PathView); anything before the first is kept as it is.
        int v = 0;
        int p = 0;
        while (v < verbs.Length && verbs[v] != PathVerb.MoveTo)
        {
            p += PointCount(verbs[v++]);
        }

        int firstMove = v;
        while (v < verbs.Length)
        {
            int v0 = v;
            int p0 = p;
            p++;
            v++;

            // The subpath runs to the next moveto; one of lines only (the common case) takes a point per verb. Both searches are
            // vectorized, which keeps this walk over every verb of a page-spanning path cheap.
            ReadOnlySpan<int> codes = MemoryMarshal.Cast<PathVerb, int>(verbs[v..]);
            int length = codes.IndexOf((int)PathVerb.MoveTo);
            length = length < 0 ? codes.Length : length;
            bool closed = false;
            if (codes[..length].IndexOfAnyExcept((int)PathVerb.LineTo) < 0)
            {
                p += length;
                v += length;
            }
            else
            {
                for (int end = v + length; v < end; v++)
                {
                    PathVerb verb = verbs[v];
                    closed |= verb == PathVerb.Close;
                    p += PointCount(verb);
                }
            }

            Bounds(points[p0..p], out double minX, out double minY, out double maxX, out double maxY);
            DeviceBox(minX, minY, maxX, maxY, out double l, out double t, out double r, out double b);
            if (Misses(l, t, r, b))
            {
                // Its outline cannot reach the rectangle: dropped whole.
                Begin(verbs, points, v0, p0);
                CulledSubpaths++;
                continue;
            }

            if (!cut || closed || v - v0 < 3 || Within(l, t, r, b))
            {
                Keep(verbs, points, v0, v, p0, p);
                continue;
            }

            CutSubpath(verbs, points, v0, v, p0, p);
        }

        if (!_copying)
        {
            return path;
        }

        if (clip && _verbCount == 0 && firstMove < verbs.Length)
        {
            // Every subpath was outside: the first one's bounding rectangle, outside too, keeps the clip empty.
            Bounds(verbs, points, firstMove, out double minX, out double minY, out double maxX, out double maxY);
            Grow(5, 4);
            _verbs[0] = PathVerb.MoveTo;
            _verbs[1] = PathVerb.LineTo;
            _verbs[2] = PathVerb.LineTo;
            _verbs[3] = PathVerb.LineTo;
            _verbs[4] = PathVerb.Close;
            _points[0] = new PathPoint(minX, minY);
            _points[1] = new PathPoint(maxX, minY);
            _points[2] = new PathPoint(maxX, maxY);
            _points[3] = new PathPoint(minX, maxY);
            (_verbCount, _pointCount) = (5, 4);
        }

        return new PathView(_verbs.AsSpan(0, _verbCount), _points.AsSpan(0, _pointCount));
    }

    /// <summary>Cuts the segments whose stroke cannot reach the rectangle out of the open subpath at verbs [v0, v1) and points [p0, p1).</summary>
    private void CutSubpath(ReadOnlySpan<PathVerb> verbs, ReadOnlySpan<PathPoint> points, int v0, int v1, int p0, int p1)
    {
        // Nothing is copied until the first cut, so a subpath that keeps every segment costs one pass and no copy.
        PathPoint previous = _toDevice.Transform(points[p0]);
        int q = p0 + 1;
        bool cutting = false;
        bool inPiece = false;
        int pieceVerb = 0;
        int piecePoint = 0;
        for (int v = v0 + 1; v < v1; v++)
        {
            PathVerb verb = verbs[v];
            int n = PointCount(verb);
            ReadOnlySpan<PathPoint> segment = points.Slice(q, n);
            if (SegmentMisses(previous, segment, out previous))
            {
                CulledSegments++;
                if (!cutting)
                {
                    // The first cut: the moveto and the segments before it are the first piece, which ends where the cut starts,
                    // outside, so its end cap cannot show.
                    cutting = true;
                    Begin(verbs, points, v0, p0);
                    if (v > v0 + 1)
                    {
                        Keep(verbs, points, v0, v, p0, q);
                    }
                }
                else if (inPiece)
                {
                    EndPiece(pieceVerb, piecePoint);
                }

                inPiece = false;
            }
            else if (cutting)
            {
                if (!inPiece)
                {
                    // A new piece starts where the cut ends, outside too: its start cap cannot show.
                    pieceVerb = _verbCount;
                    piecePoint = _pointCount;
                    Append(PathVerb.MoveTo, points.Slice(q - 1, 1));
                    inPiece = true;
                }

                Append(verb, segment);
            }

            q += n;
        }

        if (!cutting)
        {
            Keep(verbs, points, v0, v1, p0, p1);
        }
        else if (inPiece)
        {
            EndPiece(pieceVerb, piecePoint);
        }
    }

    /// <summary>Drops a piece that got no segment (a lone moveto).</summary>
    private void EndPiece(int pieceVerb, int piecePoint)
    {
        if (_verbCount == pieceVerb + 1)
        {
            (_verbCount, _pointCount) = (pieceVerb, piecePoint);
        }
    }

    /// <summary>
    /// Whether the stroke of the segment from <paramref name="from"/> (in device pixels) through <paramref name="segment"/> (in user
    /// space) misses the rectangle; gives its end point in device pixels.
    /// </summary>
    private bool SegmentMisses(PathPoint from, ReadOnlySpan<PathPoint> segment, out PathPoint end)
    {
        double minX = from.X, maxX = minX, minY = from.Y, maxY = minY;
        end = from;
        foreach (PathPoint point in segment)
        {
            end = _toDevice.Transform(point);
            minX = Math.Min(minX, end.X);
            maxX = Math.Max(maxX, end.X);
            minY = Math.Min(minY, end.Y);
            maxY = Math.Max(maxY, end.Y);
        }

        return Misses(minX, minY, maxX, maxY);
    }

    /// <summary>Maps the user space box to the device and bounds the image of its corners.</summary>
    private void DeviceBox(double minX, double minY, double maxX, double maxY, out double left, out double top, out double right, out double bottom)
    {
        PathPoint a = _toDevice.Transform(minX, minY);
        PathPoint b = _toDevice.Transform(maxX, minY);
        PathPoint c = _toDevice.Transform(minX, maxY);
        PathPoint d = _toDevice.Transform(maxX, maxY);
        left = Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X));
        right = Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X));
        top = Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y));
        bottom = Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y));
    }

    /// <summary>Whether the device box widened by the reach lies wholly outside the rectangle; false for anything that is not a number.</summary>
    private bool Misses(double left, double top, double right, double bottom) =>
        right + _reach < _left || left - _reach > _right || bottom + _reach < _top || top - _reach > _bottom;

    /// <summary>Whether the device box widened by the reach lies wholly inside the rectangle, so that no segment of it can miss.</summary>
    private bool Within(double left, double top, double right, double bottom) =>
        left - _reach >= _left && right + _reach <= _right && top - _reach >= _top && bottom + _reach <= _bottom;

    private static void Bounds(ReadOnlySpan<PathVerb> verbs, ReadOnlySpan<PathPoint> points, int moveTo, out double minX, out double minY, out double maxX, out double maxY)
    {
        int p = 0;
        for (int v = 0; v < moveTo; v++)
        {
            p += PointCount(verbs[v]);
        }

        int end = p + 1;
        for (int v = moveTo + 1; v < verbs.Length && verbs[v] != PathVerb.MoveTo; v++)
        {
            end += PointCount(verbs[v]);
        }

        Bounds(points[p..end], out minX, out minY, out maxX, out maxY);
    }

    /// <summary>Bounds <paramref name="points"/> (at least one); a coordinate that is not a number makes its bounds not a number.</summary>
    private static void Bounds(ReadOnlySpan<PathPoint> points, out double minX, out double minY, out double maxX, out double maxY)
    {
        (minX, minY) = (points[0].X, points[0].Y);
        (maxX, maxY) = (minX, minY);
        foreach (PathPoint point in points)
        {
            minX = Math.Min(minX, point.X);
            maxX = Math.Max(maxX, point.X);
            minY = Math.Min(minY, point.Y);
            maxY = Math.Max(maxY, point.Y);
        }
    }

    /// <summary>Starts copying at the first change: everything before verb <paramref name="v"/> and point <paramref name="p"/> is kept as it came.</summary>
    private void Begin(ReadOnlySpan<PathVerb> verbs, ReadOnlySpan<PathPoint> points, int v, int p)
    {
        if (_copying)
        {
            return;
        }

        _copying = true;
        Grow(v, p);
        verbs[..v].CopyTo(_verbs);
        points[..p].CopyTo(_points);
        (_verbCount, _pointCount) = (v, p);
    }

    /// <summary>Keeps the verbs [v0, v1) and points [p0, p1) as they came.</summary>
    private void Keep(ReadOnlySpan<PathVerb> verbs, ReadOnlySpan<PathPoint> points, int v0, int v1, int p0, int p1)
    {
        if (!_copying)
        {
            return;
        }

        Grow(_verbCount + (v1 - v0), _pointCount + (p1 - p0));
        verbs[v0..v1].CopyTo(_verbs.AsSpan(_verbCount));
        points[p0..p1].CopyTo(_points.AsSpan(_pointCount));
        _verbCount += v1 - v0;
        _pointCount += p1 - p0;
    }

    private void Append(PathVerb verb, ReadOnlySpan<PathPoint> points)
    {
        Grow(_verbCount + 1, _pointCount + points.Length);
        _verbs[_verbCount++] = verb;
        points.CopyTo(_points.AsSpan(_pointCount));
        _pointCount += points.Length;
    }

    private void Grow(int verbs, int points)
    {
        if (verbs > _verbs.Length)
        {
            Array.Resize(ref _verbs, Math.Max(Math.Max(verbs, 64), _verbs.Length * 2));
        }

        if (points > _points.Length)
        {
            Array.Resize(ref _points, Math.Max(Math.Max(points, 128), _points.Length * 2));
        }
    }
}
