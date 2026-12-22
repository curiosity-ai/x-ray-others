using System.Text;
using XRay.Cgm.Internal;

namespace XRay.Cgm;

/// <summary>One picture of a metafile.</summary>
public sealed class CgmPicture
{
    private readonly List<CgmText> _texts = [];
    private readonly List<CgmStructure> _structures = [];

    internal CgmPicture(string name, int index)
    {
        Name = name;
        Index = index;
    }

    /// <summary>The name in BEGIN PICTURE. Often empty or a generic word.</summary>
    public string Name { get; }

    /// <summary>The position of the picture in the metafile, from 0.</summary>
    public int Index { get; }

    /// <summary>The width of the VDC extent, in virtual device coordinates.</summary>
    public double Width => Math.Abs(Extent2.X - Extent1.X);

    /// <summary>The height of the VDC extent, in virtual device coordinates.</summary>
    public double Height => Math.Abs(Extent2.Y - Extent1.Y);

    /// <summary>Millimetres per VDC unit when the picture has a metric scale; null when its size is abstract.</summary>
    public double? MillimetresPerUnit { get; internal set; }

    /// <summary>The background colour as "#rrggbb"; null when the picture does not set one.</summary>
    public string? Background => BackgroundColour is { } c ? $"#{c.R:x2}{c.G:x2}{c.B:x2}" : null;

    /// <summary>The texts of the picture, in the order they are drawn.</summary>
    public IReadOnlyList<CgmText> Texts => _texts;

    /// <summary>The top-level application structures: layers, graphical objects, hotspots and paragraphs of WebCGM.</summary>
    public IReadOnlyList<CgmStructure> Structures => _structures;

    internal Pt Extent1 { get; set; }

    internal Pt Extent2 { get; set; }

    internal Rgba? BackgroundColour { get; set; }

    internal List<DisplayItem> Items { get; } = [];

    internal int MaxItems { get; init; }

    /// <summary>All application structures of the picture, nested ones included, in document order.</summary>
    public IEnumerable<CgmStructure> AllStructures()
    {
        var stack = new Stack<CgmStructure>(Enumerable.Reverse(_structures));
        while (stack.TryPop(out var structure))
        {
            yield return structure;
            for (var i = structure.Children.Count - 1; i >= 0; i--)
            {
                stack.Push(structure.Children[i]);
            }
        }
    }

    /// <summary>The texts of the picture as lines, joining the pieces that stand next to each other on one line.</summary>
    public string GetText() => TextLayout.ToLines(_texts);

    /// <summary>The picture as an SVG document.</summary>
    /// <exception cref="CgmFormatException">The picture draws more items than <see cref="CgmLoadOptions.MaxItems"/> allows once its segments are copied.</exception>
    public string ToSvg(CgmSvgOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var writer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        WriteSvg(writer, options, cancellationToken);
        return writer.ToString();
    }

    /// <summary>Writes the picture as an SVG document.</summary>
    /// <exception cref="CgmFormatException">The picture draws more items than <see cref="CgmLoadOptions.MaxItems"/> allows once its segments are copied.</exception>
    public void WriteSvg(TextWriter output, CgmSvgOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        cancellationToken.ThrowIfCancellationRequested();
        new SvgWriter(this, options ?? new CgmSvgOptions(), output, cancellationToken).Write();
    }

    /// <summary>Writes the picture as an SVG document in UTF-8. The stream stays open.</summary>
    /// <exception cref="CgmFormatException">The picture draws more items than <see cref="CgmLoadOptions.MaxItems"/> allows once its segments are copied.</exception>
    public void WriteSvg(Stream output, CgmSvgOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        using var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 16 * 1024, leaveOpen: true);
        WriteSvg(writer, options, cancellationToken);
    }

    internal void Add(CgmText text) => _texts.Add(text);

    internal void Add(CgmStructure structure) => _structures.Add(structure);
}

/// <summary>A text of a picture. Positions are in virtual device coordinates.</summary>
public sealed class CgmText
{
    internal CgmText(string value, Pt position, double height, double angle, double advance, string? font, CgmStructure? structure)
    {
        Value = value;
        Position = position;
        Height = height;
        Angle = angle;
        Advance = advance;
        Font = font;
        Structure = structure;
    }

    public string Value { get; }

    public double X => Position.X;

    public double Y => Position.Y;

    /// <summary>The character height: from the baseline to the top of a capital letter.</summary>
    public double Height { get; }

    /// <summary>The direction of the baseline in degrees, counter-clockwise from the x axis.</summary>
    public double Angle { get; }

    /// <summary>The name of the font in the metafile's FONT LIST; null when the text uses the default font.</summary>
    public string? Font { get; }

    /// <summary>The innermost application structure the text belongs to.</summary>
    public CgmStructure? Structure { get; }

    internal Pt Position { get; }

    /// <summary>The estimated length along the baseline.</summary>
    internal double Advance { get; }

    public override string ToString() => Value;
}

/// <summary>
/// An application structure: how WebCGM and S1000D illustrations mark layers, objects and hotspots. The type is one of "grobject",
/// "layer", "para", "subpara" and "grnode" in WebCGM; other profiles use their own.
/// </summary>
public sealed class CgmStructure
{
    private readonly List<CgmStructure> _children = [];
    private readonly List<CgmLink> _links = [];
    private readonly List<KeyValuePair<string, string>> _attributes = [];

    internal CgmStructure(string id, string type, CgmStructure? parent)
    {
        Id = id;
        Type = type;
        Parent = parent;
    }

    public string Id { get; }

    public string Type { get; }

    public CgmStructure? Parent { get; }

    public IReadOnlyList<CgmStructure> Children => _children;

    /// <summary>Every attribute of the structure as text; lists are joined with a space.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Attributes => _attributes;

    /// <summary>The "name" attribute, or "layername" of a layer.</summary>
    public string? Name => this["name"] ?? this["layername"];

    public string? ScreenTip => this["screentip"];

    /// <summary>The "layerdesc" attribute.</summary>
    public string? Description => this["layerdesc"];

    /// <summary>False when the "visibility" attribute says "off".</summary>
    public bool IsVisible => !string.Equals(this["visibility"], "off", StringComparison.OrdinalIgnoreCase);

    /// <summary>The targets of the "linkuri" attribute.</summary>
    public IReadOnlyList<CgmLink> Links => _links;

    /// <summary>The first value of an attribute; null when the structure does not have it.</summary>
    public string? this[string attribute]
    {
        get
        {
            foreach (var (key, value) in _attributes)
            {
                if (string.Equals(key, attribute, StringComparison.OrdinalIgnoreCase))
                {
                    return value;
                }
            }

            return null;
        }
    }

    internal void Add(CgmStructure child) => _children.Add(child);

    internal void Add(CgmLink link) => _links.Add(link);

    internal void Add(string attribute, string value) => _attributes.Add(new KeyValuePair<string, string>(attribute, value));

    public override string ToString() => $"{Type} {Id}";
}

/// <summary>A link of an application structure.</summary>
/// <param name="Uri">The target, as written. It can name another metafile and an object in it ("engine.cgm#id(valve,highlight)").</param>
/// <param name="Title">A description of the link; empty when there is none.</param>
/// <param name="Behaviour">Where the target opens ("_blank", "_self", ...); empty when the link does not say.</param>
public sealed record CgmLink(string Uri, string Title, string Behaviour);
