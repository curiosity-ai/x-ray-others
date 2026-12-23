using XRay.ThreeD.Formats.Step;
using XRay.ThreeD.Internal;

namespace XRay.ThreeD.Formats.Cad;

/// <summary>
/// Points along the curves of a DGN file. The B-spline rules (interior knots, uniform and closed curves) and the conics are ported from cadkit's
/// <c>crates/cadkit-dgn/src/map/mod.rs</c> (MIT); the type 11 curve is stroked as GDAL dgnlib's <c>DGNStrokeCurve</c> (MIT/X) does.
/// See THIRD_PARTY_NOTICES.md.
/// </summary>
internal static class DgnCurves
{
    private const double ArcStep = Math.PI / 36;

    /// <summary>
    /// The curve through points 2 to n - 3 of a type 11 element. The two points before and behind only shape its ends: the direction at a point is
    /// Akima's mean of the directions around it.
    /// </summary>
    public static List<V3> Interpolated(V3[] p, CancellationToken token)
    {
        if (p.Length < 6)
        {
            return [.. p];
        }

        const int Steps = 12;
        var chord = new V3[p.Length - 1];
        for (var i = 0; i < chord.Length; i++)
        {
            var d = p[i + 1] - p[i];
            chord[i] = d.Length > 0 ? d * (1 / d.Length) : V3.Zero;
        }

        static double Akima(double a, double b, double c, double d)
        {
            double w1 = Math.Abs(d - c), w2 = Math.Abs(b - a);
            return w1 + w2 == 0 ? (b + c) / 2 : (b * w1 + c * w2) / (w1 + w2);
        }

        V3 Slope(int k) => new(
            Akima(chord[k - 2].X, chord[k - 1].X, chord[k].X, chord[k + 1].X),
            Akima(chord[k - 2].Y, chord[k - 1].Y, chord[k].Y, chord[k + 1].Y),
            Akima(chord[k - 2].Z, chord[k - 1].Z, chord[k].Z, chord[k + 1].Z));

        var result = new List<V3>((p.Length - 5) * Steps + 1) { p[2] };
        var slope = Slope(2);
        for (var k = 2; k < p.Length - 3; k++)
        {
            Cancel.Every(token, k);
            var next = Slope(k + 1);
            var length = (p[k + 1] - p[k]).Length;
            for (var s = 1; s < Steps && length > 0; s++)
            {
                // Hermite over the chord length, for which the slopes are the derivatives.
                double t = (double)s / Steps, t2 = t * t, t3 = t2 * t;
                result.Add(p[k] * (2 * t3 - 3 * t2 + 1) + slope * (length * (t3 - 2 * t2 + t)) + p[k + 1] * (3 * t2 - 2 * t3) + next * (length * (t3 - t2)));
            }

            result.Add(p[k + 1]);
            slope = next;
        }

        return result;
    }

    /// <summary>An ellipse or arc; one with a flat axis comes out as the segment it covers, one with no axes as its centre.</summary>
    public static List<V3> Conic(DgnConic c)
    {
        // A stored matrix may be scaled or skewed a little: only its directions count.
        var x = c.Rotation.AxisX.Normalized();
        var normal = x.Cross(c.Rotation.AxisY).Normalized();
        var y = normal.Cross(x);
        double a = Math.Abs(c.Primary), b = Math.Abs(c.Secondary);
        if (Math.Max(a, b) == 0)
        {
            return [c.Center];
        }

        var sweep = Math.Clamp(c.Sweep, -Math.Tau, Math.Tau);
        var start = Math.IEEERemainder(c.Start, Math.Tau);
        var steps = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / ArcStep));
        var result = new List<V3>(steps + 1);
        for (var i = 0; i <= steps; i++)
        {
            var (sin, cos) = Math.SinCos(start + sweep * i / steps);
            result.Add(c.Center + x * (a * cos) + y * (b * sin));
        }

        if (Math.Abs(sweep) >= Math.Tau - 1e-12)
        {
            result[^1] = result[0];
        }

        return result;
    }

    /// <summary>
    /// A B-spline from its poles, stored weights and stored knots. Stored knots are the interior ones between ends at 0 and 1; without them the
    /// knots are uniform, and a closed curve repeats its first poles.
    /// </summary>
    public static List<V3> Spline(DgnSpline header, List<V3> poles, List<double> knots, List<double> weights, CancellationToken token, out bool knotMismatch)
    {
        knotMismatch = false;
        var order = header.Order;
        if (poles.Count < order)
        {
            return poles;
        }

        var rational = header.Rational && weights.Count == poles.Count && weights.TrueForAll(w => w > 0);
        var stored = header.Knots > 0 && knots.Count >= header.Knots;
        var p = new List<V3>(poles);
        var w = rational ? new List<double>(weights) : null;
        double[] u;
        if (header.Closed && !stored)
        {
            for (var i = 0; i < order - 1; i++)
            {
                p.Add(poles[i]);
                w?.Add(weights[i]);
            }

            u = new double[p.Count + order];
            for (var i = 0; i < u.Length; i++)
            {
                u[i] = i;
            }
        }
        else
        {
            u = new double[p.Count + order];
            var interior = p.Count - order;
            knotMismatch = stored && header.Knots != interior;
            for (var i = 0; i < u.Length; i++)
            {
                u[i] = i < order ? 0 : i >= p.Count ? 1 : stored && !knotMismatch ? knots[i - order] : (double)(i - order + 1) / (interior + 1);

                // Knots that run backwards would divide by zero; hold them.
                u[i] = i > 0 ? Math.Max(u[i], u[i - 1]) : u[i];
            }
        }

        // A curve of few spans needs more points in each.
        var steps = order == 2 ? 1 : Math.Clamp(48 / (p.Count - order + 1), 8, 24);
        var result = new List<V3>((p.Count - order + 1) * steps + 1);
        Span<V3> d = stackalloc V3[order];
        Span<double> dw = stackalloc double[order];
        for (var span = order - 1; span < p.Count; span++)
        {
            Cancel.Every(token, span, 63);
            if (!(u[span + 1] > u[span]))
            {
                continue;
            }

            for (var s = result.Count == 0 ? 0 : 1; s <= steps; s++)
            {
                var t = u[span] + (u[span + 1] - u[span]) * s / steps;
                for (var j = 0; j < order; j++)
                {
                    var k = span - order + 1 + j;
                    dw[j] = w?[k] ?? 1;
                    d[j] = p[k] * dw[j];
                }

                for (var r = 1; r < order; r++)
                {
                    for (var j = order - 1; j >= r; j--)
                    {
                        var k = span - order + 1 + j;
                        var gap = u[k + order - r] - u[k];
                        var a = gap > 0 ? (t - u[k]) / gap : 0;
                        d[j] = d[j - 1] * (1 - a) + d[j] * a;
                        dw[j] = dw[j - 1] * (1 - a) + dw[j] * a;
                    }
                }

                result.Add(dw[order - 1] > 0 ? d[order - 1] * (1 / dw[order - 1]) : d[order - 1]);
            }
        }

        return result;
    }
}
