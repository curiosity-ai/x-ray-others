using XRay.Pdf.Graphics;

namespace XRay.Visio.Internal;

/// <summary>
/// The arrowheads of [MS-VSDX] 2.4.4.20, drawn from the pictures there. The specification gives no measurements: the shapes and the sizes are
/// estimates.
/// </summary>
internal static class Arrows
{
    private static readonly double[] Sizes = [0.6, 0.8, 1, 1.3, 1.6, 2.6, 4];

    /// <summary>How far the line stops before its end, so that it does not show through the head.</summary>
    public static double Inset(int kind, int size, double weight)
    {
        var unit = Unit(size, weight);
        return unit * kind switch
        {
            2 or 15 => 0.45,
            4 or 5 or 6 or 16 or 18 => 0.9,
            17 => 0.8,
            8 or 19 => 0.55,
            13 or 14 => 1.4,
            10 or 42 or 20 or 41 => 0.35,
            11 or 21 => 0.35,
            22 => 1.8,
            30 => 0,
            31 or 32 or 33 or 35 or 36 or 37 => 0.7,
            34 or 38 => 2.5,
            39 or 40 => 1.8,
            _ => 0,
        };
    }

    /// <summary>Adds a head to the end of a line at a point; the direction points out of the line.</summary>
    public static void Draw(int kind, int size, double weight, Rgba colour, PathPoint tip, double dx, double dy, List<DrawItem> output)
    {
        var u = Unit(size, weight);

        // x runs back along the line from its end.
        var place = new Matrix(-dx * u, -dy * u, -dy * u, dx * u, tip.X, tip.Y);
        var filled = new PathData();
        var hollow = new PathData();
        var open = new PathData();
        switch (kind)
        {
            case 1:
                Chevron(0, 0.55, 0.6);
                break;
            case 2:
                Triangle(filled, 0, 0.5, 0.45);
                break;
            case 3:
                Chevron(0, 1.15, 0.55);
                break;
            case 4:
                Triangle(filled, 0, 1, 0.5);
                break;
            case 5:
                Notched(filled, 0.82);
                break;
            case 6:
                RoundBack(filled);
                break;
            case 7:
                CurvedOpen();
                break;
            case 8:
                Stealth(filled);
                break;
            case 9:
                Line(-0.4, -0.55, 0.4, 0.55);
                break;
            case 10:
                Circle(filled, 0, 0.36);
                break;
            case 11:
                Square(filled);
                break;
            case 12:
                Chevron(0, 1.6, 0.5);
                break;
            case 13:
                Triangle(filled, 0, 1.5, 0.5);
                break;
            case 14:
                Triangle(hollow, 0, 1.5, 0.5);
                break;
            case 15:
                Triangle(hollow, 0, 0.5, 0.45);
                break;
            case 16:
                Triangle(hollow, 0, 1, 0.5);
                break;
            case 17:
                Notched(hollow, 0.82);
                break;
            case 18:
                RoundBack(hollow);
                break;
            case 19:
                Stealth(hollow);
                break;
            case 20:
                Circle(hollow, 0, 0.36);
                break;
            case 21:
                Square(hollow);
                break;
            case 22:
                Diamond(0);
                break;
            case 23:
                Line(0.3, -0.5, 1.2, 0.5);
                break;
            case 24:
                Bars(0.8, 1);
                break;
            case 25:
                Bars(0.7, 2);
                break;
            case 26:
                Bars(0.6, 3);
                break;
            case 27:
                Foot(0);
                break;
            case 28:
                Foot(0);
                Bars(1.1, 1);
                break;
            case 29:
                Foot(0);
                Circle(hollow, 1.26, 0.36);
                break;
            case 30:
                Bars(0.4, 1);
                Circle(hollow, 1.1, 0.36);
                break;
            case 31 or 32 or 33:
                Circle(hollow, 0.36, 0.36);
                Bars(1.05, kind - 30);
                break;
            case 34:
                Circle(hollow, 0.36, 0.36);
                Diamond(0.72);
                break;
            case 35 or 36 or 37:
                Circle(filled, 0.36, 0.36);
                Bars(1.05, kind - 34);
                break;
            case 38:
                Circle(filled, 0.36, 0.36);
                Diamond(0.72);
                break;
            case 39:
                Triangle(filled, 0, 1, 0.5);
                Triangle(filled, 0.95, 1, 0.5);
                break;
            case 40:
                Triangle(hollow, 0, 1, 0.5);
                Triangle(hollow, 0.95, 1, 0.5);
                break;
            case 41:
                Circle(hollow, 0, 0.36);
                break;
            case 42:
                Circle(filled, 0, 0.36);
                break;
            case 43:
                Chevron(0, 1.15, 0.55);
                Chevron(0.85, 1.15, 0.55);
                break;
            case 44:
                Chevron(0, 1.15, 0.55);
                Bars(1.5, 1);
                break;
            case 45:
                Chevron(0, 1.15, 0.55);
                Chevron(0.85, 1.15, 0.55);
                Bars(2.35, 1);
                break;
            default:
                Triangle(filled, 0, 1, 0.5);
                break;
        }

        var stroke = new Stroke(colour, Math.Max(weight, 0.25), Cap.Round, null);
        if (!filled.IsEmpty)
        {
            output.Add(new PathItem(filled.Transform(place), new SolidPaint(colour), null, evenOdd: false));
        }

        if (!hollow.IsEmpty)
        {
            output.Add(new PathItem(hollow.Transform(place), null, stroke));
        }

        if (!open.IsEmpty)
        {
            output.Add(new PathItem(open.Transform(place), null, stroke));
        }

        void Line(double x0, double y0, double x1, double y1)
        {
            open.MoveTo(x0, y0);
            open.LineTo(x1, y1);
        }

        void Chevron(double x, double length, double half)
        {
            open.MoveTo(x + length, -half);
            open.LineTo(x, 0);
            open.LineTo(x + length, half);
        }

        void Foot(double x)
        {
            open.MoveTo(x, -0.5);
            open.LineTo(x + 0.95, 0);
            open.LineTo(x, 0.5);
        }

        void Bars(double x, int count)
        {
            for (var i = 0; i < count; i++)
            {
                Line(x + (i * 0.36), -0.45, x + (i * 0.36), 0.45);
            }
        }

        void CurvedOpen()
        {
            open.MoveTo(1.05, -0.6);
            open.CurveTo(0.8, -0.25, 0.4, -0.05, 0, 0);
            open.CurveTo(0.4, 0.05, 0.8, 0.25, 1.05, 0.6);
        }

        void Diamond(double x)
        {
            hollow.MoveTo(x, 0);
            hollow.LineTo(x + 0.95, -0.55);
            hollow.LineTo(x + 1.9, 0);
            hollow.LineTo(x + 0.95, 0.55);
            hollow.Close();
        }

        static void Triangle(PathData path, double x, double length, double half)
        {
            path.MoveTo(x, 0);
            path.LineTo(x + length, -half);
            path.LineTo(x + length, half);
            path.Close();
        }

        static void Notched(PathData path, double notch)
        {
            path.MoveTo(0, 0);
            path.LineTo(1, -0.5);
            path.CurveTo(notch - 0.05, -0.2, notch - 0.05, 0.2, 1, 0.5);
            path.Close();
        }

        static void RoundBack(PathData path)
        {
            path.MoveTo(0, 0);
            path.LineTo(0.95, -0.5);
            path.CurveTo(1.15, -0.2, 1.15, 0.2, 0.95, 0.5);
            path.Close();
        }

        static void Stealth(PathData path)
        {
            path.MoveTo(0, 0);
            path.CurveTo(0.45, -0.1, 0.75, -0.3, 0.95, -0.5);
            path.CurveTo(0.6, -0.2, 0.6, 0.2, 0.95, 0.5);
            path.CurveTo(0.75, 0.3, 0.45, 0.1, 0, 0);
            path.Close();
        }

        static void Circle(PathData path, double x, double r) => path.Append(PathData.Ellipse(new Matrix(r, 0, 0, r, x, 0)), Matrix.Identity);

        static void Square(PathData path) => path.Append(PathData.Rectangle(-0.36, -0.36, 0.72, 0.72), Matrix.Identity);
    }

    /// <summary>The length of the plain triangle in points.</summary>
    private static double Unit(int size, double weight) => (4 + (3 * weight)) * Sizes[Math.Clamp(size, 0, Sizes.Length - 1)];
}
