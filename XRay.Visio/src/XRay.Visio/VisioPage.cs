using System.Globalization;
using System.Text;
using XRay.Visio.Internal;

namespace XRay.Visio;

/// <summary>A page of a drawing, or one of its masters.</summary>
public sealed class VisioPage
{
    private readonly PageSheet _sheet;
    private readonly Lazy<List<ShapeNode>> _nodes;
    private readonly Lazy<IReadOnlyList<VisioShape>> _shapes;
    private readonly Lazy<IReadOnlyList<VisioLayer>> _layers;

    internal VisioPage(VisioDocument document, PageSheet sheet, int index, bool isMaster)
    {
        (Document, _sheet, Index, IsMaster) = (document, sheet, index, isMaster);
        _nodes = new Lazy<List<ShapeNode>>(Build);
        _layers = new Lazy<IReadOnlyList<VisioLayer>>(() => [.. (sheet.Find("Layer")?.Rows ?? []).Where(r => !r.IsDeleted).Select(r => new VisioLayer(
            r.Index, r["Name"]?.Text ?? r["NameUniv"]?.Text ?? "", r["Visible"] is not { Number: 0 }, r["Print"] is not { Number: 0 }))]);
        _shapes = new Lazy<IReadOnlyList<VisioShape>>(() => [.. _nodes.Value.Select(n => new VisioShape(n, this))]);
    }

    public VisioDocument Document { get; }

    /// <summary>The place in <see cref="VisioDocument.Pages"/>, <see cref="VisioDocument.BackgroundPages"/> or <see cref="VisioDocument.Masters"/>.</summary>
    public int Index { get; }

    public int Id => _sheet.Id;

    public string Name => _sheet.Name ?? _sheet.NameU ?? string.Create(CultureInfo.InvariantCulture, $"{(IsMaster ? "Master" : "Page")}-{Index + 1}");

    /// <summary>The width in points.</summary>
    public double Width => SceneBuilder.Measure(Document.Data, _sheet).Width;

    /// <summary>The height in points.</summary>
    public double Height => SceneBuilder.Measure(Document.Data, _sheet).Height;

    /// <summary>Whether this is one of <see cref="VisioDocument.Masters"/>.</summary>
    public bool IsMaster { get; }

    public bool IsBackground => _sheet.IsBackground;

    /// <summary>Whether Visio does not show the page or the master in its user interface.</summary>
    public bool IsHidden => _sheet.IsHiddenMaster || _sheet.Number("UIVisibility", 0) != 0;

    /// <summary>The page shown behind this one.</summary>
    public VisioPage? BackgroundPage => _sheet.BackPage is { } id ? Document.BackgroundPages.Concat(Document.Pages).FirstOrDefault(p => p.Id == id && p != this) : null;

    public IReadOnlyList<VisioLayer> Layers => _layers.Value;

    /// <summary>The shapes from the back to the front, those from masters included.</summary>
    public IReadOnlyList<VisioShape> Shapes => _shapes.Value;

    /// <summary>The connectors that are glued to shapes, and those shapes.</summary>
    public IReadOnlyList<VisioConnection> Connections
    {
        get
        {
            var ends = new Dictionary<int, (int? Begin, int? End)>();
            var order = new List<int>();
            foreach (var (from, cell, to, _) in _sheet.Connects)
            {
                if (cell is not ("BeginX" or "EndX"))
                {
                    continue;
                }

                if (!ends.TryGetValue(from, out var pair))
                {
                    order.Add(from);
                }

                ends[from] = cell == "BeginX" ? (to, pair.End) : (pair.Begin, to);
            }

            return [.. order.Select(id => new VisioConnection(id, ends[id].Begin, ends[id].End))];
        }
    }

    public IReadOnlyList<VisioComment> Comments =>
        [.. IsMaster ? [] : Document.Data.Comments.Where(c => c.PageId == Id).Select(c => new VisioComment(c.Author, c.Date, c.Text, c.ShapeId))];

    /// <summary>All shapes of the page, groups before their members.</summary>
    public IEnumerable<VisioShape> AllShapes()
    {
        var stack = new Stack<VisioShape>(Shapes.Reverse());
        while (stack.TryPop(out var shape))
        {
            yield return shape;
            for (var i = shape.Children.Count - 1; i >= 0; i--)
            {
                stack.Push(shape.Children[i]);
            }
        }
    }

    /// <summary>The text of the shapes in their order on the page, a line break between two. Text of the background page is not in it.</summary>
    public string GetText(CancellationToken cancellationToken = default)
    {
        var text = new StringBuilder();
        foreach (var shape in AllShapes())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (shape.Text.AsSpan().Trim() is { Length: > 0 } own)
            {
                text.Append(text.Length > 0 ? "\n" : "").Append(own);
            }
        }

        return text.ToString();
    }

    /// <summary>The page as an SVG document.</summary>
    public string ToSvg(VisioSvgOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        WriteSvg(writer, options, cancellationToken);
        return writer.ToString();
    }

    /// <summary>Writes the page as an SVG document in UTF-8. The stream stays open.</summary>
    public void WriteSvg(Stream output, VisioSvgOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        using var writer = new StreamWriter(output, new UTF8Encoding(false), 16_384, leaveOpen: true);
        WriteSvg(writer, options, cancellationToken);
    }

    /// <summary>Writes the page as an SVG document.</summary>
    public void WriteSvg(TextWriter output, VisioSvgOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new VisioSvgOptions();
        var context = Document.NewContext(cancellationToken);
        using var pdf = FontSet.CreateEngine(options.FontDirectories).Create();
        var fonts = new FontSet(pdf);
        var drawing = Draw(new SceneBuilder(Document.Data, fonts, context), options.IncludeBackgroundPages, context);
        new SvgWriter(output, options, Document.MaxImagePixels, context).Write(drawing, Name, PageLink);
        VisioDocument.AddFontWarning(fonts, context);
        Document.AddWarnings(context);

        string? PageLink(int id)
        {
            var page = options.PageLink is null ? null : Document.Pages.Concat(Document.BackgroundPages).FirstOrDefault(p => p.Id == id);
            return page is not null && options.PageLink!(page) is { } link && (Links.Safe(link) is not null || Uri.TryCreate(link, UriKind.Relative, out _)) ? link : null;
        }
    }

    /// <summary>Writes the page alone as a PDF file. The stream stays open.</summary>
    public void WritePdf(Stream output, VisioPdfOptions? options = null, CancellationToken cancellationToken = default) =>
        Document.WritePdf(output, [this], options ?? new VisioPdfOptions(), cancellationToken);

    /// <summary>The page alone as a PDF file.</summary>
    public byte[] ToPdf(VisioPdfOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var output = new MemoryStream();
        WritePdf(output, options, cancellationToken);
        return output.ToArray();
    }

    public override string ToString() => Name;

    internal Drawing Draw(SceneBuilder scene, bool withBackgrounds, ReadContext context) => IsMaster
        ? scene.BuildMaster(_sheet, _nodes.Value)
        : scene.Build(_sheet, sheet => sheet == _sheet ? _nodes.Value : Document.BackgroundPages.Concat(Document.Pages).First(p => p._sheet == sheet)._nodes.Value, withBackgrounds);

    private List<ShapeNode> Build()
    {
        var context = Document.NewContext(CancellationToken.None);
        var nodes = new NodeBuilder(Document.Data, context).Build(_sheet);
        Document.AddWarnings(context);
        return nodes;
    }
}
