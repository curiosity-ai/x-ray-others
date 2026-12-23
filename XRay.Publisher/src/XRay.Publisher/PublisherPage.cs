using System.Globalization;
using System.Text;
using XRay.Publisher.Internal;

namespace XRay.Publisher;

/// <summary>A page of a publication, or one of its master pages.</summary>
public sealed class PublisherPage
{
    private readonly Lazy<IReadOnlyList<PublisherPicture>> _pictures;

    internal PublisherPage(PublisherDocument document, PageModel model, int index, bool isMaster)
    {
        (Document, Model, Index, IsMaster) = (document, model, index, isMaster);
        _pictures = new Lazy<IReadOnlyList<PublisherPicture>>(() =>
        {
            var used = model.Nodes.Where(static n => n.Picture is not null).Select(static n => n.Picture!.Image).ToHashSet();
            return [.. document.Pictures.Where(p => used.Contains(p.Image))];
        });
    }

    public PublisherDocument Document { get; }

    /// <summary>The place in <see cref="PublisherDocument.Pages"/> or <see cref="PublisherDocument.MasterPages"/>.</summary>
    public int Index { get; }

    /// <summary>The number of the page in the file.</summary>
    public long Id => Model.Id;

    /// <summary>The name the file gives the page, or one made from its place.</summary>
    public string Name => Model.Name ?? string.Create(CultureInfo.InvariantCulture, $"{(IsMaster ? "Master" : "Page")} {Index + 1}");

    /// <summary>The width in points.</summary>
    public double Width => Model.Width;

    /// <summary>The height in points.</summary>
    public double Height => Model.Height;

    /// <summary>Whether this is one of <see cref="PublisherDocument.MasterPages"/>.</summary>
    public bool IsMaster { get; }

    /// <summary>The page shown behind this one.</summary>
    public PublisherPage? MasterPage => Model.Master is { } master ? Document.MasterPages.FirstOrDefault(p => p.Model == master) : null;

    /// <summary>The pictures on the page, each once. Those of the master page are not in it.</summary>
    public IReadOnlyList<PublisherPicture> Pictures => _pictures.Value;

    internal PageModel Model { get; }

    /// <summary>
    /// The text of the page in reading order, an empty line between two frames, tabs between the cells of a table. A story that runs through
    /// several frames is given as a whole where it starts. Text of the master page is not in it.
    /// </summary>
    public string GetText(CancellationToken cancellationToken = default)
    {
        var text = new StringBuilder();
        var nodes = Model.Nodes.FindAll(static n => n.Frame is not null || n.Table is not null || n.WordArt is not null);
        foreach (var node in ReadingOrder.Sort(nodes, static n => n.Bounds))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var own = node switch
            {
                { Table: { } table } => TextOf(table),
                { Frame.Story: var story } when story.Frames.Count > 0 && story.Frames[0] == node => TextOf(story.Paragraphs, '\n'),
                { WordArt: { } art } => art.Text.Replace('\u2028', '\n'),
                _ => "",
            };
            if (!string.IsNullOrWhiteSpace(own))
            {
                text.Append(text.Length > 0 ? "\n\n" : "").Append(own.TrimEnd());
            }
        }

        return text.Replace(Paragraph.PageNumber.ToString(), Paragraph.Show(Model.Number)).ToString();
    }

    /// <summary>The page as an SVG document.</summary>
    public string ToSvg(PublisherSvgOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        WriteSvg(writer, options, cancellationToken);
        return writer.ToString();
    }

    /// <summary>Writes the page as an SVG document in UTF-8. The stream stays open.</summary>
    public void WriteSvg(Stream output, PublisherSvgOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        using var writer = new StreamWriter(output, new UTF8Encoding(false), 16_384, leaveOpen: true);
        WriteSvg(writer, options, cancellationToken);
    }

    /// <summary>Writes the page as an SVG document.</summary>
    public void WriteSvg(TextWriter output, PublisherSvgOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new PublisherSvgOptions();
        var context = Document.NewContext(cancellationToken);
        using var pdf = FontSet.CreateEngine(options.FontDirectories).Create();
        var fonts = new FontSet(pdf);
        var drawing = new SceneBuilder(Document.Data, fonts, context).Build(Model, options.IncludeMasterPages);
        new SvgWriter(output, options, Document.MaxImagePixels, context).Write(drawing, Name);
        PublisherDocument.AddFontWarning(fonts, context);
        Document.AddWarnings(context);
    }

    /// <summary>Writes the page alone as a PDF file. The stream stays open.</summary>
    public void WritePdf(Stream output, PublisherPdfOptions? options = null, CancellationToken cancellationToken = default) =>
        Document.WritePdf(output, [this], options ?? new PublisherPdfOptions(), cancellationToken);

    /// <summary>The page alone as a PDF file.</summary>
    public byte[] ToPdf(PublisherPdfOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var output = new MemoryStream();
        WritePdf(output, options, cancellationToken);
        return output.ToArray();
    }

    public override string ToString() => Name;

    private static string TextOf(TableContent table)
    {
        var text = new StringBuilder();
        var row = -1;
        foreach (var cell in table.Cells.OrderBy(static c => c.Row).ThenBy(static c => c.Column))
        {
            text.Append(row < 0 ? "" : cell.Row != row ? "\n" : "\t").Append(TextOf(cell.Paragraphs, ' '));
            row = cell.Row;
        }

        return text.ToString();
    }

    private static string TextOf(List<Paragraph> paragraphs, char separator)
    {
        var text = new StringBuilder();
        foreach (var paragraph in paragraphs)
        {
            text.Append(text.Length > 0 ? separator.ToString() : "");
            if (paragraph.Format.Bullet is { } bullet && paragraph.Text.Length > 0)
            {
                text.Append(TextRules.Symbols(bullet, paragraph.Format.BulletFont ?? "")).Append(' ');
            }

            foreach (var (run, format) in paragraph.Runs)
            {
                text.Append(TextRules.Symbols(run, format.Font).Replace('\u2028', separator));
            }
        }

        return text.ToString().TrimEnd();
    }
}
