/* This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 *
 * Derived from libmspub (https://git.libreoffice.org/libmspub), src/lib/MSPUBCollector.cpp and PolygonUtils.cpp.
 */

using XRay.Pdf.Graphics;
using XRay.Publisher.Internal;

namespace XRay.Publisher.Mspub;

/// <summary>An outline as OfficeArt describes it: points, commands, and calculations that both may use.</summary>
internal sealed class ShapeDefinition
{
    public int Left { get; init; }

    public int Top { get; init; }

    public int Right { get; init; } = 21600;

    public int Bottom { get; init; } = 21600;

    /// <summary>Bits for the adjustments that have 16 bits after the point.</summary>
    public int FixedAdjusts { get; init; }

    /// <summary>x and y in turn. A number with the top bit set names a calculation.</summary>
    public int[] Vertices { get; init; } = [];

    /// <summary>The commands; without any the points make a polygon.</summary>
    public ushort[] Segments { get; init; } = [];

    /// <summary>Whether the polygon or curve without commands is open, and whether it is a curve.</summary>
    public (bool IsOpen, bool IsCurve) Simple { get; init; }

    /// <summary>Operation and three arguments in turn.</summary>
    public int[] Guides { get; init; } = [];

    public int[] Adjusts { get; init; } = [];

    /// <summary>Whether angles are degrees; otherwise they have 16 bits after the point.</summary>
    public bool UsesDegrees { get; init; }
}

/// <summary>Turns a shape's definition into paths.</summary>
internal sealed class ShapeGeometry
{
    private readonly ShapeDefinition _shape;
    private readonly Func<int, int?> _adjust;
    private readonly double _width;
    private readonly double _height;
    private readonly double[] _values;
    private readonly byte[] _states;
    private readonly double _degree;

    private ShapeGeometry(ShapeDefinition shape, Func<int, int?> adjust, double width, double height)
    {
        (_shape, _adjust, _width, _height) = (shape, adjust, width, height);
        _values = new double[shape.Guides.Length / 4];
        _states = new byte[_values.Length];
        _degree = Math.PI / 180 / (shape.UsesDegrees ? 1 : 65536);
    }

    /// <summary>The outline of a shape in a frame of the given size.</summary>
    /// <param name="shape">What it looks like.</param>
    /// <param name="adjust">The adjustments of the object, null where it has none.</param>
    /// <param name="width">The width of the frame.</param>
    /// <param name="height">Its height.</param>
    public static List<OutlinePart> Outline(ShapeDefinition shape, Func<int, int?> adjust, double width, double height) =>
        new ShapeGeometry(shape, adjust, width, height).Outline();

    private List<OutlinePart> Outline()
    {
        for (var i = 0; i < _values.Length; i++)
        {
            Guide(i, 0);
        }

        var result = new List<OutlinePart>();
        var path = new PathData();
        bool isFilled = true, isStroked = true, isOpen = false;
        var count = _shape.Vertices.Length / 2;
        var next = 0;
        PathPoint last = default;
        if (_shape.Segments.Length == 0)
        {
            Move();
            while (next < count)
            {
                if (!_shape.Simple.IsCurve)
                {
                    Line();
                }
                else if (!Curve())
                {
                    break;
                }
            }

            if (!_shape.Simple.IsOpen)
            {
                path.Close();
            }

            End();
            return result;
        }

        foreach (var segment in _shape.Segments)
        {
            int kind = segment >> 13, code = (segment >> 8) & 0x1F, repeat = kind == 5 ? segment & 0xFF : segment & 0x1FFF;
            switch (kind)
            {
                case 0:
                case 5 when code is 12 or 14:
                    for (var i = 0; i < repeat && next < count; i++)
                    {
                        Line();
                    }

                    break;
                case 1:
                case 5 when code is 13 or 15 or 19:
                    for (var i = 0; i < repeat && Curve(); i++)
                    {
                    }

                    break;
                case 2:
                    Move();
                    break;
                case 3:
                    if (isOpen)
                    {
                        path.Close();
                        isOpen = false;
                    }

                    break;
                case 4:
                    End();
                    break;
                case 5 when code == 2:
                    for (var i = 0; i < repeat / 3 && next + 3 <= count; i++, next += 3)
                    {
                        PathPoint middle = Point(next), radius = new(Scale(Value(next + 1, 0), _width, _shape.Right - (double)_shape.Left), Scale(Value(next + 1, 1), _height, _shape.Bottom - (double)_shape.Top));
                        double start = Value(next + 2, 0) * _degree, sweep = Value(next + 2, 1) * _degree;
                        Arc(middle, radius, start, _shape.UsesDegrees ? sweep - start : sweep, false);
                    }

                    break;
                case 5 when code is >= 3 and <= 6:
                    for (var i = 0; i < repeat / 4 && next + 4 <= count; i++, next += 4)
                    {
                        PathPoint a = Point(next), b = Point(next + 1), from = Point(next + 2), to = Point(next + 3);
                        PathPoint middle = new((a.X + b.X) / 2, (a.Y + b.Y) / 2), radius = new(Math.Abs(a.X - b.X) / 2, Math.Abs(a.Y - b.Y) / 2);
                        if (!(radius.X > 0) || !(radius.Y > 0))
                        {
                            continue;
                        }

                        // The points give directions from the middle; y runs down, so that a growing angle turns clockwise.
                        double start = Math.Atan2((from.Y - middle.Y) / radius.Y, (from.X - middle.X) / radius.X);
                        var sweep = Math.Atan2((to.Y - middle.Y) / radius.Y, (to.X - middle.X) / radius.X) - start;
                        sweep = code >= 5 ? (sweep <= 0 ? sweep + Math.Tau : sweep) : sweep >= 0 ? sweep - Math.Tau : sweep;
                        Arc(middle, radius, start, sweep, code is 3 or 5);
                    }

                    break;
                case 5 when code is 7 or 8:
                    var isHorizontal = code == 7;
                    for (var i = 0; i < repeat && next < count; i++, next++)
                    {
                        // A quarter of an ellipse that leaves along x or along y; the ones that follow take turns.
                        var to = Point(next);
                        const double K = 0.5522847498307936;
                        double dx = (to.X - last.X) * K, dy = (to.Y - last.Y) * K;
                        if (isHorizontal)
                        {
                            path.CurveTo(last.X + dx, last.Y, to.X, to.Y - dy, to.X, to.Y);
                        }
                        else
                        {
                            path.CurveTo(last.X, last.Y + dy, to.X - dx, to.Y, to.X, to.Y);
                        }

                        (last, isOpen, isHorizontal) = (to, true, !isHorizontal);
                    }

                    break;
                case 5 when code == 10:
                    isFilled = false;
                    break;
                case 5 when code == 11:
                    isStroked = false;
                    break;
            }
        }

        End();
        return result;

        void Move()
        {
            if (next < count)
            {
                last = Point(next++);
                path.MoveTo(last.X, last.Y);
                isOpen = false;
            }
        }

        void Line()
        {
            Begin();
            last = Point(next++);
            path.LineTo(last.X, last.Y);
        }

        bool Curve()
        {
            if (next + 3 > count)
            {
                return false;
            }

            Begin();
            PathPoint a = Point(next), b = Point(next + 1);
            last = Point(next + 2);
            path.CurveTo(a.X, a.Y, b.X, b.Y, last.X, last.Y);
            next += 3;
            return true;
        }

        void Begin()
        {
            if (path.Ops.Count == 0 || path.Ops[^1] == PathOp.Close)
            {
                path.MoveTo(last.X, last.Y);
            }

            isOpen = true;
        }

        void End()
        {
            if (!path.IsEmpty)
            {
                result.Add(new OutlinePart(path, isFilled, isStroked));
            }

            (path, isFilled, isStroked, isOpen) = (new PathData(), true, true, false);
        }

        void Arc(PathPoint middle, PathPoint radius, double start, double sweep, bool connects)
        {
            var from = At(start);
            if (connects && path.Ops.Count > 0)
            {
                path.LineTo(from.X, from.Y);
            }
            else
            {
                path.MoveTo(from.X, from.Y);
            }

            sweep = double.IsFinite(sweep) ? Math.Clamp(sweep, -Math.Tau, Math.Tau) : 0;
            var steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 2) - 1e-9));
            var step = sweep / steps;
            var k = 4.0 / 3 * Math.Tan(step / 4);
            for (var i = 0; i < steps; i++)
            {
                double a = start + (i * step), b = a + step;
                PathPoint p = At(a), q = At(b);
                path.CurveTo(p.X - (k * radius.X * Math.Sin(a)), p.Y + (k * radius.Y * Math.Cos(a)), q.X + (k * radius.X * Math.Sin(b)), q.Y - (k * radius.Y * Math.Cos(b)), q.X, q.Y);
                last = q;
            }

            isOpen = true;

            PathPoint At(double angle) => new(middle.X + (radius.X * Math.Cos(angle)), middle.Y + (radius.Y * Math.Sin(angle)));
        }
    }

    private PathPoint Point(int index) => new(
        Scale(Value(index, 0) - _shape.Left, _width, _shape.Right - (double)_shape.Left),
        Scale(Value(index, 1) - _shape.Top, _height, _shape.Bottom - (double)_shape.Top));

    private static double Scale(double value, double size, double space)
    {
        value = space == 0 ? 0 : value * size / space;
        return double.IsFinite(value) ? Math.Clamp(value, -1e6, 1e6) : 0;
    }

    private double Value(int index, int part)
    {
        var value = _shape.Vertices[(index * 2) + part];
        return (value & 0xFFFF0000) == 0x80000000 ? Guide(value & 0xFFFF, 0) : value;
    }

    private double Guide(int index, int depth)
    {
        // Calculations use earlier ones, as a rule. One that uses itself counts as 0.
        if (index >= _values.Length || depth > 40 || _states[index] == 1)
        {
            return 0;
        }

        if (_states[index] == 2)
        {
            return _values[index];
        }

        _states[index] = 1;
        var operation = _shape.Guides[index * 4];
        double Argument(int part)
        {
            var value = _shape.Guides[(index * 4) + 1 + part];
            return (operation & (0x2000 << part)) == 0 ? value : Special(value, depth);
        }

        double a = Argument(0), b = Argument(1), c = Argument(2);
        const double Middle = 10800;
        var (sin, cos) = Math.SinCos(c * _degree);
        var result = (operation & 0xFF) switch
        {
            0 or 14 when _shape.UsesDegrees || (operation & 0xFF) == 0 => a + b - c,
            1 => a * b / (c == 0 ? 1 : c),
            2 => (a + b) / 2,
            3 => Math.Abs(a),
            4 => Math.Min(a, b),
            5 => Math.Max(a, b),
            6 => (_shape.UsesDegrees ? a != 0 : a > 0) ? b : c,
            7 => _shape.UsesDegrees ? Math.Sqrt(a * b * c) : Math.Sqrt((a * a) + (b * b) + (c * c)),
            8 => Math.Atan2(b, a) / _degree,
            9 => a * Math.Sin(b * _degree),
            10 => a * Math.Cos(b * _degree),
            11 => a * Math.Cos(Math.Atan2(c, b)),
            12 => a * Math.Sin(Math.Atan2(c, b)),
            13 => Math.Sqrt(a),
            14 => a + (b * 65536) + (c * 65536),
            15 => c * Math.Sqrt(1 - (a / b * (a / b))),
            16 => a * Math.Tan(b * _degree),
            0x80 => Math.Sqrt((c * c) - (a * a)),
            0x81 => (cos * (a - Middle)) + (sin * (b - Middle)) + Middle,
            0x82 => (cos * (b - Middle)) - (sin * (a - Middle)) + Middle,
            _ => 0,
        };
        result = double.IsFinite(result) ? result : 0;
        (_values[index], _states[index]) = (result, 2);
        return result;
    }

    private double Special(int name, int depth)
    {
        switch (name)
        {
            case >= 0x147 and <= 0x150:
                var index = name - 0x147;
                var value = _adjust(index) ?? (index < _shape.Adjusts.Length ? _shape.Adjusts[index] : 0);
                return (_shape.FixedAdjusts >> index & 1) != 0 ? value >> 16 : value;
            case 0x600:
                return _height > 0 ? _width / _height : 0;
            case 0x140:
                return _shape.UsesDegrees ? 0 : (_shape.Left + (double)_shape.Right) / 2;
            case 0x141:
                return _shape.UsesDegrees ? 0 : (_shape.Top + (double)_shape.Bottom) / 2;
            case 0x142:
                return _shape.Right - (double)_shape.Left;
            case 0x143:
                return _shape.Bottom - (double)_shape.Top;
            case >= 0x400 and < 0x480:
                return Guide(name - 0x400, depth + 1);
            case 0x4FC:
                return _width * 12700;
            case 0x4FD:
                return _height * 12700;
            case 0x4FE:
                return _width * 6350;
            case 0x4FF:
                return _height * 6350;
            default:
                return 0;
        }
    }
}
