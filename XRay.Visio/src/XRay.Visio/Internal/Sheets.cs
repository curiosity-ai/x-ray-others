using System.Globalization;

namespace XRay.Visio.Internal;

/// <summary>One cell of a ShapeSheet: its cached value and the formula it came from.</summary>
internal sealed class Cell
{
    public Cell(string text, string? formula = null, string? unit = null)
    {
        Text = text;
        Formula = formula;
        Unit = unit;
        Number = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : double.NaN;
    }

    public Cell(double number)
    {
        Number = double.IsFinite(number) ? number : double.NaN;
        Text = number.ToString("R", CultureInfo.InvariantCulture);
    }

    public string Text { get; }

    /// <summary>The value as a number in internal units (inches, radians); NaN when the text is not one.</summary>
    public double Number { get; }

    public string? Formula { get; }

    public string? Unit { get; }

    /// <summary>The value comes from the theme and is not cached: "Themed" in style sheets.</summary>
    public bool IsThemed => Text == "Themed";

    /// <summary>A cell that was never filled in; its cached value means nothing.</summary>
    public bool IsEmpty => Formula == "No Formula";
}

/// <summary>A row of a section.</summary>
internal sealed class Row(int index)
{
    public int Index { get; } = index;

    public string? Name { get; init; }

    /// <summary>The type of a geometry row, such as "LineTo".</summary>
    public string? Type { get; init; }

    public bool IsDeleted { get; init; }

    public Dictionary<string, Cell> Cells { get; } = new(StringComparer.Ordinal);

    public Cell? this[string name] => Cells.GetValueOrDefault(name);
}

/// <summary>A section of a sheet, such as "Character" or one "Geometry".</summary>
internal sealed class Section(string name, int index)
{
    public string Name { get; } = name;

    public int Index { get; } = index;

    public bool IsDeleted { get; init; }

    /// <summary>Whether the section holds every row, so that no rows of the master are added. Binary drawings write geometry so.</summary>
    public bool IsComplete { get; init; }

    /// <summary>The cells outside the rows, such as NoFill of a geometry.</summary>
    public Dictionary<string, Cell> Cells { get; } = new(StringComparer.Ordinal);

    public List<Row> Rows { get; } = [];
}

/// <summary>Which of a sheet's three style sheets a cell comes from.</summary>
internal enum StyleKind
{
    None,
    Line,
    Fill,
    Text,
}

/// <summary>What shapes, pages and style sheets have in common.</summary>
internal class Sheet
{
    public int Id { get; set; } = -1;

    public string? Name { get; set; }

    public string? NameU { get; set; }

    public int? LineStyle { get; set; }

    public int? FillStyle { get; set; }

    public int? TextStyle { get; set; }

    public Dictionary<string, Cell> Cells { get; } = new(StringComparer.Ordinal);

    public List<Section> Sections { get; } = [];

    public int? Style(StyleKind kind) => kind switch
    {
        StyleKind.Line => LineStyle,
        StyleKind.Fill => FillStyle,
        StyleKind.Text => TextStyle,
        _ => null,
    };

    public Section? Find(string name, int index = 0)
    {
        foreach (var section in Sections)
        {
            if (section.Index == index && section.Name == name)
            {
                return section;
            }
        }

        return null;
    }

    public double Number(string name, double fallback) => Cells.TryGetValue(name, out var cell) && !double.IsNaN(cell.Number) ? cell.Number : fallback;
}

/// <summary>A stretch of text: the characters, and the rows that format them.</summary>
/// <param name="Text">The characters. A line feed ends a paragraph.</param>
/// <param name="Character">The row of the Character section.</param>
/// <param name="Paragraph">The row of the Paragraph section.</param>
/// <param name="Tabs">The row of the Tabs section.</param>
internal readonly record struct TextPiece(string Text, int Character, int Paragraph, int Tabs);

/// <summary>The picture or object of a shape.</summary>
internal sealed class ForeignData
{
    /// <summary>"Bitmap", "EnhMetaFile", "Metafile", "Object" or "Ink".</summary>
    public string? Type { get; init; }

    public string? Compression { get; init; }

    public byte[]? Data { get; set; }
}

internal sealed class ShapeSheet : Sheet
{
    /// <summary>"Shape", "Group", "Foreign" or "Guide".</summary>
    public string? Type { get; set; }

    public int? Master { get; set; }

    public int? MasterShape { get; set; }

    public bool IsDeleted { get; set; }

    /// <summary>Null when the text is inherited.</summary>
    public List<TextPiece>? Text { get; set; }

    public ForeignData? Foreign { get; set; }

    public List<ShapeSheet> Shapes { get; } = [];
}

/// <summary>A page or a master: its sheet and its shapes.</summary>
internal sealed class PageSheet : Sheet
{
    public bool IsBackground { get; set; }

    public int? BackPage { get; set; }

    public string? UniqueId { get; set; }

    public string? Prompt { get; set; }

    public bool IsHiddenMaster { get; set; }

    public List<ShapeSheet> Shapes { get; } = [];

    public List<(int From, string FromCell, int To, string? ToCell)> Connects { get; } = [];

    /// <summary>Finds a shape by its ID at any depth.</summary>
    public ShapeSheet? FindShape(int id)
    {
        _byId ??= Index();
        return _byId.GetValueOrDefault(id);
    }

    private Dictionary<int, ShapeSheet>? _byId;

    private Dictionary<int, ShapeSheet> Index()
    {
        var index = new Dictionary<int, ShapeSheet>();
        var stack = new Stack<ShapeSheet>(Shapes);
        while (stack.TryPop(out var shape))
        {
            index.TryAdd(shape.Id, shape);
            foreach (var child in shape.Shapes)
            {
                stack.Push(child);
            }
        }

        return index;
    }
}

/// <summary>A comment on a page or a shape.</summary>
internal readonly record struct CommentData(int PageId, int? ShapeId, string Author, DateTimeOffset? Date, string Text);

/// <summary>Everything read from a file, whatever its format.</summary>
internal sealed class DrawingData
{
    public Dictionary<int, Sheet> Styles { get; } = [];

    public List<PageSheet> Pages { get; } = [];

    public Dictionary<int, PageSheet> Masters { get; } = [];

    /// <summary>The colour table, for indices from 24 on.</summary>
    public Dictionary<int, Rgba> Colours { get; } = [];

    /// <summary>Font names by ID, for formats that refer to fonts by number.</summary>
    public Dictionary<int, string> Fonts { get; } = [];

    public List<Theme> Themes { get; } = [];

    public List<CommentData> Comments { get; } = [];

    public VisioProperties Properties { get; } = new();

    public bool HasMacros { get; set; }

    /// <summary>Whether a group lists all its shapes. In a binary drawing it does; in the XML formats those it leaves out are the master's.</summary>
    public bool GroupsAreComplete { get; init; }
}
