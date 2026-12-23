using System.Globalization;
using XRay.Pdf.Graphics;

namespace XRay.Visio.Internal;

/// <summary>Turns the rows of a Geometry section into a path in the shape's own coordinates ([MS-VSDX] 2.2.3.2).</summary>
internal static class Geometry
{
    private const int MaxControlPoints = 20_000;
    private const int MaxDegree = 25;
    private const int MaxSamples = 40_000;

    public static PathData Build(ShapeNode shape, List<MergedRow> rows, CancellationToken token)
    {
        var path = new PathData();
        double w = shape.Width, h = shape.Height, x = 0, y = 0;
        var started = false;
        Spline? spline = null;
        var count = 0;
        foreach (var row in rows)
        {
            if ((++count & 0xFF) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            var type = row.Type ?? "";
            if (spline is not null && type != "SplineKnot")
            {
                (x, y) = spline.Finish(path, token);
                spline = null;
            }

            var relative = type.StartsWith("Rel", StringComparison.Ordinal);
            double sx = relative ? w : 1, sy = relative ? h : 1;
            double ex = row.Number("X") * sx, ey = row.Number("Y") * sy;
            if (type is not ("MoveTo" or "RelMoveTo" or "Ellipse" or "InfiniteLine") && !started)
            {
                path.MoveTo(0, 0);
                started = true;
            }

            switch (type)
            {
                case "MoveTo" or "RelMoveTo":
                    path.MoveTo(ex, ey);
                    started = true;
                    break;
                case "LineTo" or "RelLineTo":
                    path.LineTo(ex, ey);
                    break;
                case "ArcTo":
                    Arc(path, x, y, ex, ey, row.Number("A"));
                    break;
                case "EllipticalArcTo" or "RelEllipticalArcTo":
                    EllipticalArc(path, x, y, row.Number("A") * sx, row.Number("B") * sy, ex, ey, row.Number("C"), row.Number("D"));
                    break;
                case "RelCubBezTo":
                    path.CurveTo(row.Number("A") * w, row.Number("B") * h, row.Number("C") * w, row.Number("D") * h, ex, ey);
                    break;
                case "RelQuadBezTo":
                    double qx = row.Number("A") * w, qy = row.Number("B") * h;
                    path.CurveTo(x + ((qx - x) * 2 / 3), y + ((qy - y) * 2 / 3), ex + ((qx - ex) * 2 / 3), ey + ((qy - ey) * 2 / 3), ex, ey);
                    break;
                case "Ellipse":
                    path.Append(PathData.Ellipse(new Matrix(row.Number("A") - ex, row.Number("B") - ey, row.Number("C") - ex, row.Number("D") - ey, ex, ey)), Matrix.Identity);
                    continue;
                case "InfiniteLine":
                    InfiniteLine(path, ex, ey, row.Number("A"), row.Number("B"));
                    continue;
                case "PolylineTo":
                    Polyline(path, Function(row["A"], "POLYLINE"), w, h);
                    path.LineTo(ex, ey);
                    break;
                case "NURBSTo":
                    Nurbs(path, row, x, y, ex, ey, w, h, token);
                    break;
                case "SplineStart":
                    spline = new Spline(x, y, row);
                    continue;
                case "SplineKnot":
                    if (spline is null)
                    {
                        path.LineTo(ex, ey);
                        break;
                    }

                    spline.Add(ex, ey, row.Number("A"));
                    continue;
                default:
                    continue;
            }

            (x, y) = (ex, ey);
        }

        spline?.Finish(path, token);
        return path;
    }

    /// <summary>Replaces the corners between straight lines by arcs.</summary>
    public static PathData Round(PathData path, double radius)
    {
        if (radius <= 0 || path.Ops.Count < 3)
        {
            return path;
        }

        var result = new PathData();
        foreach (var part in Subpaths(path))
        {
            RoundPart(part, radius, result);
        }

        return result;
    }

    /// <summary>One subpath: its first point and the segments that follow it.</summary>
    public sealed class Subpath
    {
        public PathPoint Start { get; init; }

        /// <summary>Lines have one point, curves three.</summary>
        public List<PathPoint[]> Segments { get; } = [];

        public bool HasClose { get; set; }

        public PathPoint End => Segments.Count == 0 ? Start : Segments[^1][^1];

        public bool IsClosed => HasClose || (Segments.Count > 1 && Near(Start, End)) || (Segments.Count == 1 && Segments[0].Length == 3 && Near(Start, End));
    }

    public static List<Subpath> Subpaths(PathData path)
    {
        var result = new List<Subpath>();
        Subpath? current = null;
        var at = 0;
        foreach (var op in path.Ops)
        {
            switch (op)
            {
                case PathOp.Move:
                    result.Add(current = new Subpath { Start = path.Points[at++] });
                    break;
                case PathOp.Line:
                    current?.Segments.Add([path.Points[at]]);
                    at++;
                    break;
                case PathOp.Curve:
                    current?.Segments.Add([path.Points[at], path.Points[at + 1], path.Points[at + 2]]);
                    at += 3;
                    break;
                case PathOp.Close:
                    if (current is not null)
                    {
                        current.HasClose = true;
                    }

                    break;
            }
        }

        result.RemoveAll(s => s.Segments.Count == 0);
        return result;
    }

    public static void Append(PathData path, Subpath part, bool close)
    {
        path.MoveTo(part.Start.X, part.Start.Y);
        foreach (var segment in part.Segments)
        {
            Add(path, segment);
        }

        if (close)
        {
            path.Close();
        }
    }

    public static bool Near(PathPoint a, PathPoint b) => Math.Abs(a.X - b.X) < 1e-4 && Math.Abs(a.Y - b.Y) < 1e-4;

    private static void Add(PathData path, PathPoint[] segment)
    {
        if (segment.Length == 1)
        {
            path.LineTo(segment[0].X, segment[0].Y);
        }
        else
        {
            path.CurveTo(segment[0].X, segment[0].Y, segment[1].X, segment[1].Y, segment[2].X, segment[2].Y);
        }
    }

    private static void RoundPart(Subpath part, double radius, PathData result)
    {
        var closed = part.IsClosed;
        var segments = new List<(PathPoint From, PathPoint[] To)>();
        var from = part.Start;
        foreach (var segment in part.Segments)
        {
            if (segment.Length == 3 || !Near(from, segment[0]))
            {
                segments.Add((from, segment));
            }

            from = segment[^1];
        }

        if (part.HasClose && !Near(from, part.Start))
        {
            segments.Add((from, [part.Start]));
        }

        var n = segments.Count;
        if (n < 2)
        {
            Append(result, part, part.HasClose);
            return;
        }

        // The arc at the corner after each segment.
        var corners = new (PathPoint In, PathPoint C1, PathPoint C2, PathPoint Out)?[n];
        for (var i = 0; i < n; i++)
        {
            var next = (i + 1) % n;
            if ((i + 1 < n || closed) && segments[i].To.Length == 1 && segments[next].To.Length == 1)
            {
                corners[i] = Corner(segments[i].From, segments[i].To[0], segments[next].To[0], radius);
            }
        }

        var start = closed && corners[n - 1] is { } last ? last.Out : segments[0].From;
        result.MoveTo(start.X, start.Y);
        for (var i = 0; i < n; i++)
        {
            if (corners[i] is { } corner)
            {
                result.LineTo(corner.In.X, corner.In.Y);
                result.CurveTo(corner.C1.X, corner.C1.Y, corner.C2.X, corner.C2.Y, corner.Out.X, corner.Out.Y);
            }
            else
            {
                Add(result, segments[i].To);
            }
        }

        if (closed)
        {
            result.Close();
        }
    }

    private static (PathPoint In, PathPoint C1, PathPoint C2, PathPoint Out)? Corner(PathPoint a, PathPoint b, PathPoint c, double radius)
    {
        double ux = a.X - b.X, uy = a.Y - b.Y, vx = c.X - b.X, vy = c.Y - b.Y;
        double lu = Math.Sqrt((ux * ux) + (uy * uy)), lv = Math.Sqrt((vx * vx) + (vy * vy));
        if (lu < 1e-9 || lv < 1e-9)
        {
            return null;
        }

        (ux, uy, vx, vy) = (ux / lu, uy / lu, vx / lv, vy / lv);
        var angle = Math.Acos(Math.Clamp((ux * vx) + (uy * vy), -1, 1));
        if (angle is < 0.01 or > Math.PI - 0.001)
        {
            return null;
        }

        var tangent = Math.Min(radius / Math.Tan(angle / 2), Math.Min(lu, lv) / 2);
        radius = tangent * Math.Tan(angle / 2);
        var handle = 4 / 3.0 * Math.Tan((Math.PI - angle) / 4) * radius;
        var toIn = tangent - handle;
        return (
            new PathPoint(b.X + (ux * tangent), b.Y + (uy * tangent)),
            new PathPoint(b.X + (ux * toIn), b.Y + (uy * toIn)),
            new PathPoint(b.X + (vx * toIn), b.Y + (vy * toIn)),
            new PathPoint(b.X + (vx * tangent), b.Y + (vy * tangent)));
    }

    /// <summary>A circular arc; a positive bow puts it on the right of the chord.</summary>
    private static void Arc(PathData path, double x0, double y0, double x1, double y1, double bow)
    {
        double dx = x1 - x0, dy = y1 - y0, chord = Math.Sqrt((dx * dx) + (dy * dy));
        if (Math.Abs(bow) < 1e-9 || chord < 1e-9)
        {
            path.LineTo(x1, y1);
            return;
        }

        var mx = ((x0 + x1) / 2) + (dy / chord * bow);
        var my = ((y0 + y1) / 2) - (dx / chord * bow);
        EllipticalArc(path, x0, y0, mx, my, x1, y1, 0, 1);
    }

    /// <summary>An arc from the current point through (ax, ay) of an ellipse turned by an angle whose axes have the given ratio.</summary>
    private static void EllipticalArc(PathData path, double x0, double y0, double ax, double ay, double x1, double y1, double angle, double ratio)
    {
        ratio = Math.Abs(ratio) is > 1e-6 and < 1e6 ? Math.Abs(ratio) : 1;
        var toCircle = Matrix.Identity;
        double cos = Math.Cos(angle), sin = Math.Sin(angle);

        // Turned back and squeezed along its long axis, the ellipse is a circle.
        toCircle = new Matrix(cos / ratio, -sin, sin / ratio, cos, 0, 0);
        if (!toCircle.TryInvert(out var back))
        {
            path.LineTo(x1, y1);
            return;
        }

        PathPoint p = toCircle.Transform(x0, y0), m = toCircle.Transform(ax, ay), q = toCircle.Transform(x1, y1);
        var d = 2 * ((p.X * (m.Y - q.Y)) + (m.X * (q.Y - p.Y)) + (q.X * (p.Y - m.Y)));
        var size = Math.Max(Math.Abs(p.X - q.X) + Math.Abs(p.Y - q.Y), Math.Abs(p.X - m.X) + Math.Abs(p.Y - m.Y));
        if (Math.Abs(d) < 1e-9 * size * size || size < 1e-12)
        {
            path.LineTo(x1, y1);
            return;
        }

        double pp = (p.X * p.X) + (p.Y * p.Y), mm = (m.X * m.X) + (m.Y * m.Y), qq = (q.X * q.X) + (q.Y * q.Y);
        var cx = ((pp * (m.Y - q.Y)) + (mm * (q.Y - p.Y)) + (qq * (p.Y - m.Y))) / d;
        var cy = ((pp * (q.X - m.X)) + (mm * (p.X - q.X)) + (qq * (m.X - p.X))) / d;
        var r = Math.Sqrt(((p.X - cx) * (p.X - cx)) + ((p.Y - cy) * (p.Y - cy)));
        if (!double.IsFinite(r) || r > 1e7)
        {
            path.LineTo(x1, y1);
            return;
        }

        double a0 = Math.Atan2(p.Y - cy, p.X - cx), am = Math.Atan2(m.Y - cy, m.X - cx), a1 = Math.Atan2(q.Y - cy, q.X - cx);
        double sweep = Turn(a1 - a0), middle = Turn(am - a0);
        if (middle > sweep)
        {
            sweep -= 2 * Math.PI;
        }

        var steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 2) - 1e-9));
        var step = sweep / steps;
        var k = 4 / 3.0 * Math.Tan(step / 4);
        for (var i = 0; i < steps; i++)
        {
            double s = a0 + (step * i), e = s + step;
            double cs = Math.Cos(s), ss = Math.Sin(s), ce = Math.Cos(e), se = Math.Sin(e);
            var c1 = back.Transform(cx + (r * (cs - (k * ss))), cy + (r * (ss + (k * cs))));
            var c2 = back.Transform(cx + (r * (ce + (k * se))), cy + (r * (se - (k * ce))));
            var to = i == steps - 1 ? new PathPoint(x1, y1) : back.Transform(cx + (r * ce), cy + (r * se));
            path.CurveTo(c1.X, c1.Y, c2.X, c2.Y, to.X, to.Y);
        }

        static double Turn(double a) => a - (Math.Floor(a / (2 * Math.PI)) * 2 * Math.PI);
    }

    private static void InfiniteLine(PathData path, double x0, double y0, double x1, double y1)
    {
        double dx = x1 - x0, dy = y1 - y0, length = Math.Sqrt((dx * dx) + (dy * dy));
        if (length < 1e-9)
        {
            return;
        }

        const double Far = 5000;
        path.MoveTo(x0 - (dx / length * Far), y0 - (dy / length * Far));
        path.LineTo(x0 + (dx / length * Far), y0 + (dy / length * Far));
    }

    private static void Polyline(PathData path, double[]? values, double w, double h)
    {
        if (values is null || values.Length < 2)
        {
            return;
        }

        double sx = values[0] == 0 ? w : 1, sy = values[1] == 0 ? h : 1;
        for (var i = 2; i + 1 < values.Length; i += 2)
        {
            path.LineTo(values[i] * sx, values[i + 1] * sy);
        }
    }

    private static void Nurbs(PathData path, MergedRow row, double x, double y, double ex, double ey, double w, double h, CancellationToken token)
    {
        var values = Function(row["E"], "NURBS");
        if (values is null || values.Length < 4)
        {
            path.LineTo(ex, ey);
            return;
        }

        double sx = values[2] == 0 ? w : 1, sy = values[3] == 0 ? h : 1;
        var curve = new Curve((int)Math.Clamp(values[1], 1, MaxDegree));
        curve.Points.Add((x, y, Weight(row.Number("D"))));
        curve.Knots.Add(row.Unlimited("C"));
        for (var i = 4; i + 3 < values.Length && curve.Points.Count < MaxControlPoints; i += 4)
        {
            curve.Points.Add((values[i] * sx, values[i + 1] * sy, Weight(values[i + 3])));
            curve.Knots.Add(values[i + 2]);
        }

        curve.Points.Add((ex, ey, Weight(row.Number("B"))));
        curve.Knots.Add(row.Unlimited("A"));
        curve.Knots.Add(values[0]);
        curve.Draw(path, token);

        // A weight of 0 or less makes the point at infinity; such a curve is damaged.
        static double Weight(double weight) => weight is > 1e-6 and < 1e6 ? weight : 1;
    }

    /// <summary>The arguments of a function such as POLYLINE(...), from the value or the formula.</summary>
    private static double[]? Function(Cell? cell, string name) => Arguments(cell?.Text, name) ?? Arguments(cell?.Formula, name);

    private static double[]? Arguments(string? text, string name)
    {
        if (text is null || !text.TrimStart().StartsWith(name, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        int open = text.IndexOf('(', StringComparison.Ordinal), close = text.LastIndexOf(')');
        if (open < 0 || close < open)
        {
            return null;
        }

        var result = new List<double>();
        foreach (var range in text.AsSpan(open + 1, close - open - 1).Split(','))
        {
            // A value may carry a unit: "1.5 in".
            var item = text.AsSpan(open + 1, close - open - 1)[range].Trim();
            var number = double.TryParse(item, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : Formula.Evaluate(item.ToString(), _ => null) ?? 0;
            result.Add(ShapeNode.Limit(number));
            if (result.Count > MaxControlPoints * 4)
            {
                break;
            }
        }

        return [.. result];
    }

    /// <summary>The spline of a SplineStart row and the SplineKnot rows after it.</summary>
    private sealed class Spline
    {
        private readonly Curve _curve;
        private readonly double _last;
        private double _pending;

        public Spline(double x, double y, MergedRow row)
        {
            _curve = new Curve((int)Math.Clamp(row.Number("D"), 1, MaxDegree));
            _curve.Points.Add((x, y, 1));
            _curve.Points.Add((row.Number("X"), row.Number("Y"), 1));
            _curve.Knots.Add(row.Unlimited("B"));
            _pending = row.Unlimited("A");
            _last = row.Unlimited("C");
        }

        public void Add(double x, double y, double knot)
        {
            if (_curve.Points.Count < MaxControlPoints)
            {
                _curve.Points.Add((x, y, 1));
                _curve.Knots.Add(_pending);
                _pending = knot;
            }
        }

        public (double X, double Y) Finish(PathData path, CancellationToken token)
        {
            _curve.Knots.Add(_pending);
            _curve.Knots.Add(_last);
            _curve.Draw(path, token);
            return (_curve.Points[^1].X, _curve.Points[^1].Y);
        }
    }

    /// <summary>A rational B-spline.</summary>
    private sealed class Curve(int degree)
    {
        public List<(double X, double Y, double W)> Points { get; } = [];

        public List<double> Knots { get; } = [];

        public void Draw(PathData path, CancellationToken token)
        {
            var end = Points[^1];
            var p = Math.Min(degree, Points.Count - 1);
            var n = Points.Count;
            if (p < 2)
            {
                foreach (var point in Points.Skip(1))
                {
                    path.LineTo(point.X, point.Y);
                }

                return;
            }

            // Knots never decrease; the last one is repeated until there are enough of them.
            var knots = new double[n + p + 1];
            for (var i = 0; i < knots.Length; i++)
            {
                var knot = i < Knots.Count ? Knots[i] : Knots[^1];
                knots[i] = Math.Max(double.IsFinite(knot) ? knot : 0, i > 0 ? knots[i - 1] : double.MinValue);
            }

            var spans = 0;
            for (var i = p; i < n; i++)
            {
                spans += knots[i + 1] > knots[i] ? 1 : 0;
            }

            if (spans == 0)
            {
                // Knots that leave no curve at all: even ones draw the points as they are meant.
                spans = n - p;
                for (var i = 0; i < knots.Length; i++)
                {
                    knots[i] = Math.Clamp(i - p, 0, spans);
                }
            }

            var samples = Math.Clamp(MaxSamples / spans, 1, 8 * p);
            var work = new (double X, double Y, double W)[p + 1];
            for (var span = p; span < n; span++)
            {
                double from = knots[span], to = knots[span + 1];
                if (to <= from)
                {
                    continue;
                }

                token.ThrowIfCancellationRequested();
                for (var s = 1; s <= samples; s++)
                {
                    var u = from + ((to - from) * s / samples);
                    for (var j = 0; j <= p; j++)
                    {
                        var (px, py, pw) = Points[span - p + j];
                        work[j] = (px * pw, py * pw, pw);
                    }

                    for (var r = 1; r <= p; r++)
                    {
                        for (var j = p; j >= r; j--)
                        {
                            double left = knots[span - p + j], width = knots[span + 1 + j - r] - left;
                            var t = width > 0 ? (u - left) / width : 0;
                            work[j] = (Mix(work[j - 1].X, work[j].X, t), Mix(work[j - 1].Y, work[j].Y, t), Mix(work[j - 1].W, work[j].W, t));
                        }
                    }

                    var (x, y, w) = work[p];
                    if (Math.Abs(w) > 1e-12)
                    {
                        path.LineTo(ShapeNode.Limit(x / w), ShapeNode.Limit(y / w));
                    }
                }
            }

            path.LineTo(end.X, end.Y);

            static double Mix(double a, double b, double t) => (a * (1 - t)) + (b * t);
        }
    }
}
