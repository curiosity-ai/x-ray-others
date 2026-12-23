using XRay.Pdf.Graphics;

namespace XRay.Visio.Internal;

internal enum PathOp : byte
{
    Move,
    Line,
    Curve,
    Close,
}

/// <summary>A path of lines and cubic curves.</summary>
internal sealed class PathData
{
    public List<PathOp> Ops { get; } = [];

    public List<PathPoint> Points { get; } = [];

    public bool IsEmpty => Points.Count < 2;

    public void MoveTo(double x, double y) => Add(PathOp.Move, x, y);

    public void LineTo(double x, double y) => Add(PathOp.Line, x, y);

    public void CurveTo(double x1, double y1, double x2, double y2, double x, double y)
    {
        Ops.Add(PathOp.Curve);
        Points.Add(new PathPoint(x1, y1));
        Points.Add(new PathPoint(x2, y2));
        Points.Add(new PathPoint(x, y));
    }

    public void Close() => Ops.Add(PathOp.Close);

    public static PathData Rectangle(double x, double y, double width, double height)
    {
        var path = new PathData();
        path.MoveTo(x, y);
        path.LineTo(x + width, y);
        path.LineTo(x + width, y + height);
        path.LineTo(x, y + height);
        path.Close();
        return path;
    }

    /// <summary>The ellipse that a matrix makes of the unit circle.</summary>
    public static PathData Ellipse(Matrix matrix)
    {
        const double K = 0.5522847498307936;
        var path = new PathData();
        path.MoveTo(1, 0);
        path.CurveTo(1, K, K, 1, 0, 1);
        path.CurveTo(-K, 1, -1, K, -1, 0);
        path.CurveTo(-1, -K, -K, -1, 0, -1);
        path.CurveTo(K, -1, 1, -K, 1, 0);
        path.Close();
        return path.Transform(matrix);
    }

    public PathData Transform(Matrix matrix)
    {
        var result = new PathData();
        result.Append(this, matrix);
        return result;
    }

    public void Append(PathData other, Matrix matrix)
    {
        Ops.AddRange(other.Ops);
        Points.EnsureCapacity(Points.Count + other.Points.Count);
        foreach (var point in other.Points)
        {
            Points.Add(matrix.Transform(point));
        }
    }

    /// <summary>The box around the points, control points included; null for an empty path.</summary>
    public Box? Bounds()
    {
        if (Points.Count == 0)
        {
            return null;
        }

        var box = new Box(Points[0].X, Points[0].Y, Points[0].X, Points[0].Y);
        foreach (var point in Points)
        {
            box = box.Include(point);
        }

        return box;
    }

    private void Add(PathOp op, double x, double y)
    {
        Ops.Add(op);
        Points.Add(new PathPoint(x, y));
    }
}

/// <summary>A rectangle by its edges; Top is the smaller y where y runs down.</summary>
internal readonly record struct Box(double Left, double Top, double Right, double Bottom)
{
    public double Width => Right - Left;

    public double Height => Bottom - Top;

    public Box Include(PathPoint p) => new(Math.Min(Left, p.X), Math.Min(Top, p.Y), Math.Max(Right, p.X), Math.Max(Bottom, p.Y));

    public Box Union(Box other) => new(Math.Min(Left, other.Left), Math.Min(Top, other.Top), Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));

    public static Box Of(Matrix matrix, double width, double height)
    {
        var p = matrix.Transform(0, 0);
        return new Box(p.X, p.Y, p.X, p.Y).Include(matrix.Transform(width, 0)).Include(matrix.Transform(0, height)).Include(matrix.Transform(width, height));
    }
}

internal abstract record Paint;

internal sealed record SolidPaint(Rgba Colour) : Paint;

/// <summary>A gradient along the line between two points of the page.</summary>
internal sealed record LinearPaint(PathPoint From, PathPoint To, IReadOnlyList<GradientStop> Stops) : Paint;

/// <summary>A gradient from the middle of the unit circle to its edge; the matrix puts the circle on the page.</summary>
internal sealed record RadialPaint(Matrix Matrix, IReadOnlyList<GradientStop> Stops) : Paint;

/// <summary>A tile repeated over the page.</summary>
/// <param name="Size">The width and height of the tile, in points.</param>
/// <param name="Lines">Lines to stroke with the foreground colour.</param>
/// <param name="Weight">Their weight.</param>
/// <param name="Dots">What to fill with the foreground colour.</param>
/// <param name="Foreground">The colour of the pattern.</param>
/// <param name="Background">The colour behind it; transparent when its alpha is 0.</param>
internal sealed record TilePaint(double Size, PathData Lines, double Weight, PathData Dots, Rgba Foreground, Rgba Background) : Paint;

internal enum Cap
{
    Butt,
    Round,
    Square,
}

/// <summary>How to stroke a path, in points.</summary>
internal sealed record Stroke(Rgba Colour, double Width, Cap Cap, double[]? Dashes, bool RoundJoin = true);

internal abstract class DrawItem;

internal sealed class PathItem(PathData path, Paint? fill, Stroke? stroke, bool evenOdd = true) : DrawItem
{
    public PathData Path { get; } = path;

    public Paint? Fill { get; } = fill;

    public Stroke? Stroke { get; } = stroke;

    public bool EvenOdd { get; } = evenOdd;
}

/// <summary>A picture; the matrix maps the unit square, its corner at the top left, to the page.</summary>
internal sealed class ImageItem(ImageData image, Matrix matrix, double opacity) : DrawItem
{
    public ImageData Image { get; } = image;

    public Matrix Matrix { get; } = matrix;

    public double Opacity { get; } = opacity;
}

/// <summary>A stretch of text in one font on one line.</summary>
internal sealed class TextItem : DrawItem
{
    public required string Text { get; init; }

    public required Face Face { get; init; }

    public required double Size { get; init; }

    public required Rgba Colour { get; init; }

    /// <summary>Puts the start of the baseline on the page; x runs along the text and y down.</summary>
    public required Matrix Matrix { get; init; }

    /// <summary>The width of the text in points before <see cref="Stretch"/>.</summary>
    public required double Width { get; init; }

    public double LetterSpacing { get; init; }

    /// <summary>The horizontal scale: 1 for none.</summary>
    public double Stretch { get; init; } = 1;

    public bool RightToLeft { get; init; }
}

internal sealed class GroupItem : DrawItem
{
    public List<DrawItem> Items { get; init; } = [];

    /// <summary>What to clip the items to, by the even-odd rule.</summary>
    public PathData? Clip { get; init; }

    public string? Link { get; init; }

    public string? LinkTitle { get; init; }

    /// <summary>The page of the document a link goes to, by its number in the file.</summary>
    public int? LinkPage { get; init; }

    /// <summary>The area of the link.</summary>
    public Box? Area { get; init; }
}

/// <summary>A page ready to draw: in points, y running down from the top left corner.</summary>
internal sealed class Drawing(double width, double height)
{
    public double Width { get; } = width;

    public double Height { get; } = height;

    public Rgba? Background { get; set; }

    public List<DrawItem> Items { get; } = [];
}
