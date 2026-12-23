using XRay.Pdf.Graphics;

namespace XRay.Publisher.Internal;

/// <summary>A publication as read from either generation of the format, before anything is laid out.</summary>
internal sealed class Publication
{
    public List<PageModel> Pages { get; } = [];

    public List<PageModel> Masters { get; } = [];

    /// <summary>The pictures in the order of the file, by the number shapes name them with.</summary>
    public SortedDictionary<int, ImageData> Images { get; } = [];

    public PublisherProperties Properties { get; } = new();

    public bool HasMacros { get; set; }

    /// <summary>The distance of tab stops where a paragraph sets none.</summary>
    public double DefaultTab { get; set; } = 36;
}

/// <summary>A page or a master page. Lengths are points, y runs down from the top left corner.</summary>
internal sealed class PageModel(uint id, string? name, double width, double height)
{
    public uint Id { get; } = id;

    public string? Name { get; } = name;

    public double Width { get; } = width;

    public double Height { get; } = height;

    /// <summary>The number of the page from 1; 0 for a master.</summary>
    public int Number { get; set; }

    public PageModel? Master { get; set; }

    /// <summary>Where the file counts x from; a master is shown so that its own point lies on the page's.</summary>
    public double OriginX { get; init; }

    public FillStyle? Background { get; set; }

    /// <summary>The objects from the back to the front, those of groups in place of their group.</summary>
    public List<Node> Nodes { get; } = [];
}

/// <summary>An object on a page. Its own space runs from its top left corner, not turned.</summary>
internal sealed class Node(uint id)
{
    public uint Id { get; } = id;

    public double Width { get; set; }

    public double Height { get; set; }

    /// <summary>Puts the object's space on the page, with its flips.</summary>
    public Matrix ToPage { get; set; } = Matrix.Identity;

    /// <summary>The same for text, which is not mirrored.</summary>
    public Matrix TextToPage => (ToPage.A * ToPage.D) - (ToPage.B * ToPage.C) < 0 ? new Matrix(-1, 0, 0, 1, Width, 0) * ToPage : ToPage;

    public Box Bounds => Box.Of(ToPage, Width, Height);

    /// <summary>Whether it is a box, which has straight edges to draw the line inside of.</summary>
    public bool IsRectangle { get; set; }

    /// <summary>The outline; null for an object that has none.</summary>
    public List<OutlinePart>? Outline { get; set; }

    public FillStyle? Fill { get; set; }

    public LineStyle? Line { get; set; }

    /// <summary>The lines of the top, right, bottom and left edge, where the file has them apart.</summary>
    public LineStyle?[]? Edges { get; set; }

    public ShadowStyle? Shadow { get; set; }

    public PictureContent? Picture { get; set; }

    public TextFrame? Frame { get; set; }

    public TableContent? Table { get; set; }

    /// <summary>The text of a WordArt object.</summary>
    public WordArtContent? WordArt { get; set; }

    /// <summary>The objects that text of this frame flows around.</summary>
    public List<Node> Obstacles { get; } = [];

    /// <summary>How text of frames flows around this object.</summary>
    public WrapStyle Wrap { get; set; } = new(WrapSide.Both, 0, 0, 0, 0);
}

/// <summary>A part of an outline, which may take no part in the fill or in the line.</summary>
internal sealed record OutlinePart(PathData Path, bool IsFilled, bool IsStroked);

internal enum WrapSide
{
    None,
    Both,
    Left,
    Right,
    Larger,
}

internal readonly record struct WrapStyle(WrapSide Side, double Left, double Top, double Right, double Bottom);

internal enum FillKind
{
    Solid,
    Linear,
    Radial,
    Pattern,
    Texture,
    Picture,
}

/// <summary>How an object is filled.</summary>
internal sealed record FillStyle(FillKind Kind, Rgba Colour, Rgba Back)
{
    /// <summary>The direction of a gradient in degrees; 0 runs from the bottom up.</summary>
    public double Angle { get; init; }

    /// <summary>Whether the direction follows the shape of the frame.</summary>
    public bool Scaled { get; init; }

    public List<GradientStop> Stops { get; init; } = [];

    /// <summary>The middle of a gradient that runs out from a point, in parts of the frame.</summary>
    public PathPoint Middle { get; init; } = new(0.5, 0.5);

    public ImageData? Image { get; init; }
}

internal sealed record LineStyle(Rgba Colour, double Width)
{
    public int Dash { get; init; }

    public int Cap { get; init; } = 2;

    public int Join { get; init; } = 2;

    public ArrowStyle Start { get; init; }

    public ArrowStyle End { get; init; }
}

/// <summary>An arrowhead: its kind, and its width and length from 0 to 2.</summary>
internal readonly record struct ArrowStyle(int Kind, int Width, int Length);

internal sealed record ShadowStyle(Rgba Colour, double X, double Y);

/// <summary>A picture in the frame of an object, with what is cut off its edges in parts of its size.</summary>
internal sealed record PictureContent(ImageData Image, double Left, double Top, double Right, double Bottom, double Opacity);

internal sealed record WordArtContent(string Text, string Font, bool Bold, bool Italic, bool Vertical);

/// <summary>A frame that shows a part of a story.</summary>
internal sealed class TextFrame(Story story)
{
    public Story Story { get; } = story;

    public (double Left, double Top, double Right, double Bottom) Insets { get; init; } = (2.88, 2.88, 2.88, 2.88);

    public int Columns { get; init; } = 1;

    public double ColumnGap { get; init; }

    /// <summary>0 for the top, 1 for the middle, 2 for the bottom.</summary>
    public int VerticalAlignment { get; init; }
}

/// <summary>A run of text that flows through one or more frames, or fills the cells of a table.</summary>
internal sealed class Story(uint id)
{
    public uint Id { get; } = id;

    public List<Paragraph> Paragraphs { get; set; } = [];

    /// <summary>Whether words are divided at the ends of lines.</summary>
    public bool IsHyphenated { get; set; }

    /// <summary>The paragraphs of each cell of a table.</summary>
    public List<List<Paragraph>>? Cells { get; set; }

    /// <summary>The frames that show it, in order.</summary>
    public List<Node> Frames { get; } = [];
}

internal sealed class TableContent(double[] columns, double[] rows)
{
    public double[] Columns { get; } = columns;

    public double[] Rows { get; } = rows;

    public List<TableCell> Cells { get; } = [];

    public List<TableLine> Lines { get; } = [];

    public Story? Story { get; set; }
}

internal sealed record TableCell(int Row, int LastRow, int Column, int LastColumn)
{
    public (double Left, double Top, double Right, double Bottom) Insets { get; init; }

    public Rgba? Fill { get; set; }

    public List<Paragraph> Paragraphs { get; set; } = [];
}

internal sealed record TableLine(bool IsHorizontal, int Row, int Column, int EndRow, int EndColumn, Rgba Colour, double Width);

internal enum TextAlign
{
    Left,
    Right,
    Centre,
    Justify,
}

internal sealed class Paragraph
{
    /// <summary>Stands in the text of a run for the number of the page.</summary>
    public const char PageNumber = '\u0001';

    public ParagraphFormat Format { get; set; } = ParagraphFormat.Default;

    /// <summary>The text by format. A paragraph without text has one empty run, whose format gives its height.</summary>
    public List<(string Text, CharFormat Format)> Runs { get; } = [];

    public string Text => string.Concat(Runs.Select(r => r.Text));

    public bool HasPageNumber => Runs.Exists(static r => r.Text.Contains(PageNumber));

    /// <summary>The paragraph with the number of the page in place of its marks; a master page shows "#".</summary>
    public Paragraph On(int page)
    {
        if (!HasPageNumber)
        {
            return this;
        }

        var result = new Paragraph { Format = Format };
        result.Runs.AddRange(Runs.Select(r => (r.Text.Replace(PageNumber.ToString(), Show(page)), r.Format)));
        return result;
    }

    public static string Show(int page) => page > 0 ? page.ToString(System.Globalization.CultureInfo.InvariantCulture) : "#";
}

/// <summary>The format of a paragraph; lengths in points.</summary>
internal sealed record ParagraphFormat
{
    public static readonly ParagraphFormat Default = new();

    public TextAlign Align { get; init; }

    public double Left { get; init; }

    public double Right { get; init; }

    public double FirstLine { get; init; }

    public double Before { get; init; }

    public double After { get; init; }

    /// <summary>The distance of baselines; null when it follows from the font.</summary>
    public double? LineHeight { get; init; }

    public double LineFactor { get; init; } = 1;

    public string? Bullet { get; init; }

    public string? BulletFont { get; init; }

    public double BulletSize { get; init; }

    /// <summary>Where text starts after a bullet; null for the left indent.</summary>
    public double? TextAfterBullet { get; init; }

    public IReadOnlyList<double> Tabs { get; init; } = [];

    /// <summary>Whether its words are never divided.</summary>
    public bool KeepsWords { get; init; }
}

internal enum UnderlineKind
{
    None,
    Single,
    Words,
    Double,
    Dotted,
    Dashed,
    Wavy,
}

/// <summary>The format of characters.</summary>
internal sealed record CharFormat
{
    public string Font { get; init; } = "Times New Roman";

    public double Size { get; init; } = 10;

    public bool Bold { get; init; }

    public bool Italic { get; init; }

    public bool Strike { get; init; }

    public UnderlineKind Underline { get; init; }

    /// <summary>1 for superscript, -1 for subscript.</summary>
    public int Script { get; init; }

    /// <summary>Whether words may be divided at the end of a line with the English patterns.</summary>
    public bool IsEnglish { get; init; }

    public Rgba Colour { get; init; } = Rgba.Black;
}
