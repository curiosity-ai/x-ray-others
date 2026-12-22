namespace XRay.Cgm.Internal;

internal readonly record struct Pt(double X, double Y)
{
    public static Pt operator +(Pt a, Pt b) => new(a.X + b.X, a.Y + b.Y);
    public static Pt operator -(Pt a, Pt b) => new(a.X - b.X, a.Y - b.Y);
    public static Pt operator *(Pt a, double s) => new(a.X * s, a.Y * s);
    public double Length => Math.Sqrt((X * X) + (Y * Y));
    public static double Cross(Pt a, Pt b) => (a.X * b.Y) - (a.Y * b.X);
    public static double Dot(Pt a, Pt b) => (a.X * b.X) + (a.Y * b.Y);
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y);

    public Pt Unit()
    {
        var length = Length;
        return length > 0 ? new Pt(X / length, Y / length) : default;
    }
}

/// <summary>x' = A x + C y + E, y' = B x + D y + F: the order of SVG's matrix().</summary>
internal readonly record struct Affine(double A, double B, double C, double D, double E, double F)
{
    public static readonly Affine Identity = new(1, 0, 0, 1, 0, 0);

    public Pt Apply(Pt p) => new((A * p.X) + (C * p.Y) + E, (B * p.X) + (D * p.Y) + F);

    public Pt ApplyVector(Pt v) => new((A * v.X) + (C * v.Y), (B * v.X) + (D * v.Y));

    /// <summary>The transformation that applies <paramref name="first"/> and then this one.</summary>
    public Affine After(Affine first) => new(
        (A * first.A) + (C * first.B),
        (B * first.A) + (D * first.B),
        (A * first.C) + (C * first.D),
        (B * first.C) + (D * first.D),
        (A * first.E) + (C * first.F) + E,
        (B * first.E) + (D * first.F) + F);

    public double Determinant => (A * D) - (B * C);

    /// <summary>The mean scale: what a length that has no direction (a line width) is multiplied by.</summary>
    public double Scale => Math.Sqrt(Math.Abs(Determinant));

    public bool IsFinite => double.IsFinite(A) && double.IsFinite(B) && double.IsFinite(C) && double.IsFinite(D) && double.IsFinite(E) && double.IsFinite(F);
}

internal enum SegmentKind : byte
{
    Move,
    Line,
    Cubic,
    Arc,
    Close,
}

/// <summary>
/// One piece of a path. An arc is P1 + P2 cos t + P3 sin t for t from T0 through Sweep, which any affine transformation maps by mapping
/// the centre and the two conjugate radii.
/// </summary>
internal readonly record struct PathSegment(SegmentKind Kind, Pt P1, Pt P2, Pt P3, double T0, double Sweep)
{
    public Pt ArcPoint(double t) => P1 + (P2 * Math.Cos(t)) + (P3 * Math.Sin(t));

    public Pt End => Kind switch
    {
        SegmentKind.Cubic => P3,
        SegmentKind.Arc => ArcPoint(T0 + Sweep),
        _ => P1,
    };
}

internal sealed class PathData
{
    private readonly List<PathSegment> _segments = [];
    private Pt _start;

    public IReadOnlyList<PathSegment> Segments => _segments;

    public bool IsEmpty => _segments.Count == 0;

    public Pt Current { get; private set; }

    public void MoveTo(Pt p)
    {
        _segments.Add(new PathSegment(SegmentKind.Move, p, default, default, 0, 0));
        _start = p;
        Current = p;
    }

    public void LineTo(Pt p)
    {
        _segments.Add(new PathSegment(SegmentKind.Line, p, default, default, 0, 0));
        Current = p;
    }

    public void CubicTo(Pt c1, Pt c2, Pt p)
    {
        _segments.Add(new PathSegment(SegmentKind.Cubic, c1, c2, p, 0, 0));
        Current = p;
    }

    /// <summary>Adds an arc. The current point must already be its start.</summary>
    public void Arc(Pt centre, Pt a, Pt b, double t0, double sweep)
    {
        var segment = new PathSegment(SegmentKind.Arc, centre, a, b, t0, sweep);
        _segments.Add(segment);
        Current = segment.End;
    }

    public void Close()
    {
        _segments.Add(new PathSegment(SegmentKind.Close, _start, default, default, 0, 0));
        Current = _start;
    }

    public void Polyline(IReadOnlyList<Pt> points, bool close)
    {
        if (points.Count == 0)
        {
            return;
        }

        MoveTo(points[0]);
        for (var i = 1; i < points.Count; i++)
        {
            LineTo(points[i]);
        }

        if (close)
        {
            Close();
        }
    }

    /// <summary>
    /// Appends another path. With <paramref name="connect"/>, the other path continues this one: its opening move becomes a line, or
    /// disappears when it starts where this path ends.
    /// </summary>
    public void Append(PathData other, bool connect)
    {
        for (var i = 0; i < other._segments.Count; i++)
        {
            var segment = other._segments[i];
            if (segment.Kind == SegmentKind.Move)
            {
                if (connect && i == 0 && _segments.Count > 0)
                {
                    if (segment.P1 != Current)
                    {
                        LineTo(segment.P1);
                    }

                    continue;
                }

                MoveTo(segment.P1);
                continue;
            }

            _segments.Add(segment.Kind == SegmentKind.Close ? segment with { P1 = _start } : segment);
            Current = segment.End;
        }
    }

    /// <summary>The path as points: curves sampled finely enough for text on a path and for extents.</summary>
    public List<Pt> Flatten()
    {
        var points = new List<Pt>();
        Pt current = default;
        foreach (var s in _segments)
        {
            switch (s.Kind)
            {
                case SegmentKind.Cubic:
                    for (var i = 1; i <= 16; i++)
                    {
                        var t = i / 16.0;
                        var u = 1 - t;
                        points.Add((current * (u * u * u)) + (s.P1 * (3 * u * u * t)) + (s.P2 * (3 * u * t * t)) + (s.P3 * (t * t * t)));
                    }

                    break;
                case SegmentKind.Arc:
                    for (var i = 1; i <= 48; i++)
                    {
                        points.Add(s.ArcPoint(s.T0 + (s.Sweep * i / 48)));
                    }

                    break;
                default:
                    points.Add(s.P1);
                    break;
            }

            current = s.End;
        }

        return points;
    }
}
