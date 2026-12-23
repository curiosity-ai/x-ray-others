using XRay.Pdf.Graphics;

namespace XRay.Visio.Internal;

/// <summary>Line patterns ([MS-VSDX] 2.4.4.180) and fill patterns (2.4.4.142), measured on the pictures there.</summary>
internal static class Patterns
{
    /// <summary>The dashes and gaps of a line pattern in points; null for a solid line.</summary>
    public static double[]? Dashes(int pattern, double weight)
    {
        if (pattern is < 2 or > 23)
        {
            return null;
        }

        weight = Math.Max(weight, 0.5);
        if (pattern == 23)
        {
            return [2 * weight, weight];
        }

        // Three sets of the same seven: normal, half the size, twice the size.
        var set = (pattern - 2) / 7;
        var factor = set switch { 0 => 1.0, 1 => 0.5, _ => 2.0 };
        double dash = 6 * factor, gap = 4 * factor, dot = 1, wide = 16 * factor;
        double[] lengths = ((pattern - 2) % 7) switch
        {
            0 => [dash, gap],
            1 => [dot, gap],
            2 => [dash, gap, dot, gap],
            3 => [dash, gap, dot, gap, dot, gap],
            4 => [dash, gap, dash, gap, dot, gap],
            5 => [wide, gap, dash, gap],
            _ => [wide, gap, dash, gap, dash, gap],
        };
        for (var i = 0; i < lengths.Length; i++)
        {
            lengths[i] *= weight;
        }

        return lengths;
    }

    /// <summary>The tile of the fill patterns 2 to 24.</summary>
    public static TilePaint? Tile(int pattern, Rgba foreground, Rgba background)
    {
        var lines = new PathData();
        var dots = new PathData();
        double size = 6, weight = 0.6;
        switch (pattern)
        {
            case 2:
                Rising(size);
                break;
            case 3:
                Grid(size);
                break;
            case 4:
                Rising(size);
                Falling(size);
                break;
            case 5:
                Falling(size);
                break;
            case 6:
                Horizontal(size);
                break;
            case 7:
                Vertical(size);
                break;
            case 8:
                size = 1.5;
                Dots(0.75);
                break;
            case 9:
                size = 2;
                Dots(0.75);
                break;
            case 10:
                size = 3;
                Dots(0.75);
                break;
            case 11:
                size = 4;
                Dots(0.75);
                break;
            case 12:
                size = 6;
                Dots(0.75);
                break;
            case 13:
                weight = 2;
                Horizontal(size);
                break;
            case 14:
                weight = 2;
                Vertical(size);
                break;
            case 15:
                weight = 1.8;
                Falling(size);
                break;
            case 16:
                weight = 1.8;
                Rising(size);
                break;
            case 17:
                size = 3;
                dots.Append(PathData.Rectangle(0, 0, 1.5, 1.5), Matrix.Identity);
                dots.Append(PathData.Rectangle(1.5, 1.5, 1.5, 1.5), Matrix.Identity);
                break;
            case 18:
                size = 3;
                weight = 0.9;
                Rising(size);
                Falling(size);
                break;
            case 19:
                size = 3;
                Horizontal(size);
                break;
            case 20:
                size = 3;
                Vertical(size);
                break;
            case 21:
                size = 3;
                Falling(size);
                break;
            case 22:
                size = 3;
                Rising(size);
                break;
            case 23:
                size = 3;
                Grid(size);
                break;
            case 24:
                size = 3;
                Rising(size);
                Falling(size);
                break;
            default:
                return null;
        }

        return new TilePaint(size, lines, weight, dots, foreground, background);

        void Horizontal(double s)
        {
            lines.MoveTo(0, s / 2);
            lines.LineTo(s, s / 2);
        }

        void Vertical(double s)
        {
            lines.MoveTo(s / 2, 0);
            lines.LineTo(s / 2, s);
        }

        void Grid(double s)
        {
            Horizontal(s);
            Vertical(s);
        }

        // The pieces over the corners belong to the neighbouring tiles.
        void Rising(double s)
        {
            lines.MoveTo(-s, s);
            lines.LineTo(s, -s);
            lines.MoveTo(-s, 2 * s);
            lines.LineTo(2 * s, -s);
            lines.MoveTo(0, 2 * s);
            lines.LineTo(2 * s, 0);
        }

        void Falling(double s)
        {
            lines.MoveTo(0, -s);
            lines.LineTo(2 * s, s);
            lines.MoveTo(-s, -s);
            lines.LineTo(2 * s, 2 * s);
            lines.MoveTo(-s, 0);
            lines.LineTo(s, 2 * s);
        }

        void Dots(double d)
        {
            dots.Append(PathData.Rectangle(0, 0, d, d), Matrix.Identity);
            if (size >= 3)
            {
                dots.Append(PathData.Rectangle(size / 2, size / 2, d, d), Matrix.Identity);
            }
        }
    }
}
