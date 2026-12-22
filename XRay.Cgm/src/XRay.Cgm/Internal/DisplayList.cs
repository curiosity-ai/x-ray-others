namespace XRay.Cgm.Internal;

/// <summary>What a picture draws, in paint order and in VDC. Attributes are resolved: nothing here needs the metafile's state.</summary>
internal abstract class DisplayItem
{
    public ClipState? Clip { get; init; }

    public double Opacity { get; init; } = 1;
}

internal sealed class ShapeItem(PathData path) : DisplayItem
{
    public PathData Path { get; } = path;

    public Paint? Fill { get; init; }

    public StrokeStyle? Stroke { get; init; }
}

internal sealed class ImageItem : DisplayItem
{
    /// <summary>The corner of the first cell, the vector along a row and the vector down the rows.</summary>
    public required Pt Origin { get; init; }

    public required Pt U { get; init; }

    public required Pt V { get; init; }

    public required byte[] Data { get; init; }

    public required string MediaType { get; init; }

    /// <summary>Cells are areas of one colour, so they are drawn with hard edges when enlarged.</summary>
    public bool IsCells { get; init; }

    /// <summary>The cells themselves when there are few of them, to draw as rectangles that stay sharp in every renderer.</summary>
    public CellImage? Cells { get; init; }

    public ImageItem With(byte[] data) => new() { Origin = Origin, U = U, V = V, Data = data, MediaType = MediaType, IsCells = IsCells, Clip = Clip, Opacity = Opacity };
}

internal sealed class TextItem : DisplayItem
{
    public required Pt Position { get; init; }

    public required List<TextRun> Runs { get; init; }

    public required Pt Up { get; init; }

    public required Pt Base { get; init; }

    /// <summary>0 right, 1 left, 2 up, 3 down.</summary>
    public int Direction { get; init; }

    public int Horizontal { get; init; }

    public int Vertical { get; init; }

    public double ContinuousHorizontal { get; init; }

    public double ContinuousVertical { get; init; }

    /// <summary>The box of RESTRICTED TEXT.</summary>
    public Pt? Box { get; init; }

    public int RestrictionType { get; init; } = 1;

    /// <summary>A compound text path the characters follow, and whether they turn with it.</summary>
    public PathData? Along { get; init; }

    public bool TurnWithPath { get; init; }

    public string Value => string.Concat(Runs.Select(r => r.Text));
}

internal sealed record TextRun(string Text, FontInfo Font, double Height, double Expansion, double Spacing, Rgba Colour, TextScore Score);

[Flags]
internal enum TextScore
{
    None = 0,
    Under = 1,
    Over = 2,
    Through = 4,
}

internal sealed class GroupItem(CgmStructure structure) : DisplayItem
{
    public CgmStructure Structure { get; } = structure;

    public List<DisplayItem> Items { get; } = [];
}

/// <summary>A segment drawn in place, or a copy of it.</summary>
internal sealed class SegmentItem(Segment segment, Affine transform, bool applySegmentTransform) : DisplayItem
{
    public Segment Segment { get; } = segment;

    public Affine Transform => applySegmentTransform ? transform.After(Segment.Transform) : transform;
}

internal sealed class Segment
{
    public List<DisplayItem> Items { get; } = [];

    public Affine Transform { get; set; } = Affine.Identity;
}

/// <summary>The clip rectangle and the protection regions in effect. One object is shared by every item drawn under it.</summary>
internal sealed class ClipState
{
    public (Pt A, Pt B)? Rectangle { get; init; }

    /// <summary>Regions that only their inside is drawn in (clip) or only their outside (shield).</summary>
    public IReadOnlyList<(PathData Path, bool Shield)> Regions { get; init; } = [];
}

internal sealed record StrokeStyle(Rgba Colour, double Width)
{
    public LineCapStyle Cap { get; init; }

    public LineJoinStyle Join { get; init; }

    /// <summary>Null when the metafile does not say how lines join.</summary>
    public double? MitreLimit { get; init; }

    /// <summary>Dashes and gaps in VDC; empty for a solid line.</summary>
    public double[] Dashes { get; init; } = [];

    public double DashOffset { get; init; }

    /// <summary>What the gaps are painted with when transparency is off.</summary>
    public Rgba? Gaps { get; init; }
}

internal enum LineCapStyle
{
    Butt,
    Round,
    Square,
}

internal enum LineJoinStyle
{
    Mitre,
    Round,
    Bevel,
}

internal abstract record Paint;

internal sealed record SolidPaint(Rgba Colour) : Paint;

/// <summary>Lines in one or two directions. Lengths are VDC, perpendicular to the lines.</summary>
internal sealed record HatchPaint(Rgba Colour, Rgba? Background, Pt Reference, IReadOnlyList<HatchLines> Lines) : Paint;

/// <summary>Parallel lines: the first runs through the reference point; <see cref="Offsets"/> places the others within one cycle.</summary>
internal sealed record HatchLines(Pt Direction, double Cycle, double Width, double[] Offsets, double[][] Dashes);

internal sealed record PatternPaint(CellImage Cells, Pt Reference, Pt HeightVector, Pt WidthVector) : Paint;

internal sealed record PicturePatternPaint(Segment Segment, Pt Corner1, Pt Corner2, Pt Reference, Pt HeightVector, Pt WidthVector) : Paint;

/// <summary>INTERPOLATED INTERIOR. Style 1 parallel, 2 elliptical, 3 triangular.</summary>
internal sealed record GradientPaint(int Style, Pt Reference, Pt First, Pt Second, double[] Stages, Rgba[] Colours) : Paint;

/// <summary>Cells as pixels, row by row from the top.</summary>
internal sealed class CellImage(int width, int height)
{
    public int Width { get; } = width;

    public int Height { get; } = height;

    public byte[] Pixels { get; } = new byte[checked(width * height * 4)];

    public Rgba Get(int index) => new(Pixels[index * 4], Pixels[(index * 4) + 1], Pixels[(index * 4) + 2], Pixels[(index * 4) + 3]);

    public void Set(int index, Rgba c)
    {
        index *= 4;
        Pixels[index] = c.R;
        Pixels[index + 1] = c.G;
        Pixels[index + 2] = c.B;
        Pixels[index + 3] = c.A;
    }
}
