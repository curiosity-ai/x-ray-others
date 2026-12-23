using XRay.Pdf.Graphics;
using XRay.Pdf.Numerics;

namespace XRay.Pdf.Rendering;

/// <summary>
/// Turns a stroked path into outline polygons and feeds them to a <see cref="ScanlineRasterizer"/>, which fills them with the
/// non-zero winding rule: the software rasterizer's stroker.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §8.5.3.2 with the line parameters of §8.4.3. Each subpath is flattened in user space (as finely as its device image
/// needs, §10.7.2), cut into dashes by user space lengths (§8.4.3.6) and outlined in "pen space": user space, where the pen is a
/// circle of half the line width, so the transform maps it to the ellipse a non-uniform CTM implies (§8.4.3.2). The outline of an
/// open polyline is its left offset forward, the end cap, its right offset backward and the start cap; a closed one is its two
/// offsets as two loops. Outer corners get the line join (§8.4.3.4; a miter beyond the limit becomes a bevel, §8.4.3.5), corners
/// between the flattened pieces of one curve a round join; inner corners meet at the offsets' intersection or turn through the
/// vertex. Every outline piece has the same orientation, so where parts of one stroke overlap the winding number only grows and the
/// non-zero rule paints the union once (§8.5.3.1); the pieces go into one <see cref="ScanlineRasterizer.Union"/> shape, so their
/// anti-aliased edges are not added up where they overlap either.
/// </para>
/// <para>
/// A width of 0, or a width under half a pixel with stroke adjustment on (§10.7.5), strokes with a one-pixel round pen in device
/// space instead. Stroke adjustment rounds the device width to whole pixels and, like the thinnest line, moves the vertices of
/// horizontal and vertical device segments so that the line's edges fall on pixel boundaries (§10.7.5: no more than half a pixel off).
/// </para>
/// <para>
/// Degenerate subpaths paint a dot only with round caps; a lone moveto paints nothing; zero-length dashes paint their caps oriented
/// along the path (§8.5.3.2). Dashes of a closed subpath that start and end "on" are joined across its start (§8.4.3.4). A stroke
/// dispenses at most 2^20 dashes; past that the rest of it is solid.
/// </para>
/// <para>
/// Hot path (CLAUDE.md): working arrays grow by doubling and are kept, so a warm stroker allocates nothing per subpath, segment, dash
/// or join.
/// </para>
/// <para>ISO 32000-2 §10.7.4.</para>
/// </remarks>
internal sealed class Stroker
{
    /// <summary>The largest flattening error, in device pixels.</summary>
    private const double Tolerance = 0.1;

    /// <summary>The most line segments one curve or arc is flattened into.</summary>
    private const int MaxSegments = 1000;

    /// <summary>The fewest segments of an arc that is checked against the bitmap before it is flattened.</summary>
    private const int CulledArcSegments = 8;

    /// <summary>How many times a curve much larger than the bitmap is halved to find the pieces near it.</summary>
    private const int MaxSplits = 24;

    /// <summary>Device coordinates are kept within ±2^40 pixels, as the fill path keeps them.</summary>
    private const double CoordinateLimit = 1099511627776.0;

    /// <summary>User coordinates are kept within ±10^100 so that differences of two stay finite.</summary>
    private const double UserLimit = 1e100;

    /// <summary>The most dash boundaries one stroke dispenses before drawing the rest solid.</summary>
    private const int MaxDashes = 1 << 20;




    private readonly ScanlineRasterizer _scan;

    // The subpath being collected: its points in user space and in pen space, and whether each lies inside a flattened curve.
    private Vec[] _user = new Vec[64];
    private Vec[] _pen = new Vec[64];
    private bool[] _smooth = new bool[64];
    private byte[] _snap = new byte[64];
    private int _count;

    // The dash being collected and, for a closed subpath that starts on a dash, that first dash, kept to join the last one.
    private Vec[] _piece = new Vec[64];
    private bool[] _pieceSmooth = new bool[64];
    private int _pieceCount;
    private Vec[] _head = new Vec[64];
    private bool[] _headSmooth = new bool[64];
    private int _headCount;

    private double[] _dash = new double[8];
    private int _dashLength;
    private double _dashPeriod;
    private double _dashPhase;
    private int _dashBudget;

    private Matrix _userToDevice;
    private Matrix _deviceToUser;
    private Matrix _userToPen;
    private Matrix _penToDevice;
    private double _arcScale;
    private double _arcStep;
    private double _arcStepCosine;
    private double _culledArcCosine;
    private double _radius;
    private LineCap _cap;
    private LineJoin _join;
    private double _miterLimitSquared;
    private bool _snapping;
    private double _snapOffset;
    private bool _cullCurves;
    private double _curveReach;

    // The scan converter's area in pen space (its corners in order), whether a subpath's stroke may cover it, and whether one has.
    private Vec _area0;
    private Vec _area1;
    private Vec _area2;
    private Vec _area3;
    private bool _areaCoverable;
    private bool _areaFlipped;
    private bool _covered;

    // The scan converter's area in pen space as a circle, how far an outline reaches from its path there, and whether runs of a
    // flattened curve's points that cannot reach the area are drawn as their chords (CullRuns).
    private Vec _areaCenter;
    private double _areaRadius;
    private double _runReach;
    private bool _cullRuns;

    // The outline polygon being emitted, in device pixels.
    private bool _hasPoint;
    private Vec _first;
    private Vec _last;

    public Stroker(ScanlineRasterizer scan) => _scan = scan;

    /// <summary>
    /// Gets or sets the render's work budget: every curve and round join or cap adds the points it is flattened into,
    /// and once the budget is spent each is flattened into at most <see cref="RenderWork.DegradedSegments"/>.
    /// </summary>
    public RenderWork? Work { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether a subpath whose stroke covers the whole scan converter's area is drawn as that area
    /// (<see cref="CoversArea"/>); on by default, off only to compare with the outlined stroke.
    /// </summary>
    public bool CoversAreas { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether a run of a flattened curve's points whose outline cannot reach the scan converter's
    /// area is drawn as its chord (<see cref="CullRuns"/>); on by default, off only to compare with the full outline.
    /// </summary>
    public bool CullsRuns { get; set; } = true;

    /// <summary>Adds the outline of <paramref name="path"/> stroked with <paramref name="style"/> to the scan converter.</summary>
    /// <param name="path">The path in user space.</param>
    /// <param name="style">The line parameters, in user space.</param>
    /// <param name="userToDevice">The transform from user space to device pixels.</param>
    public void Stroke(PathView path, in StrokeStyle style, in Matrix userToDevice)
    {
        // A stroke paints one shape (§8.5.3.1): where its pieces overlap, their anti-aliased edges count once.
        _scan.Union = true;
        Configure(style, userToDevice);
        ReadOnlySpan<PathVerb> verbs = path.Verbs;
        ReadOnlySpan<PathPoint> points = path.Points;
        _hasPoint = false;
        bool open = false;
        bool hasSegments = false;
        bool degenerate = true;
        PathPoint first = default;
        int p = 0;
        foreach (PathVerb verb in verbs)
        {
            switch (verb)
            {
                case PathVerb.MoveTo:
                    if (open)
                    {
                        Finish(closed: false, hasSegments, degenerate);
                    }

                    if (_covered)
                    {
                        // The stroke already paints every pixel of the area; the rest of the path can add nothing (§8.5.3.1).
                        return;
                    }

                    first = points[p];
                    _count = 0;
                    Add(User(points[p++]), smooth: false);
                    (open, hasSegments, degenerate) = (true, false, true);
                    break;
                case PathVerb.LineTo or PathVerb.QuadTo or PathVerb.CubicTo when !open:
                    // Every subpath starts with a moveto (PathView); a segment without one has nothing to start from.
                    p += verb == PathVerb.LineTo ? 1 : verb == PathVerb.QuadTo ? 2 : 3;
                    break;
                case PathVerb.LineTo:
                    degenerate &= points[p] == first;
                    hasSegments = true;
                    Add(User(points[p++]), smooth: false);
                    break;
                case PathVerb.QuadTo:
                    degenerate &= points[p] == first && points[p + 1] == first;
                    hasSegments = true;
                    Quad(User(points[p]), User(points[p + 1]));
                    p += 2;
                    break;
                case PathVerb.CubicTo:
                    degenerate &= points[p] == first && points[p + 1] == first && points[p + 2] == first;
                    hasSegments = true;
                    Cubic(User(points[p]), User(points[p + 1]), User(points[p + 2]));
                    p += 3;
                    break;
                case PathVerb.Close:
                    if (open)
                    {
                        Finish(closed: true, hasSegments: true, degenerate);
                        open = false;
                    }

                    break;
            }
        }

        if (open)
        {
            Finish(closed: false, hasSegments, degenerate);
        }
    }

    private static Vec User(PathPoint point) => new(Math.Clamp(point.X, -UserLimit, UserLimit), Math.Clamp(point.Y, -UserLimit, UserLimit));

    private static Vec Apply(in Matrix m, Vec v) => new((m.A * v.X) + (m.C * v.Y) + m.E, (m.B * v.X) + (m.D * v.Y) + m.F);

    /// <summary>Returns the largest factor by which the linear part of <paramref name="m"/> stretches a vector.</summary>
    private static double MaxScale(in Matrix m)
    {
        double sum = (m.A * m.A) + (m.B * m.B) + (m.C * m.C) + (m.D * m.D);
        double determinant = (m.A * m.D) - (m.B * m.C);
        double root = Math.Sqrt(Math.Max(0, (sum * sum) - (4 * determinant * determinant)));
        return Math.Sqrt((sum + root) / 2);
    }

    private static Vec Left(Vec d) => new(-d.Y, d.X);

    private static void Grow<T>(ref T[] array, int needed)
    {
        if (needed > array.Length)
        {
            Array.Resize(ref array, Math.Max(needed, array.Length * 2));
        }
    }

    /// <summary>Reads the line parameters and chooses the pen: user space with half the width, or device space with a one-pixel pen.</summary>
    private void Configure(in StrokeStyle style, in Matrix userToDevice)
    {
        _userToDevice = userToDevice;
        _cap = style.LineCap;
        _join = style.LineJoin;
        _miterLimitSquared = style.MiterLimit * style.MiterLimit;

        double scale = MaxScale(userToDevice);
        double width = style.LineWidth;
        double deviceWidth = width * scale;
        bool thinnest = !(width > 0) || (style.StrokeAdjustment && deviceWidth < 0.5);
        _snapping = (thinnest || style.StrokeAdjustment) && userToDevice.TryInvert(out _deviceToUser);
        if (thinnest)
        {
            // §8.4.3.2, §10.7.5: the thinnest line, one device pixel wide.
            _userToPen = userToDevice;
            _penToDevice = Matrix.Identity;
            _arcScale = 1;
            _radius = 0.5;
            _snapOffset = 0.5;
        }
        else
        {
            _userToPen = Matrix.Identity;
            _penToDevice = userToDevice;
            _arcScale = scale;
            _radius = width / 2;
            if (style.StrokeAdjustment && double.IsFinite(deviceWidth))
            {
                // §10.7.5: a whole number of pixels, no more than half a pixel from the requested width.
                double pixels = Math.Max(1, Math.Round(deviceWidth, MidpointRounding.AwayFromZero));
                _radius = pixels / (2 * scale);
                _snapOffset = pixels % 2 == 1 ? 0.5 : 0;
            }

            if (!(_radius * _arcScale <= CoordinateLimit))
            {
                _radius = double.IsFinite(_arcScale) && _arcScale > 0 ? CoordinateLimit / _arcScale : 0;
            }
        }

        // The largest angle per arc segment depends only on the device radius, which is fixed for the stroke: one Acos per stroke.
        double arcRadius = _radius * _arcScale;
        _arcStep = arcRadius > Tolerance && double.IsFinite(arcRadius) ? 2 * DeterministicMath.Acos(1 - (Tolerance / arcRadius)) : double.NaN;
        _arcStepCosine = _arcStep > 0 ? DeterministicMath.Cos(_arcStep) : double.PositiveInfinity;

        // A join's arc is checked against the bitmap when it has more than CulledArcSegments segments: when its turn's cosine is
        // below this (a join turns at most half a turn, so never when that many steps reach it).
        _culledArcCosine = _arcStep > 0 && CulledArcSegments * _arcStep < Math.PI ? DeterministicMath.Cos(CulledArcSegments * _arcStep) : double.NegativeInfinity;

        _dashLength = 0;
        ReadOnlySpan<double> dash = style.DashArray;
        double sum = 0;
        foreach (double element in dash)
        {
            sum += element;
        }

        if (dash.Length > 0 && sum > 0 && double.IsFinite(sum))
        {
            Grow(ref _dash, dash.Length);
            dash.CopyTo(_dash);
            _dashLength = dash.Length;
            _dashPeriod = dash.Length % 2 == 1 ? 2 * sum : sum;
            double phase = style.DashPhase;
            _dashPhase = double.IsFinite(phase) && phase > 0 ? phase % _dashPeriod : 0;
            _dashBudget = MaxDashes;
        }

        // How far from its centre line the outline of a piece reaches, in device pixels: a round join or cap reaches the pen's
        // radius, a projecting square cap √2 times it, a miter its limit times it; and a pixel to spare.
        double extent = _join == LineJoin.Miter ? Math.Max(Math.Sqrt(_miterLimitSquared), Math.Sqrt(2)) : Math.Sqrt(2);
        _curveReach = (_radius * _arcScale * extent) + 1;
        _cullCurves = _dashLength == 0 && !_snapping && double.IsFinite(_curveReach);
        ConfigureArea();
        ConfigureRuns(extent);
    }

    /// <summary>
    /// Decides whether <see cref="CullRuns"/> applies: only for a pen at least as wide as the scan converter's area (a narrower one
    /// reaches the area from few of a path's points, and the curve culling handles the rest), and not when dashing, whose pattern
    /// follows every point, nor when snapping, which moves them. Maps the area to pen space as a circle.
    /// </summary>
    /// <param name="extent">How far a join or cap sticks out, in pen radii.</param>
    private void ConfigureRuns(double extent)
    {
        _cullRuns = false;
        int width = _scan.Width;
        int height = _scan.Height;
        if (!CullsRuns || _dashLength > 0 || _snapping || width <= 0 || height <= 0
            || !(2 * _radius * _arcScale >= Math.Sqrt(((double)width * width) + ((double)height * height)))
            || !_penToDevice.TryInvert(out Matrix deviceToPen))
        {
            return;
        }

        Vec a = Apply(deviceToPen, new Vec(0, 0));
        Vec b = Apply(deviceToPen, new Vec(width, 0));
        Vec c = Apply(deviceToPen, new Vec(width, height));
        Vec d = Apply(deviceToPen, new Vec(0, height));
        _areaCenter = new Vec((a.X + b.X + c.X + d.X) / 4, (a.Y + b.Y + c.Y + d.Y) / 4);
        _areaRadius = Math.Max(Math.Max(Distance(_areaCenter, a), Distance(_areaCenter, b)), Math.Max(Distance(_areaCenter, c), Distance(_areaCenter, d)));
        _runReach = _radius * extent;
        _cullRuns = double.IsFinite(_areaCenter.X) && double.IsFinite(_areaCenter.Y) && double.IsFinite(_areaRadius) && double.IsFinite(_runReach);
    }

    /// <summary>
    /// Replaces each longest run of a polyline's smooth points (inside a flattened curve) whose outline cannot reach the scan
    /// converter's area by its chord, in place, and returns the number of points left (issue 620 upstream: glyphs a hundred thousand times
    /// larger than the bitmap, stroked with a pen larger still, were each flattened into tens of thousands of points, every one
    /// outlined, though only a few of their offsets came near the bitmap).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every piece of the outline around a run, from the start point's join to the end point's, lies within a fan from the run's
    /// points on each side: the offsets, the joins (round, mitered, beveled, or turning through the vertex on an inner corner) and
    /// the offsets' meeting points all lie within the outline's reach of a point of the run, in a direction between the normals of
    /// the segments there (§8.5.3.2, §8.4.3.4, §8.4.3.5), on the left of the path for one side and on the right for the other. With
    /// the normals within a quarter turn, each side's region, the run's bounds widened by that fan, is convex; the chord's outline,
    /// whose normal lies between the run's, lies in it too, and meets the rest of the outline where the run's does. Where neither
    /// region meets the area, each side's old and new outline together form a loop inside a convex region the area lies outside, so
    /// no point of the area winds around it: every pixel keeps its winding number, and its coverage.
    /// </para>
    /// <para>The ends of an open polyline and the points next to them stay, so its caps are unchanged.</para>
    /// </remarks>
    private int CullRuns(Vec[] points, bool[] smooth, int count, bool closed)
    {
        int first = closed ? 0 : 1;
        int last = closed ? count - 1 : count - 2;
        if (last - first < 2)
        {
            return count;
        }

        int write = first + 1;
        int start = first;
        while (start < last)
        {
            int best = start + 1;
            int previous = start == 0 ? count - 1 : start - 1;
            Vec low = Normal(points[previous], points[start]);
            Vec high = low;
            bool open = Widen(ref low, ref high, Normal(points[start], points[start + 1]))
                && Widen(ref low, ref high, Normal(points[start + 1], points[start + 2 == count ? 0 : start + 2]));
            double minX = Math.Min(points[start].X, points[start + 1].X);
            double minY = Math.Min(points[start].Y, points[start + 1].Y);
            double maxX = Math.Max(points[start].X, points[start + 1].X);
            double maxY = Math.Max(points[start].Y, points[start + 1].Y);
            for (int end = start + 2; open && end <= last && smooth[end - 1]; end++)
            {
                // The run from start to end drops the points between them; its segments' normals, from the one into start to the one
                // out of end, and its points' bounds grow with it, so once one region meets the area every longer run's does too.
                Vec point = points[end];
                minX = Math.Min(minX, point.X);
                minY = Math.Min(minY, point.Y);
                maxX = Math.Max(maxX, point.X);
                maxY = Math.Max(maxY, point.Y);
                if (!Widen(ref low, ref high, Normal(point, points[end + 1 == count ? 0 : end + 1])) || !RunMissesArea(low, high, minX, minY, maxX, maxY))
                {
                    break;
                }

                best = end;
            }

            points[write] = points[best];
            smooth[write] = smooth[best];
            write++;
            start = best;
        }

        for (int i = last + 1; i < count; i++)
        {
            points[write] = points[i];
            smooth[write] = smooth[i];
            write++;
        }

        return write;
    }

    /// <summary>The left normal of the segment from <paramref name="a"/> to <paramref name="b"/>, or zero when it has no direction.</summary>
    private static Vec Normal(Vec a, Vec b) => Left(Unit(b.X - a.X, b.Y - a.Y));

    /// <summary>
    /// Widens the turn from <paramref name="low"/> to <paramref name="high"/> (counterclockwise, under a quarter turn) to take in
    /// <paramref name="normal"/>; false when it would reach a quarter turn or the normal has no direction.
    /// </summary>
    private static bool Widen(ref Vec low, ref Vec high, Vec normal)
    {
        if (normal == default)
        {
            return false;
        }

        if (Cross(low, normal) >= 0 && Cross(normal, high) >= 0 && Dot(low, normal) > 0)
        {
            return true;
        }

        if (Cross(high, normal) > 0 && Dot(low, normal) > 0)
        {
            high = normal;
            return true;
        }

        if (Cross(normal, low) > 0 && Dot(normal, high) > 0)
        {
            low = normal;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the area's circle misses both regions of a run (<see cref="CullRuns"/>): its points' bounds, as a circle, widened by
    /// the fan of the outline's reach (plus the bounds' diameter, which covers where the offsets of two short segments meet) between
    /// <paramref name="low"/> and <paramref name="high"/>, and by the opposite fan.
    /// </summary>
    private bool RunMissesArea(Vec low, Vec high, double minX, double minY, double maxX, double maxY)
    {
        var center = new Vec((minX + maxX) / 2, (minY + maxY) / 2);
        double size = Length(maxX - minX, maxY - minY) / 2;
        double reach = _runReach + (2 * size);
        Vec toArea = _areaCenter - center;
        double clearance = size + _areaRadius;
        clearance += 1e-9 * (clearance + reach + Length(toArea.X, toArea.Y));
        return FanDistance(toArea, low, high, reach) > clearance && FanDistance(-toArea, low, high, reach) > clearance;
    }

    /// <summary>The distance from <paramref name="point"/> to the sector of radius <paramref name="reach"/> from the origin between <paramref name="low"/> and <paramref name="high"/>.</summary>
    private static double FanDistance(Vec point, Vec low, Vec high, double reach)
    {
        if (Cross(low, point) >= 0 && Cross(point, high) >= 0 && Dot(low, point) + Dot(high, point) > 0)
        {
            return Length(point.X, point.Y) - reach;
        }

        return Math.Min(SegmentDistance(point, low * reach), SegmentDistance(point, high * reach));
    }

    /// <summary>The distance from <paramref name="point"/> to the segment from the origin to <paramref name="end"/>.</summary>
    private static double SegmentDistance(Vec point, Vec end)
    {
        double squared = Dot(end, end);
        double t = squared > 0 ? Math.Clamp(Dot(point, end) / squared, 0, 1) : 0;
        return Length(point.X - (end.X * t), point.Y - (end.Y * t));
    }

    private static double Cross(Vec a, Vec b) => (a.X * b.Y) - (a.Y * b.X);

    private static double Dot(Vec a, Vec b) => (a.X * b.X) + (a.Y * b.Y);

    /// <summary>
    /// Maps the scan converter's area to pen space for <see cref="CoversArea"/>, and decides whether the pen is wide enough for any
    /// subpath to cover it: its radius at least half the area's longest diagonal there.
    /// </summary>
    private void ConfigureArea()
    {
        _covered = false;
        _areaCoverable = false;
        int width = _scan.Width;
        int height = _scan.Height;

        // The pen reaches at most its radius times the largest stretch in device pixels: most strokes are far too thin to cover
        // the area, and are decided here without mapping it.
        if (width <= 0 || height <= 0 || !(2 * _radius * _arcScale >= Math.Sqrt(((double)width * width) + ((double)height * height)))
            || !_penToDevice.TryInvert(out Matrix deviceToPen))
        {
            return;
        }

        _area0 = Apply(deviceToPen, new Vec(0, 0));
        _area1 = Apply(deviceToPen, new Vec(width, 0));
        _area2 = Apply(deviceToPen, new Vec(width, height));
        _area3 = Apply(deviceToPen, new Vec(0, height));
        _areaFlipped = deviceToPen.Determinant < 0;
        double diagonal = Math.Max(Distance(_area0, _area2), Distance(_area1, _area3));
        _areaCoverable = double.IsFinite(diagonal) && _radius >= diagonal / 2;
    }

    /// <summary>
    /// Whether the stroke of the polyline (consecutive duplicates removed) paints every point of the scan converter's area, so
    /// that the area itself can stand for its outline (issue 620 upstream: thousands of glyphs, each stroked with a pen millions of pixels
    /// wide, put hundreds of edges each through the bitmap, though each covered all of it).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The stroke is the set of points within the pen's radius r of a segment, measured perpendicular to it (§8.5.3.2), plus the
    /// joins (§8.4.3.4, §8.4.3.5) and, of an open polyline, the caps (§8.4.3.3). Every point p of the area lies within D of one vertex
    /// v, the vertex whose farthest area corner is nearest (distance to a point is convex, so it is largest at a corner). The point q
    /// of the polyline nearest to p is then within D too. Where q lies inside a segment, p lies on that segment's perpendicular, in
    /// the stroke if D ≤ r. Where q is a vertex, p lies in the wedge between its segments' normals on its outer side, which a round
    /// join covers out to r cos(s/2) for the arc step s the outline flattens it with, a miter within its limit out to r, and a bevel
    /// (also a miter past its limit) out to r cos(φ/2) for the turn φ; where q is an end, p lies beyond it, which a round or projecting
    /// square cap covers out to r and a butt cap not at all. So D ≤ r times the least of those factors puts the whole area in the
    /// stroke. The check asks a thousandth less, for rounding.
    /// </para>
    /// <para>ISO 32000-2 §8.5.3.2, §8.4.3.3 to §8.4.3.5.</para>
    /// </remarks>
    private bool CoversArea(Vec[] points, bool[] smooth, int count, bool closed)
    {
        if (!CoversAreas || !_areaCoverable || count < 2 || (!closed && _cap == LineCap.Butt))
        {
            return false;
        }

        // The arc of a round join is flattened in steps of at most the arc step, and at most MaxSegments to a half turn.
        double roundFactor = double.IsNaN(_arcStep) ? 0 : DeterministicMath.Cos(Math.Max(_arcStep, Math.PI / MaxSegments) / 2);
        double factor = 1;
        double nearest = double.PositiveInfinity;
        int first = closed ? 0 : 1;
        int last = closed ? count - 1 : count - 2;
        for (int i = 0; i < count; i++)
        {
            Vec v = points[i];
            double reach = Math.Max(
                Math.Max(Distance(v, _area0), Distance(v, _area1)),
                Math.Max(Distance(v, _area2), Distance(v, _area3)));
            nearest = Math.Min(nearest, reach);
            if (i < first || i > last)
            {
                continue; // An end: its cap, which is not a butt cap, covers what lies beyond it out to r.
            }

            Vec previous = points[i == 0 ? count - 1 : i - 1];
            Vec next = points[i == count - 1 ? 0 : i + 1];
            Vec incoming = Unit(v.X - previous.X, v.Y - previous.Y);
            Vec outgoing = Unit(next.X - v.X, next.Y - v.Y);
            double dot = (incoming.X * outgoing.X) + (incoming.Y * outgoing.Y);
            double bevel = Math.Sqrt(Math.Max(0, (1 + dot) / 2));
            double vertex = (smooth[i] && !(closed && i == 0)) || _join == LineJoin.Round
                ? Math.Min(roundFactor, 1)
                : _join == LineJoin.Miter && 1 + dot > 0 && 2 <= _miterLimitSquared * (1 + dot) ? 1 : bevel;

            // A straight continuation needs no join at all.
            factor = Math.Min(factor, dot >= 1 ? 1 : vertex);
        }

        return nearest <= _radius * factor * 0.999;
    }

    /// <summary>Adds the scan converter's area as one polygon, running the way the outlines do, and records that it is covered.</summary>
    private void FillArea()
    {
        // Outlines run clockwise in pen space (counterclockwise positive), so the area does too: its corners reversed where the
        // map from pen space to device pixels keeps orientation.
        int width = _scan.Width;
        int height = _scan.Height;
        if (_areaFlipped)
        {
            _scan.AddLine(0, 0, width, 0);
            _scan.AddLine(width, 0, width, height);
            _scan.AddLine(width, height, 0, height);
            _scan.AddLine(0, height, 0, 0);
        }
        else
        {
            _scan.AddLine(0, 0, 0, height);
            _scan.AddLine(0, height, width, height);
            _scan.AddLine(width, height, width, 0);
            _scan.AddLine(width, 0, 0, 0);
        }

        _covered = true;
    }

    private void Add(Vec point, bool smooth)
    {
        if (_count == _user.Length)
        {
            Grow(ref _user, _count + 1);
            Grow(ref _pen, _count + 1);
            Grow(ref _smooth, _count + 1);
            Grow(ref _snap, _count + 1);
        }

        _user[_count] = point;
        _smooth[_count] = smooth;
        _count++;
    }

    /// <summary>Flattens a quadratic curve from the current point in user space, as finely as its device image needs.</summary>
    private void Quad(Vec control, Vec to) => Quad(_user[_count - 1], control, to, smoothEnd: false, depth: 0);

    private void Quad(Vec from, Vec control, Vec to, bool smoothEnd, int depth)
    {
        Vec d0 = Apply(_userToDevice, from);
        Vec d1 = Apply(_userToDevice, control);
        Vec d2 = Apply(_userToDevice, to);
        int n = Segments(Length(d0.X - (2 * d1.X) + d2.X, d0.Y - (2 * d1.Y) + d2.Y) / (4 * Tolerance));
        switch (n > 1 ? Cull(d0, d1, d2, d2, depth) : CurveCulling.None)
        {
            case CurveCulling.Chord:
                n = 1;
                break;
            case CurveCulling.Split:
                Vec middle = (from + (control * 2) + to) / 4;
                Quad(from, (from + control) / 2, middle, smoothEnd: true, depth + 1);
                Quad(middle, (control + to) / 2, to, smoothEnd, depth + 1);
                return;
        }

        Work?.AddPoints(n);

        for (int i = 1; i <= n; i++)
        {
            double t = (double)i / n;
            double u = 1 - t;
            Add(i == n ? to : new Vec(
                (u * u * from.X) + (2 * u * t * control.X) + (t * t * to.X),
                (u * u * from.Y) + (2 * u * t * control.Y) + (t * t * to.Y)), smooth: i < n || smoothEnd);
        }
    }

    /// <summary>Flattens a cubic curve from the current point in user space, as finely as its device image needs.</summary>
    private void Cubic(Vec control1, Vec control2, Vec to) => Cubic(_user[_count - 1], control1, control2, to, smoothEnd: false, depth: 0);

    private void Cubic(Vec from, Vec control1, Vec control2, Vec to, bool smoothEnd, int depth)
    {
        Vec d0 = Apply(_userToDevice, from);
        Vec d1 = Apply(_userToDevice, control1);
        Vec d2 = Apply(_userToDevice, control2);
        Vec d3 = Apply(_userToDevice, to);

        // The bound the fill path uses: n ≥ sqrt(3d / (4 · tolerance)) keeps the chord error within the tolerance.
        double d = Math.Max(
            Length(d0.X - (2 * d1.X) + d2.X, d0.Y - (2 * d1.Y) + d2.Y),
            Length(d1.X - (2 * d2.X) + d3.X, d1.Y - (2 * d2.Y) + d3.Y));
        int n = Segments(3 * d / (4 * Tolerance));
        switch (n > 1 ? Cull(d0, d1, d2, d3, depth) : CurveCulling.None)
        {
            case CurveCulling.Chord:
                n = 1;
                break;
            case CurveCulling.Split:
                // De Casteljau at t = 1/2: the halves together are the curve.
                Vec p01 = (from + control1) / 2;
                Vec p12 = (control1 + control2) / 2;
                Vec p23 = (control2 + to) / 2;
                Vec p012 = (p01 + p12) / 2;
                Vec p123 = (p12 + p23) / 2;
                Vec middle = (p012 + p123) / 2;
                Cubic(from, p01, p012, middle, smoothEnd: true, depth + 1);
                Cubic(middle, p123, p23, to, smoothEnd, depth + 1);
                return;
        }

        Work?.AddPoints(n);

        for (int i = 1; i <= n; i++)
        {
            double t = (double)i / n;
            double u = 1 - t;
            double a = u * u * u;
            double b = 3 * u * u * t;
            double c = 3 * u * t * t;
            double e = t * t * t;
            Add(i == n ? to : new Vec(
                (a * from.X) + (b * control1.X) + (c * control2.X) + (e * to.X),
                (a * from.Y) + (b * control1.Y) + (c * control2.Y) + (e * to.Y)), smooth: i < n || smoothEnd);
        }
    }

    /// <summary>
    /// Decides how a curve that would be flattened into several pieces is drawn, from the bounds of its control points in device
    /// space (a curve stays within them) widened by how far its outline reaches (issue 620 upstream: a huge glyph stroked with a huge pen
    /// flattened every curve into a thousand pieces, each joined to the next by an arc, nearly all of them off the bitmap).
    /// </summary>
    /// <remarks>
    /// <para>
    /// When the widened bounds miss the scan converter's area, the curve is drawn as its chord: the chord, its offsets, joins and caps
    /// lie in those bounds too and meet the rest of the outline where the curve's do, so the winding of every pixel stays the same
    /// (what lies left of the area reaches it only as the rows it spans, which depend on the ends alone). When they meet the area but
    /// are many times larger than it and than the reach, the curve is split in two and each half decided again, so only the pieces near the bitmap are
    /// flattened finely; the halves are the curve, and the point between them is joined as smoothly as a flattened curve's.
    /// </para>
    /// <para>Not when dashing, whose pattern follows the flattened length, nor with stroke adjustment, which moves vertices.</para>
    /// </remarks>
    private CurveCulling Cull(Vec d0, Vec d1, Vec d2, Vec d3, int depth)
    {
        if (!_cullCurves)
        {
            return CurveCulling.None;
        }

        double minX = Math.Min(Math.Min(d0.X, d1.X), Math.Min(d2.X, d3.X)) - _curveReach;
        double minY = Math.Min(Math.Min(d0.Y, d1.Y), Math.Min(d2.Y, d3.Y)) - _curveReach;
        double maxX = Math.Max(Math.Max(d0.X, d1.X), Math.Max(d2.X, d3.X)) + _curveReach;
        double maxY = Math.Max(Math.Max(d0.Y, d1.Y), Math.Max(d2.Y, d3.Y)) + _curveReach;
        int width = _scan.Width;
        int height = _scan.Height;
        if (maxX <= 0 || maxY <= 0 || minX >= width || minY >= height)
        {
            return CurveCulling.Chord;
        }

        // Halving pays only while the halves can fall off the bitmap: while the curve is many times larger than the bitmap and
        // than its outline's reach, so that only a few pieces near the bitmap are ever flattened finely.
        double extent = Math.Max(maxX - minX, maxY - minY) - (2 * _curveReach);
        return depth < MaxSplits && extent > 4 * (Math.Max(width, height) + _curveReach) ? CurveCulling.Split : CurveCulling.None;
    }

    /// <summary>The segments a curve is flattened into: enough for the tolerance, at most <see cref="MaxSegments"/>, or <see cref="RenderWork.DegradedSegments"/> once the render's points are spent.</summary>
    private int Segments(double squared)
    {
        int limit = Work?.SegmentLimit(MaxSegments) ?? MaxSegments;
        return double.IsFinite(squared) ? (int)Math.Clamp(Math.Ceiling(Math.Sqrt(squared)), 1, limit) : limit;
    }

    private static double Length(double x, double y) => Math.Sqrt((x * x) + (y * y));

    /// <summary>Strokes the collected subpath (§8.5.3.2).</summary>
    private void Finish(bool closed, bool hasSegments, bool degenerate)
    {
        if (!hasSegments)
        {
            // A lone moveto paints nothing.
            return;
        }

        if (degenerate)
        {
            // A degenerate subpath paints a dot only with round caps.
            if (_cap == LineCap.Round)
            {
                Dot(Apply(_userToPen, _user[0]), default, hasDirection: false);
            }

            return;
        }

        if (_snapping)
        {
            Snap(closed);
        }
        else
        {
            Grow(ref _pen, _count);
            for (int i = 0; i < _count; i++)
            {
                _pen[i] = Pen(_user[i]);
            }
        }

        if (_dashLength == 0)
        {
            if (closed)
            {
                StrokeClosed(_pen, _smooth, _count);
            }
            else
            {
                StrokeOpen(_pen, _smooth, _count, default, hasDirection: false);
            }

            return;
        }

        Dash(closed);
    }

    private Vec Pen(Vec user)
    {
        Vec pen = Apply(_userToPen, user);
        return new Vec(Math.Clamp(pen.X, -UserLimit, UserLimit), Math.Clamp(pen.Y, -UserLimit, UserLimit));
    }

    /// <summary>
    /// Moves the ends of horizontal and vertical device segments (not inside a curve) so that a line of the adjusted width has its
    /// edges on pixel boundaries: centres at half pixels for an odd number of pixels, on pixel boundaries for an even one (§10.7.5).
    /// Sets the pen space points from the moved ones; the user space points stay where the path put them, so that dashes are
    /// measured along the path itself (§8.4.3.6).
    /// </summary>
    /// <remarks>
    /// Issue 620 upstream: under a transform that shrinks a path to a speck, every segment is horizontal and vertical to within the
    /// test, and a vertex moved half a pixel moved by half a pixel over the scale in user space, millions of units there. Measured
    /// along the moved points, a [12 6] pattern cut a few hundred units of path into the most dashes a stroke dispenses.
    /// </remarks>
    private void Snap(bool closed)
    {
        Grow(ref _pen, _count);
        Span<byte> flags = _snap.AsSpan(0, _count);
        flags.Clear();
        for (int i = 0; i < _count; i++)
        {
            _pen[i] = Apply(_userToDevice, _user[i]);
        }

        int segments = closed ? _count : _count - 1;
        for (int s = 0; s < segments; s++)
        {
            int a = s;
            int b = s + 1 == _count ? 0 : s + 1;
            if (_smooth[a] || _smooth[b])
            {
                continue;
            }

            if (Math.Abs(_pen[a].Y - _pen[b].Y) <= 1e-6)
            {
                flags[a] |= 2;
                flags[b] |= 2;
            }

            if (Math.Abs(_pen[a].X - _pen[b].X) <= 1e-6)
            {
                flags[a] |= 1;
                flags[b] |= 1;
            }
        }

        for (int i = 0; i < _count; i++)
        {
            Vec user = _user[i];
            if (flags[i] != 0)
            {
                Vec device = _pen[i];
                double x = (flags[i] & 1) != 0 ? SnapCoordinate(device.X) : device.X;
                double y = (flags[i] & 2) != 0 ? SnapCoordinate(device.Y) : device.Y;
                user = Apply(_deviceToUser, new Vec(x, y));
            }

            _pen[i] = Pen(user);
        }
    }

    private double SnapCoordinate(double value) =>
        Math.Abs(value) >= CoordinateLimit ? value : _snapOffset > 0 ? Math.Floor(value) + _snapOffset : Math.Floor(value + 0.5);

    /// <summary>Cuts the subpath into dashes by user space length and strokes each (§8.4.3.6).</summary>
    private void Dash(bool closed)
    {
        int index = 0;
        double remaining = _dash[0];
        double phase = _dashPhase;
        while (phase > 0)
        {
            if (phase >= remaining)
            {
                phase -= remaining;
                index++;
                remaining = _dash[index % _dashLength];
            }
            else
            {
                remaining -= phase;
                phase = 0;
            }
        }

        bool on = index % 2 == 0;
        bool headPending = closed && on;
        bool toggled = false;
        _pieceCount = 0;
        _headCount = 0;
        if (on)
        {
            AddPiece(_pen[0], smooth: false);
        }

        int segments = closed ? _count : _count - 1;
        for (int s = 0; s < segments; s++)
        {
            int a = s;
            int b = s + 1 == _count ? 0 : s + 1;
            Vec ua = _user[a];
            Vec ub = _user[b];
            Vec pa = _pen[a];
            Vec pb = _pen[b];
            double length = Length(ub.X - ua.X, ub.Y - ua.Y);
            Vec direction = Unit(pb.X - pa.X, pb.Y - pa.Y);
            double position = 0;
            while (remaining <= length - position)
            {
                position += remaining;
                double t = length > 0 ? position / length : 1;
                var point = new Vec(pa.X + ((pb.X - pa.X) * t), pa.Y + ((pb.Y - pa.Y) * t));
                if (on)
                {
                    AddPiece(point, smooth: false);
                    if (headPending && !toggled)
                    {
                        SaveHead();
                    }
                    else
                    {
                        StrokeOpen(_piece, _pieceSmooth, _pieceCount, direction, hasDirection: direction != default);
                    }
                }
                else
                {
                    _pieceCount = 0;
                    AddPiece(point, smooth: false);
                }

                toggled = true;
                on = !on;
                index++;
                if (--_dashBudget <= 0)
                {
                    // Too many dashes: the rest of the stroke is solid.
                    if (!on)
                    {
                        _pieceCount = 0;
                        AddPiece(point, smooth: false);
                        on = true;
                    }

                    remaining = double.PositiveInfinity;
                    break;
                }

                remaining = _dash[index % _dashLength];
            }

            remaining -= length - position;
            if (on)
            {
                AddPiece(pb, smooth: b != 0 && _smooth[b]);
            }
        }

        if (on)
        {
            if (headPending && !toggled)
            {
                StrokeClosed(_pen, _smooth, _count);
            }
            else if (headPending)
            {
                // §8.4.3.4: the last dash runs into the first; they are one dash, joined at the start.
                for (int i = 1; i < _headCount; i++)
                {
                    AddPiece(_head[i], _headSmooth[i]);
                }

                StrokeOpen(_piece, _pieceSmooth, _pieceCount, default, hasDirection: false);
            }
            else
            {
                StrokeOpen(_piece, _pieceSmooth, _pieceCount, default, hasDirection: false);
            }
        }
        else if (headPending)
        {
            StrokeOpen(_head, _headSmooth, _headCount, default, hasDirection: false);
        }
    }

    private void AddPiece(Vec point, bool smooth)
    {
        if (_pieceCount == _piece.Length)
        {
            Grow(ref _piece, _pieceCount + 1);
            Grow(ref _pieceSmooth, _pieceCount + 1);
        }

        _piece[_pieceCount] = point;
        _pieceSmooth[_pieceCount] = smooth;
        _pieceCount++;
    }

    private void SaveHead()
    {
        Grow(ref _head, _pieceCount);
        Grow(ref _headSmooth, _pieceCount);
        _piece.AsSpan(0, _pieceCount).CopyTo(_head);
        _pieceSmooth.AsSpan(0, _pieceCount).CopyTo(_headSmooth);
        _headCount = _pieceCount;
    }

    private static Vec Unit(double x, double y)
    {
        double length = Length(x, y);
        return length > 0 && double.IsFinite(length) ? new Vec(x / length, y / length) : default;
    }

    /// <summary>Removes consecutive equal points, keeping a point a corner if either copy was one.</summary>
    private static int Compact(Vec[] points, bool[] smooth, int count)
    {
        if (count == 0)
        {
            return 0;
        }

        int kept = 1;
        for (int i = 1; i < count; i++)
        {
            if (points[i] == points[kept - 1])
            {
                smooth[kept - 1] &= smooth[i];
                continue;
            }

            points[kept] = points[i];
            smooth[kept] = smooth[i];
            kept++;
        }

        return kept;
    }

    /// <summary>Outlines an open polyline in pen space: left offset forward, end cap, right offset backward, start cap.</summary>
    /// <param name="points">The points; consecutive duplicates are removed in place.</param>
    /// <param name="smooth">Whether each point lies inside a flattened curve.</param>
    /// <param name="count">The number of points.</param>
    /// <param name="direction">For a polyline of zero length (a zero-length dash), the direction of the path there.</param>
    /// <param name="hasDirection">Whether <paramref name="direction"/> is known.</param>
    private void StrokeOpen(Vec[] points, bool[] smooth, int count, Vec direction, bool hasDirection)
    {
        count = Compact(points, smooth, count);
        if (count == 0)
        {
            return;
        }

        if (count == 1)
        {
            Dot(points[0], direction, hasDirection);
            return;
        }

        // A stroke that covers the area is drawn as the area, so it is checked before CullRuns, whose work it would throw away: a
        // pass over every point of every glyph's flattened outline, about a third of stroking thousands of glyphs with a pen
        // wider than the bitmap. The check reads the polyline as the path made it, which CullRuns leaves covering the
        // area's pixels as it found them.
        if (_covered || CoversArea(points, smooth, count, closed: false))
        {
            if (!_covered)
            {
                FillArea();
            }

            return;
        }

        if (_cullRuns)
        {
            count = CullRuns(points, smooth, count, closed: false);
        }

        Vec first = Unit(points[1].X - points[0].X, points[1].Y - points[0].Y);
        LineTo(points[0] + (Left(first) * _radius));
        Vec incoming = first;
        double incomingLength = Distance(points[0], points[1]);
        for (int i = 1; i < count - 1; i++)
        {
            Vec outgoing = Unit(points[i + 1].X - points[i].X, points[i + 1].Y - points[i].Y);
            double outgoingLength = Distance(points[i], points[i + 1]);
            Join(points[i], incoming, outgoing, smooth[i], incomingLength, outgoingLength);
            (incoming, incomingLength) = (outgoing, outgoingLength);
        }

        Vec end = points[count - 1];
        LineTo(end + (Left(incoming) * _radius));
        Cap(end, incoming);

        Vec back = -incoming;
        double backLength = incomingLength;
        for (int i = count - 2; i >= 1; i--)
        {
            Vec next = -Unit(points[i].X - points[i - 1].X, points[i].Y - points[i - 1].Y);
            double nextLength = Distance(points[i - 1], points[i]);
            Join(points[i], back, next, smooth[i], backLength, nextLength);
            (back, backLength) = (next, nextLength);
        }

        LineTo(points[0] + (Left(-first) * _radius));
        Cap(points[0], -first);
        ClosePolygon();
    }

    /// <summary>Outlines a closed polyline in pen space as two loops, its left and its right offset, joined at every vertex.</summary>
    private void StrokeClosed(Vec[] points, bool[] smooth, int count)
    {
        count = Compact(points, smooth, count);
        while (count > 1 && points[count - 1] == points[0])
        {
            count--;
        }

        if (count < 2)
        {
            if (count == 1 && _cap == LineCap.Round)
            {
                Dot(points[0], default, hasDirection: false);
            }

            return;
        }

        // As in StrokeOpen: the covering check sees the polyline before CullRuns.
        if (_covered || CoversArea(points, smooth, count, closed: true))
        {
            if (!_covered)
            {
                FillArea();
            }

            return;
        }

        if (_cullRuns)
        {
            count = CullRuns(points, smooth, count, closed: true);
        }

        for (int side = 0; side < 2; side++)
        {
            bool forward = side == 0;
            for (int k = 0; k < count; k++)
            {
                int i = forward ? k : count - 1 - k;
                int previous = i == 0 ? count - 1 : i - 1;
                int next = i == count - 1 ? 0 : i + 1;
                Vec into = Unit(points[i].X - points[previous].X, points[i].Y - points[previous].Y);
                Vec outOf = Unit(points[next].X - points[i].X, points[next].Y - points[i].Y);
                double intoLength = Distance(points[previous], points[i]);
                double outOfLength = Distance(points[i], points[next]);
                bool isSmooth = i != 0 && smooth[i];
                if (forward)
                {
                    Join(points[i], into, outOf, isSmooth, intoLength, outOfLength);
                }
                else
                {
                    Join(points[i], -outOf, -into, isSmooth, outOfLength, intoLength);
                }
            }

            ClosePolygon();
        }
    }

    private static double Distance(Vec a, Vec b) => Length(b.X - a.X, b.Y - a.Y);

    /// <summary>
    /// Emits the left offset around vertex <paramref name="vertex"/>, from the end of the incoming segment's offset to the start of
    /// the outgoing one's: the join on an outer corner, the meeting of the offsets on an inner one.
    /// </summary>
    private void Join(Vec vertex, Vec incoming, Vec outgoing, bool smooth, double incomingLength, double outgoingLength)
    {
        double cross = (incoming.X * outgoing.Y) - (incoming.Y * outgoing.X);
        double dot = (incoming.X * outgoing.X) + (incoming.Y * outgoing.Y);
        Vec a = Left(incoming) * _radius;
        Vec b = Left(outgoing) * _radius;
        if (cross > 0)
        {
            // Inner corner: the offsets cross at the miter point while it lies within both segments; else go through the vertex.
            double denominator = 1 + dot;
            if (denominator > 1e-9 && 2 * _radius * cross / denominator <= Math.Min(incomingLength, outgoingLength))
            {
                LineTo(vertex + ((a + b) / denominator));
                return;
            }

            LineTo(vertex + a);
            LineTo(vertex);
            LineTo(vertex + b);
            return;
        }

        LineTo(vertex + a);
        if (cross == 0 && dot > 0)
        {
            return;
        }

        if (smooth || _join == LineJoin.Round)
        {
            // A turn no wider than one arc segment emits no interior points; skip the angle and the rotation for it. An arc of many
            // segments that misses the bitmap is checked from its ends and the turn's cosine, before any angle is computed (issue
            // #620: a pen a billion pixels wide made every join of a glyph's thousands of flattened pieces such an arc).
            if (!(dot >= _arcStepCosine) && !(dot < _culledArcCosine && ArcMissesBitmap(vertex, a, b, dot, quarter: dot >= 0)))
            {
                Arc(vertex, a, DeterministicMath.Atan2(Math.Abs(cross), dot), cull: false);
            }
        }
        else if (_join == LineJoin.Miter)
        {
            // §8.4.3.5: miter length / line width = 1 / sin(φ/2), whose square is 2 / (1 + cos θ) for the turn θ.
            double denominator = 1 + dot;
            if (denominator > 0 && 2 <= _miterLimitSquared * denominator)
            {
                LineTo(vertex + ((a + b) / denominator));
            }
        }

        LineTo(vertex + b);
    }

    /// <summary>Emits the cap at <paramref name="end"/>, from its left offset point to its right one, for the direction arriving there.</summary>
    private void Cap(Vec end, Vec direction)
    {
        Vec normal = Left(direction) * _radius;
        switch (_cap)
        {
            case LineCap.Round:
                Arc(end, normal, Math.PI);
                break;
            case LineCap.ProjectingSquare:
                Vec ahead = direction * _radius;
                LineTo(end + normal + ahead);
                LineTo(end - normal + ahead);
                break;
        }

        LineTo(end - normal);
    }

    /// <summary>A zero-length piece: a disc with round caps, a square along <paramref name="direction"/> with projecting square caps.</summary>
    private void Dot(Vec center, Vec direction, bool hasDirection)
    {
        if (_cap == LineCap.Round)
        {
            var start = new Vec(_radius, 0);
            LineTo(center + start);
            Arc(center, start, 2 * Math.PI);
            ClosePolygon();
        }
        else if (_cap == LineCap.ProjectingSquare && hasDirection)
        {
            Vec along = direction * _radius;
            Vec normal = Left(direction) * _radius;
            LineTo(center - along + normal);
            LineTo(center + along + normal);
            LineTo(center + along - normal);
            LineTo(center - along - normal);
            ClosePolygon();
        }
    }

    /// <summary>
    /// Emits the points of a circular arc around <paramref name="center"/> starting at offset <paramref name="from"/> and turning by
    /// <paramref name="sweep"/> radians the way the outlines run (clockwise for a counterclockwise-positive frame), except its two ends.
    /// </summary>
    /// <param name="center">The center.</param>
    /// <param name="from">The offset of its start from the center.</param>
    /// <param name="sweep">The angle it turns through.</param>
    /// <param name="cull">Whether an arc of many segments is first checked against the bitmap (<see cref="ArcMissesBitmap(Vec, Vec, double)"/>); not when the caller has.</param>
    private void Arc(Vec center, Vec from, double sweep, bool cull = true)
    {
        int n = 1;
        double step = _arcStep;
        if (!double.IsNaN(step))
        {
            int limit = Work?.SegmentLimit(MaxSegments) ?? MaxSegments;
            n = step > 0 ? (int)Math.Clamp(Math.Ceiling(sweep / step), 1, limit) : limit;
        }

        if (n == 1 || (cull && n > CulledArcSegments && ArcMissesBitmap(center, from, sweep)))
        {
            return;
        }

        Work?.AddPoints(n);

        double angle = -sweep / n;
        (double sin, double cos) = DeterministicMath.SinCos(angle);
        Vec offset = from;
        for (int i = 1; i < n; i++)
        {
            offset = new Vec((offset.X * cos) - (offset.Y * sin), (offset.X * sin) + (offset.Y * cos));
            LineTo(center + offset);
        }
    }

    /// <summary>
    /// Whether the arc of <see cref="Arc"/> lies in a convex region that misses the scan converter's area: within a quarter turn, the
    /// triangle of its ends and their tangents' intersection; beyond, the square around its circle. Its chord lies in that region
    /// too, so where the arc is replaced by it the winding of every pixel stays the same: what lies left of the area reaches it only
    /// as the rows it spans, which depend on the ends alone (issue 620 upstream: a huge pen made every join between a curve's flattened
    /// pieces an arc of a thousand segments, nearly all of them off the bitmap).
    /// </summary>
    private bool ArcMissesBitmap(Vec center, Vec from, double sweep)
    {
        (double sin, double cos) = DeterministicMath.SinCos(-sweep);
        Vec to = new((from.X * cos) - (from.Y * sin), (from.X * sin) + (from.Y * cos));
        return ArcMissesBitmap(center, from, to, cos, sweep <= Math.PI / 2);
    }

    /// <summary>
    /// As <see cref="ArcMissesBitmap(Vec, Vec, double)"/>, for the arc from offset <paramref name="from"/> to offset <paramref name="to"/>
    /// whose turn has cosine <paramref name="cos"/> and is within a quarter turn when <paramref name="quarter"/> is set.
    /// </summary>
    private bool ArcMissesBitmap(Vec center, Vec from, Vec to, double cos, bool quarter)
    {
        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;
        if (quarter)
        {
            Include(center + from);
            Include(center + to);
            Include(center + ((from + to) / (1 + cos)));
        }
        else
        {
            double r = Length(from.X, from.Y);
            Include(center + new Vec(-r, -r));
            Include(center + new Vec(r, -r));
            Include(center + new Vec(r, r));
            Include(center + new Vec(-r, r));
        }

        return maxX <= 0 || maxY <= 0 || minX >= _scan.Width || minY >= _scan.Height;

        void Include(Vec pen)
        {
            Vec device = Apply(_penToDevice, pen);
            minX = Math.Min(minX, device.X);
            minY = Math.Min(minY, device.Y);
            maxX = Math.Max(maxX, device.X);
            maxY = Math.Max(maxY, device.Y);
        }
    }

    /// <summary>Adds the edge from the previous outline point to <paramref name="pen"/>, mapped to device pixels.</summary>
    private void LineTo(Vec pen)
    {
        Vec device = Apply(_penToDevice, pen);
        device = new Vec(Math.Clamp(device.X, -CoordinateLimit, CoordinateLimit), Math.Clamp(device.Y, -CoordinateLimit, CoordinateLimit));
        if (_hasPoint)
        {
            _scan.AddLine(_last.X, _last.Y, device.X, device.Y);
        }
        else
        {
            _first = device;
            _hasPoint = true;
        }

        _last = device;
    }

    private void ClosePolygon()
    {
        if (_hasPoint)
        {
            _scan.AddLine(_last.X, _last.Y, _first.X, _first.Y);
            _hasPoint = false;
        }
    }

    /// <summary>How a curve is drawn (<see cref="Cull"/>).</summary>
    private enum CurveCulling
    {
        /// <summary>Flattened as finely as its device image needs.</summary>
        None,

        /// <summary>As its chord: everything it draws lies off the bitmap.</summary>
        Chord,

        /// <summary>Halved, each half decided again: it is many times larger than the bitmap.</summary>
        Split,
    }

    /// <summary>A point or vector of the stroker.</summary>
    private readonly record struct Vec(double X, double Y)
    {
        public static Vec operator +(Vec a, Vec b) => new(a.X + b.X, a.Y + b.Y);

        public static Vec operator -(Vec a, Vec b) => new(a.X - b.X, a.Y - b.Y);

        public static Vec operator -(Vec a) => new(-a.X, -a.Y);

        public static Vec operator *(Vec a, double factor) => new(a.X * factor, a.Y * factor);

        public static Vec operator /(Vec a, double divisor) => new(a.X / divisor, a.Y / divisor);
    }
}
