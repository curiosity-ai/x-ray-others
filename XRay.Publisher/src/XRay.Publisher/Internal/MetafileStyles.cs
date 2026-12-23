using XRay.Pdf.Graphics;

namespace XRay.Publisher.Internal;

/// <summary>Dashes, hatches and rounded corners of metafiles.</summary>
internal static class MetafileStyles
{
    /// <summary>The dashes and gaps of a pen style ([MS-WMF] 2.1.1.23); null for a solid line.</summary>
    public static double[]? Dashes(int style, double width)
    {
        width = Math.Max(width, 0.5);
        double dash = 6 * width, gap = 4 * width;
        return style switch
        {
            1 => [dash, gap],
            2 => [width, gap],
            3 => [dash, gap, width, gap],
            4 => [dash, gap, width, gap, width, gap],
            _ => null,
        };
    }

    /// <summary>The tile of a hatch style ([MS-WMF] 2.1.1.12).</summary>
    public static TilePaint? Hatch(int hatch, Rgba foreground, Rgba background)
    {
        const double S = 6;
        if (hatch is < 0 or > 5)
        {
            return null;
        }

        var lines = new PathData();
        if (hatch is 0 or 4)
        {
            Line(0, S / 2, S, S / 2);
        }

        if (hatch is 1 or 4)
        {
            Line(S / 2, 0, S / 2, S);
        }

        // The pieces over the corners belong to the neighbouring tiles.
        for (var i = -1; i <= 1; i++)
        {
            if (hatch is 2 or 5)
            {
                Line(-S, (i - 1) * S, 2 * S, (i + 2) * S);
            }

            if (hatch is 3 or 5)
            {
                Line(-S, (i + 2) * S, 2 * S, (i - 1) * S);
            }
        }

        return new TilePaint(S, lines, 0.6, new PathData(), foreground, background);

        void Line(double x1, double y1, double x2, double y2)
        {
            lines.MoveTo(x1, y1);
            lines.LineTo(x2, y2);
        }
    }

    /// <summary>A rectangle whose corners are quarters of an ellipse.</summary>
    public static PathData Rounded(double x0, double y0, double x1, double y1, double rx, double ry)
    {
        const double Inner = 1 - 0.5522847498;
        (x0, x1, y0, y1) = (Math.Min(x0, x1), Math.Max(x0, x1), Math.Min(y0, y1), Math.Max(y0, y1));
        (rx, ry) = (Math.Min(rx, (x1 - x0) / 2), Math.Min(ry, (y1 - y0) / 2));
        double cx = rx * Inner, cy = ry * Inner;
        var path = new PathData();
        path.MoveTo(x0 + rx, y0);
        path.LineTo(x1 - rx, y0);
        path.CurveTo(x1 - cx, y0, x1, y0 + cy, x1, y0 + ry);
        path.LineTo(x1, y1 - ry);
        path.CurveTo(x1, y1 - cy, x1 - cx, y1, x1 - rx, y1);
        path.LineTo(x0 + rx, y1);
        path.CurveTo(x0 + cx, y1, x0, y1 - cy, x0, y1 - ry);
        path.LineTo(x0, y0 + ry);
        path.CurveTo(x0, y0 + cy, x0 + cx, y0, x0 + rx, y0);
        path.Close();
        return path;
    }
}
