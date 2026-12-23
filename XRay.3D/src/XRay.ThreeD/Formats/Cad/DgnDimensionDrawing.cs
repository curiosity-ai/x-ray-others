using System.Globalization;
using XRay.ThreeD.Formats.Step;
using XRay.ThreeD.Internal;

namespace XRay.ThreeD.Formats.Cad;

/// <summary>
/// The lines, arrows and texts of a dimension, in storage units. The kinds drawn are those whose result could be compared with the range that real
/// files state: linear, angular, radial, centre marks and notes. For the others <see cref="Draw"/> returns false.
/// </summary>
internal sealed class DgnDimensionDrawing(DgnDimension d)
{
    /// <summary>A text on a base line: its middle is at <see cref="Middle"/>, half its height above the line.</summary>
    internal readonly record struct Label(string Text, V3 Middle, DgnMatrix Rotation, bool Measured);

    public readonly List<List<V3>> Strokes = [];
    public readonly List<V3[]> Arrows = [];
    public readonly List<Label> Labels = [];

    /// <summary>Metres per storage unit, and the size in metres of the unit to use when the dimension names none.</summary>
    public double MetersPerUor, UnitMeters;

    private readonly V3 _x = d.Axes.AxisX, _y = d.Axes.AxisY;
    private readonly V3 _origin = d.Points[0].Position;

    private const double Largest = 1e60;

    public bool Draw()
    {
        foreach (var p in d.Points)
        {
            // The bound keeps the squares and products below finite, whatever a damaged file states.
            if (p.Unresolved || !(p.Position.Length < Largest && Math.Abs(p.Offset) < Largest && Math.Abs(p.TextOffset) < Largest))
            {
                return false;
            }
        }

        switch (d.Kind)
        {
            case DgnDimension.SizeArrow or DgnDimension.SizeStroke or DgnDimension.LocateSingle or DgnDimension.LocateStacked or DgnDimension.CustomLinear when d.Points.Length > 1:
                Linear();
                return true;
            case >= 5 and <= 10 when d.Points.Length == 3 || d.Points.Length > 3 && d.Kind is not (7 or 8):
                return Angular();
            case 11 or 12 or 17 or 18 when d.Points.Length == 3:
                return Radial();
            case DgnDimension.Center:
                Stroke(new V3(-d.CenterSize, 0, 0), new V3(d.CenterSize, 0, 0));
                Stroke(new V3(0, -d.CenterSize, 0), new V3(0, d.CenterSize, 0));
                return true;
            case DgnDimension.Note when d.Points.Length > 1:
                Strokes.Add([.. d.Points.Select(p => p.Position)]);
                Terminator(1, Local(d.Points[0].Position), Local(d.Points[0].Position) - Local(d.Points[1].Position));
                return true;
            default:
                return false;
        }
    }

    private bool InRange(V3 p) => d.Range is not { } r || Inside(p.X, r.Low.X, r.High.X) && Inside(p.Y, r.Low.Y, r.High.Y);

    private bool Inside(double v, double low, double high) => v >= low - d.TextHeight && v <= high + d.TextHeight;

    private V3 Local(V3 world)
    {
        var p = world - _origin;
        return new V3(p.Dot(_x), p.Dot(_y), 0);
    }

    /// <summary>Local to world. The dimension is flat; it lies in the plane of its first point.</summary>
    private V3 World(V3 p) => _origin + _x * p.X + _y * p.Y;

    private void Stroke(params ReadOnlySpan<V3> path)
    {
        var points = new List<V3>(path.Length);
        foreach (var p in path)
        {
            points.Add(World(p));
        }

        Strokes.Add(points);
    }

    /// <summary>What marks the end of a line at <paramref name="tip"/>; <paramref name="direction"/> is where it points.</summary>
    private void Terminator(int kind, V3 tip, V3 direction)
    {
        var length = direction.Length;
        double w = d.TerminatorWidth, h = d.TerminatorHeight / 2;
        if (kind == 0 || !(length > 0) || !(w > 0))
        {
            return;
        }

        var along = direction * (1 / length);
        var side = new V3(-along.Y, along.X, 0);
        switch (kind)
        {
            case 1:
                Arrows.Add([World(tip), World(tip - along * w + side * h), World(tip - along * w - side * h)]);
                break;
            case 2:
                // A stroke leans the same way at both ends.
                if (along.X < 0 || along.X == 0 && along.Y < 0)
                {
                    along = -along;
                    side = -side;
                }

                Stroke(tip - along * (w / 2) - side * h, tip + along * (w / 2) + side * h);
                break;
            case 3:
            {
                var circle = new V3[25];
                for (var i = 0; i < circle.Length; i++)
                {
                    var (s, c) = Math.SinCos(Math.Tau * i / (circle.Length - 1));
                    circle[i] = tip + new V3(c * h, s * h, 0);
                }

                Stroke(circle);
                break;
            }
        }
    }

    /// <summary>The usual width of a character in a proportional font, in parts of the text width.</summary>
    private const double Narrow = 0.8;

    private double WidthOf(string text) => text.Length * d.TextWidth;

    /// <summary>The text of a point: the file's own, with * for the measured value, or the value alone.</summary>
    private string? TextOf(in DgnDimensionPoint p, string? value, out bool measured)
    {
        measured = p.Text is null || p.Text.Contains('*');
        return p.Text is null ? value : value is null ? p.Text.Contains('*') ? null : p.Text : p.Text.Replace("*", value, StringComparison.Ordinal);
    }

    /// <summary>
    /// The measured length in the dimension's unit. How it is to be written (feet and inches, fractions, tolerances) is in fields that are not
    /// understood, so it is a decimal number without trailing zeros, and inches and feet carry their sign.
    /// </summary>
    private string? Value(double length)
    {
        var unit = d.UnitMeters > 0 ? d.UnitMeters : UnitMeters;
        var value = unit > 0 && MetersPerUor > 0 ? length * MetersPerUor / unit * d.Scale : double.NaN;
        if (!double.IsFinite(value) || Math.Abs(value) >= 1e12)
        {
            return null;
        }

        var text = Math.Round(value, 3).ToString("0.###", CultureInfo.InvariantCulture);
        return Math.Abs(unit - 0.0254) < 1e-6 ? text + "\"" : Math.Abs(unit - 0.3048) < 1e-5 ? text + "'" : text;
    }

    /// <summary>The direction in which a text along <paramref name="along"/> is read: not upside down in the drawing.</summary>
    private V3 Readable(V3 along)
    {
        var world = _x * along.X + _y * along.Y;
        return world.X < -1e-9 * world.Length || Math.Abs(world.X) <= 1e-9 * world.Length && world.Y < 0 ? -along : along;
    }

    private DgnMatrix RotationOf(V3 along)
    {
        V3 x = _x * along.X + _y * along.Y, up = _x * -along.Y + _y * along.X;
        if (x.Cross(up).Z < 0)
        {
            // The frame of the dimension is mirrored; its text is not.
            up = -up;
        }

        var z = x.Cross(up);
        return new DgnMatrix(x.X, up.X, z.X, x.Y, up.Y, z.Y, x.Z, up.Z, z.Z);
    }

    /// <summary>Puts a text at <paramref name="at"/> on a line along <paramref name="along"/>, above it for the reader or centred on it.</summary>
    private void Place(string text, V3 at, V3 along, bool measured)
    {
        var read = d.TextHorizontal ? Horizontal() : Readable(along);
        var rotation = RotationOf(read);
        var middle = World(at);
        if (!InLine(along))
        {
            middle += rotation.AxisY * (d.TextLift + d.TextHeight / 2);
        }

        Labels.Add(new Label(text, middle, rotation, measured));
    }

    /// <summary>Whether a text stands in the line instead of above it: when it says so, or when it is level and the line is not.</summary>
    private bool InLine(V3 along) => d.TextInline || d.TextHorizontal && Math.Abs(Horizontal().Cross(along).Z) > 0.1 * along.Length;

    private V3 Horizontal()
    {
        // The drawing's x axis seen in the plane of the dimension.
        var h = new V3(_x.X, _y.X, 0);
        return h.Length > 1e-6 ? h * (1 / h.Length) : Readable(new V3(1, 0, 0));
    }

    // ------------------------------------------------------------------------------------------------------------
    // Linear dimensions: a chain from point to point, or from the first point to every other one, side by side or stacked.

    private void Linear()
    {
        var count = d.Points.Length;
        var local = Array.ConvertAll(d.Points, p => Local(p.Position));
        var line = d.Points[0].Offset;
        var stacked = d.Kind == DgnDimension.LocateStacked;
        var single = d.Kind == DgnDimension.LocateSingle;
        var pitch = stacked && count > 2 ? Pitch(line, count) : 0;
        double LineOf(int point) => line + pitch * Math.Max(0, point - 1);
        for (var i = 0; i < count; i++)
        {
            if ((i == 0 ? d.LeftWitness : d.RightWitness) && !d.Points[i].NoWitness)
            {
                var y = i == 0 && stacked ? LineOf(count - 1) : LineOf(i);
                var way = Math.Sign(y - local[i].Y);
                var from = local[i].Y + way * d.WitnessOffset;
                if (way != 0 && (y - from) * way + d.WitnessExtension > 0)
                {
                    Stroke(new V3(local[i].X, from, 0), new V3(local[i].X, y + way * d.WitnessExtension, 0));
                }
            }
        }

        for (var i = 1; i < count; i++)
        {
            var from = stacked ? 0 : i - 1;
            double x0 = local[from].X, x1 = local[i].X, y = LineOf(i), length = Math.Abs(x1 - x0);
            var p = d.Points[i];
            var text = TextOf(p, Value(single ? Math.Abs(x1 - local[0].X) : length), out var measured);
            var width = text is null ? 0 : WidthOf(text);
            var along = new V3(x1 >= x0 ? 1 : -1, 0, 0);

            // Where a text that finds its own place went is told by its offset: before the start, behind the end, or in between.
            var outside = p.AutoText && (p.Offset < 0 || p.Offset >= length && p.Offset > 0 || p.Offset == 0 && !d.TerminatorsInside && width * Narrow > length);
            var tight = !d.TerminatorsInside && (outside || width * Narrow + 2 * d.MinLeader > length);
            var user = !p.AutoText && (p.Offset != 0 || p.TextOffset != 0);

            // The line, in two parts when the text stands in it.
            V3 a = new(x0, y, 0), b = new(x1, y, 0), middle = (a + b) * 0.5;
            var inLine = InLine(along) && text is not null && !user && !outside;
            var horizontal = d.TextHorizontal ? Horizontal() : along;
            var gap = (Math.Abs(horizontal.X) * width + Math.Abs(horizontal.Y) * d.TextHeight) / 2 + Math.Abs(d.TextMargin);
            if (tight)
            {
                Stroke(a - along * d.MinLeader, a);
                Stroke(b, b + along * d.MinLeader);
            }

            if (inLine && 2 * gap < length)
            {
                Stroke(a, middle - along * gap);
                Stroke(middle + along * gap, b);
            }
            else if (length > 0)
            {
                Stroke(a, b);
            }

            Terminator(i == 1 && d.First != 0 ? d.First : single && i > 1 ? 0 : d.Left, a, tight ? along : -along);
            Terminator(d.Right, b, tight ? -along : along);
            if (text is null)
            {
                continue;
            }

            if (user)
            {
                if (p.TextOffset != 0)
                {
                    // Moved off the line: the corner nearest to the start of the segment.
                    double sx = p.Offset < 0 ? -1 : 1, sy = p.TextOffset < 0 ? -1 : 1;
                    var at = a + along * (p.Offset + sx * width / 2) + new V3(0, p.TextOffset + sy * d.TextHeight / 2, 0);
                    Labels.Add(new Label(text, World(at), RotationOf(d.TextHorizontal ? Horizontal() : Readable(along)), measured));
                }
                else
                {
                    // Moved along the line: where the text and its margin begin.
                    Place(text, a + along * (p.Offset + d.TextMargin + width * Narrow / 2), along, measured);
                }
            }
            else if (!outside)
            {
                Place(text, middle, along, measured);
            }
            else
            {
                Place(text, p.Offset > 0 ? b + along * (d.MinLeader + width / 2) : a - along * (d.MinLeader + width / 2), along, measured);
            }
        }
    }

    /// <summary>
    /// The distance of stacked dimensions. The file states it as zero, "automatic", but the element's range shows it: the last line is two text heights
    /// under its top.
    /// </summary>
    private double Pitch(double line, int count)
    {
        var usual = 3 * d.TextHeight * (line < 0 ? -1 : 1);
        if (d.Range is not { } range || !(d.TextHeight > 0))
        {
            return usual;
        }

        double top = double.MinValue, bottom = double.MaxValue;
        for (var corner = 0; corner < 8; corner++)
        {
            var y = Local(new V3((corner & 1) == 0 ? range.Low.X : range.High.X, (corner & 2) == 0 ? range.Low.Y : range.High.Y, (corner & 4) == 0 ? range.Low.Z : range.High.Z)).Y;
            top = Math.Max(top, y);
            bottom = Math.Min(bottom, y);
        }

        var pitch = line < 0 ? (bottom + d.TextHeight / 2 - line) / (count - 2) : (top - d.TextLift - 1.5 * d.TextHeight - line) / (count - 2);
        return Math.Abs(pitch) >= d.TextHeight && Math.Abs(pitch) <= 10 * d.TextHeight && pitch < 0 == line < 0 ? pitch : usual;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Angles: the first point is the vertex, the others follow counter-clockwise.

    private bool Angular()
    {
        for (var i = 1; i + 1 < d.Points.Length; i++)
        {
            V3 a = Local(d.Points[i].Position), b = Local(d.Points[i + 1].Position);
            var radius = Local(d.Points[1].Position).Length + d.Points[1].Offset;
            if (!(a.Length > 0) || !(b.Length > 0) || !(radius > 0))
            {
                return i > 1;
            }

            double start = Math.Atan2(a.Y, a.X), sweep = Math.Atan2(b.Y, b.X) - start;
            sweep = sweep <= 1e-9 ? sweep + Math.Tau : sweep;
            V3 On(double angle, double r) => new(r * Math.Cos(angle), r * Math.Sin(angle), 0);
            var steps = Math.Clamp((int)(sweep / (Math.PI / 36)), 2, 72);
            var arc = new V3[steps + 1];
            for (var s = 0; s <= steps; s++)
            {
                arc[s] = On(start + sweep * s / steps, radius);
            }

            Stroke(arc);
            if (d.LeftWitness && i == 1)
            {
                Witness(a, On(start, 1));
            }

            if (d.RightWitness)
            {
                Witness(b, On(start + sweep, 1));
            }

            void Witness(V3 point, V3 outward)
            {
                double from = point.Length, way = Math.Sign(radius - from);
                if (way != 0)
                {
                    Stroke(outward * (from + way * d.WitnessOffset), outward * (radius + way * d.WitnessExtension));
                }
            }

            V3 startAlong = new(-Math.Sin(start), Math.Cos(start), 0), endAlong = new(-Math.Sin(start + sweep), Math.Cos(start + sweep), 0);
            Terminator(d.Left, arc[0], -startAlong);
            Terminator(d.Right, arc[^1], endAlong);

            // An arc size gives a length, whose circle the samples do not show.
            var value = d.Kind is 6 or 8 ? null : Math.Round(sweep * 180 / Math.PI, 2).ToString("0.##", CultureInfo.InvariantCulture) + "°";
            if (TextOf(d.Points[i + 1], value, out var measured) is { } text)
            {
                var mid = start + sweep / 2;
                Place(text, On(mid, radius), new V3(-Math.Sin(mid), Math.Cos(mid), 0), measured);
            }
        }

        return true;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Radius and diameter: the centre, the point on the circle the arrow touches, and the end of the leader.

    private bool Radial()
    {
        V3 rim = Local(d.Points[1].Position), end = Local(d.Points[2].Position), leader = end - rim;
        var radius = rim.Length;
        if (!(radius > 0) || !InRange(d.Points[1].Position))
        {
            // A dimension tied to an arc may keep points from before the arc was moved; its range tells.
            return false;
        }

        var along = leader.Length > 1e-9 * radius ? leader * (1 / leader.Length) : rim * (1 / radius);
        if (d.Kind is 17 or 18)
        {
            Stroke(V3.Zero, rim);
        }

        var diameter = d.Kind is 12 or 18;
        var value = Value(diameter ? 2 * radius : radius) is { } v ? (diameter ? "Ø" : "R") + v : null;
        var text = TextOf(d.Points[1], value, out var measured) ?? TextOf(d.Points[2], value, out measured);
        var width = text is null ? 0 : WidthOf(text);
        if (d.TextHorizontal)
        {
            // A short level piece leads from the end of the leader to the text.
            var level = Horizontal();
            var way = level.X * along.X + level.Y * along.Y < 0 ? -1 : 1;
            var knee = end + level * (way * d.MinLeader);
            Stroke(rim, end, knee);
            if (text is not null)
            {
                Labels.Add(new Label(text, World(knee + level * (way * (Math.Abs(d.TextMargin) + width / 2))), RotationOf(level), measured));
            }
        }
        else
        {
            Stroke(rim, end);
            if (text is not null)
            {
                Place(text, end - along * (width / 2), along, measured);
            }
        }

        Terminator(d.Left, rim, -along);
        return true;
    }
}
