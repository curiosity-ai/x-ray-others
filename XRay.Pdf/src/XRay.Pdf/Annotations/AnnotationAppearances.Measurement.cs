using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Annotations;

/// <summary>
/// The text a line shows as its caption (§12.5.6.7, <c>Cap</c>) and the measurement a polyline or polygon dimension shows
/// (§12.5.6.9, <c>IT</c> <c>PolyLineDimension</c> and <c>PolygonDimension</c>), drawn into the generated appearance.
/// </summary>
internal static partial class AnnotationAppearances
{
    /// <summary>The size of a caption or a measurement label, in points.</summary>
    internal const double LabelSize = 9;

    private static readonly CosName PolyLineDimension = new("PolyLineDimension");
    private static readonly CosName PolygonDimension = new("PolygonDimension");

    /// <summary>
    /// The text a line, polyline or polygon shows with its stroke, and where: a line's <c>Contents</c> when <c>Cap</c> is true, centred
    /// on the line (inline, with a gap in the line, or on top for <c>CP</c> <c>Top</c> and for a line too short for its text), moved
    /// by <c>CO</c>, and turned to read left to right; a dimension polyline's or polygon's <c>Contents</c>, level, at the middle of the
    /// path or the polygon's centroid. <see langword="null"/> when there is none or no font can show it.
    /// </summary>
    private static Label? MeasureLabel(PdfAnnotation annotation, double width)
    {
        string? text;
        switch (annotation)
        {
            case PdfLineAnnotation line when line.HasCaption:
                text = line.Contents;
                break;
            case PdfPolygonAnnotation polygon when PolygonDimension.Equals(polygon.Intent):
                text = polygon.Contents;
                break;
            case PdfPolyLineAnnotation polyline when PolyLineDimension.Equals(polyline.Intent):
                text = polyline.Contents;
                break;
            default:
                return null;
        }

        text = text?.ReplaceLineEndings(" ").Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        PdfCanvasFont font;
        try
        {
            font = TextFont(annotation.Document, Standard14Font.Helvetica, text);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        double size = LabelSize;
        double textWidth = font.MeasureWidth(text, size);
        double cap = (font.CapHeight > 0 ? font.CapHeight : 718) / 1000 * size;
        double descent = Math.Abs(font.Descent) / 1000 * size;
        switch (annotation)
        {
            case PdfLineAnnotation line:
                {
                    PathPoint a = line.Start, b = line.End;
                    double dx = b.X - a.X, dy = b.Y - a.Y;
                    double length = Math.Sqrt((dx * dx) + (dy * dy));
                    (double ux, double uy) = length > 0 ? (dx / length, dy / length) : (1.0, 0.0);
                    if (ux < -1e-9 || (Math.Abs(ux) <= 1e-9 && uy < 0))
                    {
                        // The text reads left to right (or bottom to top on a vertical line) whichever way the line was drawn.
                        (ux, uy) = (-ux, -uy);
                    }

                    (double nx, double ny) = (-uy, ux);
                    bool inline = line.CaptionPosition == PdfLineCaptionPosition.Inline && length >= textWidth + 8;
                    PathPoint offset = line.CaptionOffset;
                    double mx = ((a.X + b.X) / 2) + (ux * offset.X) + (nx * offset.Y);
                    double my = ((a.Y + b.Y) / 2) + (uy * offset.X) + (ny * offset.Y);
                    double lift = inline ? -cap / 2 : (width / 2) + 2 + descent;
                    double ox = mx - (ux * textWidth / 2) + (nx * lift), oy = my - (uy * textWidth / 2) + (ny * lift);
                    return new Label(text, font, size, new Matrix(ux, uy, -uy, ux, ox, oy), textWidth, cap, descent, inline ? textWidth + 4 : 0);
                }

            case PdfPolygonAnnotation polygon:
                {
                    PathPoint center = Centroid(polygon.Vertices);
                    return Level(text, font, size, textWidth, cap, descent, center.X - (textWidth / 2), center.Y - (cap / 2));
                }

            default:
                {
                    PathPoint middle = Midway(((PdfPolyLineAnnotation)annotation).Vertices);
                    return Level(text, font, size, textWidth, cap, descent, middle.X - (textWidth / 2), middle.Y + (width / 2) + 2 + descent);
                }
        }
    }

    private static Label Level(string text, PdfCanvasFont font, double size, double width, double cap, double descent, double x, double y) =>
        new(text, font, size, new Matrix(1, 0, 0, 1, x, y), width, cap, descent, Gap: 0);

    /// <summary>The area centroid of a polygon, or the mean of its vertices when it has no area.</summary>
    private static PathPoint Centroid(IReadOnlyList<PathPoint> points)
    {
        if (points.Count == 0)
        {
            return default;
        }

        double twice = 0, cx = 0, cy = 0, sx = 0, sy = 0;
        for (int i = 0; i < points.Count; i++)
        {
            PathPoint p = points[i], q = points[(i + 1) % points.Count];
            double cross = (p.X * q.Y) - (q.X * p.Y);
            twice += cross;
            cx += (p.X + q.X) * cross;
            cy += (p.Y + q.Y) * cross;
            sx += p.X;
            sy += p.Y;
        }

        return Math.Abs(twice) > 1e-9 ? new PathPoint(cx / (3 * twice), cy / (3 * twice)) : new PathPoint(sx / points.Count, sy / points.Count);
    }

    /// <summary>The point halfway along a path.</summary>
    private static PathPoint Midway(IReadOnlyList<PathPoint> points)
    {
        if (points.Count == 0)
        {
            return default;
        }

        double total = 0;
        for (int i = 1; i < points.Count; i++)
        {
            total += Math.Sqrt(Square(points[i].X - points[i - 1].X) + Square(points[i].Y - points[i - 1].Y));
        }

        double remaining = total / 2;
        for (int i = 1; i < points.Count; i++)
        {
            double segment = Math.Sqrt(Square(points[i].X - points[i - 1].X) + Square(points[i].Y - points[i - 1].Y));
            if (segment >= remaining && segment > 0)
            {
                double t = remaining / segment;
                return new PathPoint(points[i - 1].X + (t * (points[i].X - points[i - 1].X)), points[i - 1].Y + (t * (points[i].Y - points[i - 1].Y)));
            }

            remaining -= segment;
        }

        return points[^1];
    }

    private static double Square(double value) => value * value;

    /// <summary>The corners of a label's box (from its descent to its cap height, one point of margin), in default user space.</summary>
    private static PathPoint[] Corners(Label label)
    {
        Matrix m = label.TextMatrix;
        double bottom = -label.Descent - 1, top = label.Cap + 1, left = -1, right = label.Width + 1;
        return
        [
            new((m.A * left) + (m.C * bottom) + m.E, (m.B * left) + (m.D * bottom) + m.F),
            new((m.A * right) + (m.C * bottom) + m.E, (m.B * right) + (m.D * bottom) + m.F),
            new((m.A * right) + (m.C * top) + m.E, (m.B * right) + (m.D * top) + m.F),
            new((m.A * left) + (m.C * top) + m.E, (m.B * left) + (m.D * top) + m.F),
        ];
    }

    /// <summary>A line, with a gap for an inline caption.</summary>
    private static void DrawLine(PdfCanvas canvas, PdfLineAnnotation line, Label? label, double width, PdfDeviceColor? stroke)
    {
        PathPoint a = line.Start, b = line.End;
        if (label is not { Gap: > 0 } inline)
        {
            DrawPath(canvas, [a, b], close: false, width, stroke, fill: null, round: false);
            return;
        }

        // The gap is centred on the caption: the caption's centre along the line, from the start.
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double length = Math.Sqrt((dx * dx) + (dy * dy));
        Matrix m = inline.TextMatrix;
        double cx = m.E + (m.A * inline.Width / 2), cy = m.F + (m.B * inline.Width / 2);
        double along = Math.Clamp((((cx - a.X) * dx) + ((cy - a.Y) * dy)) / length, 0, length);
        double first = Math.Max(0, along - (inline.Gap / 2)), second = Math.Min(length, along + (inline.Gap / 2));
        double ux = dx / length, uy = dy / length;
        if (first > 0)
        {
            DrawPath(canvas, [a, new PathPoint(a.X + (ux * first), a.Y + (uy * first))], close: false, width, stroke, fill: null, round: false);
        }

        if (second < length)
        {
            DrawPath(canvas, [new PathPoint(a.X + (ux * second), a.Y + (uy * second)), b], close: false, width, stroke, fill: null, round: false);
        }
    }

    private static void DrawLabel(PdfCanvas canvas, Label label, PdfDeviceColor? stroke)
    {
        canvas.SaveState();
        canvas.SetFillColor(stroke is null ? PdfColor.FromGray(0) : ToColor(stroke));
        canvas.BeginText();
        canvas.SetFont(label.Font, label.Size);
        canvas.SetTextMatrix(label.TextMatrix);
        canvas.ShowText(label.Text);
        canvas.EndText();
        canvas.RestoreState();
    }

    /// <summary>A caption or a measurement label: its text and font, the text matrix of its baseline origin, and its extent.</summary>
    private sealed record Label(string Text, PdfCanvasFont Font, double Size, Matrix TextMatrix, double Width, double Cap, double Descent, double Gap);
}
