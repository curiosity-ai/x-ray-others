using System.Text;
using XRay.Pdf;
using XRay.Visio.Internal;

namespace XRay.Visio;

/// <summary>What kind of file a drawing was read from.</summary>
public enum VisioFileFormat
{
    /// <summary>The XML package of Visio 2013 and later: .vsdx, .vsdm, .vstx, .vstm, .vssx, .vssm.</summary>
    Package,

    /// <summary>The XML file of Visio 2003 to 2010: .vdx, .vsx, .vtx.</summary>
    Xml,

    /// <summary>The binary file of Visio 5 to 2010: .vsd, .vss, .vst.</summary>
    Binary,
}

/// <summary>A Microsoft Visio drawing, stencil or template.</summary>
/// <remarks>
/// Damaged parts are skipped and reported in <see cref="Warnings"/>. Only data that is not a drawing, and data over a limit, throws
/// <see cref="VisioFormatException"/>. A document does not change after it was read; several threads may write from it at once.
/// </remarks>
public sealed class VisioDocument
{
    private readonly VisioLoadOptions _options;
    private readonly List<string> _warnings = [];
    private readonly List<VisioPage> _pages = [];
    private readonly List<VisioPage> _backgroundPages = [];
    private readonly List<VisioPage> _masters = [];

    private VisioDocument(DrawingData data, VisioFileFormat format, VisioLoadOptions options, ReadContext context)
    {
        (Data, Format, _options) = (data, format, options);
        AddWarnings(context);
        foreach (var page in data.Pages)
        {
            var list = page.IsBackground ? _backgroundPages : _pages;
            list.Add(new VisioPage(this, page, list.Count, false));
        }

        foreach (var master in data.Masters.Values)
        {
            _masters.Add(new VisioPage(this, master, _masters.Count, true));
        }
    }

    public VisioFileFormat Format { get; }

    public VisioProperties Properties => Data.Properties;

    /// <summary>The pages in the order of their tabs, without the background pages.</summary>
    public IReadOnlyList<VisioPage> Pages => _pages;

    /// <summary>The pages that others show behind their own shapes.</summary>
    public IReadOnlyList<VisioPage> BackgroundPages => _backgroundPages;

    /// <summary>The masters: the shapes of a stencil, or those a drawing uses.</summary>
    public IReadOnlyList<VisioPage> Masters => _masters;

    /// <summary>Whether the file holds a VBA project. It is never run nor read.</summary>
    public bool HasMacros => Data.HasMacros;

    /// <summary>What was skipped or is drawn differently than the file meant. Writing a page may add to it. Each message appears once.</summary>
    public IReadOnlyList<string> Warnings
    {
        get
        {
            lock (_warnings)
            {
                return [.. _warnings];
            }
        }
    }

    internal DrawingData Data { get; }

    /// <summary>
    /// Whether data looks like a Visio drawing. Give the whole file when there is one: the names that tell a drawing from another ZIP or
    /// compound file may stand anywhere in it.
    /// </summary>
    public static bool IsVisio(ReadOnlySpan<byte> data) => Detect(data) switch
    {
        VisioFileFormat.Package => data.IndexOf("visio/"u8) >= 0,
        VisioFileFormat.Xml => true,
        VisioFileFormat.Binary => Vsd.VsdReader.IsDrawing(data) || data.IndexOf(BinaryStreamName) >= 0,
        _ => false,
    };

    /// <summary>Reads a drawing.</summary>
    /// <exception cref="VisioFormatException">The data is not a Visio drawing or exceeds a limit.</exception>
    public static VisioDocument Load(ReadOnlyMemory<byte> data, VisioLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new VisioLoadOptions();
        var context = new ReadContext(options, cancellationToken);
        var format = Detect(data.Span) ?? throw new VisioFormatException("The data is not a Visio drawing.");
        var drawing = format switch
        {
            VisioFileFormat.Package => ReadPackage(data, context),
            VisioFileFormat.Binary => ReadBinary(data, context),
            _ => new VdxReader(context).Read(data),
        };
        if (drawing.Pages.Count == 0 && drawing.Masters.Count == 0)
        {
            context.Warn("The drawing has no pages.");
        }

        return new VisioDocument(drawing, format, options, context);
    }

    /// <summary>Reads a drawing from a stream, from its current position to its end. The stream stays open.</summary>
    /// <exception cref="VisioFormatException">The data is not a Visio drawing or exceeds a limit.</exception>
    public static VisioDocument Load(Stream stream, VisioLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new MemoryStream();
        var block = new byte[81920];
        int read;
        while ((read = stream.Read(block, 0, block.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Append(buffer, block, read);
        }

        return Load(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), options, cancellationToken);
    }

    /// <summary>Reads a drawing from a stream without blocking on it. The stream stays open.</summary>
    /// <exception cref="VisioFormatException">The data is not a Visio drawing or exceeds a limit.</exception>
    public static async Task<VisioDocument> LoadAsync(Stream stream, VisioLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new MemoryStream();
        var block = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(block, cancellationToken).ConfigureAwait(false)) > 0)
        {
            Append(buffer, block, read);
        }

        return Load(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), options, cancellationToken);
    }

    /// <summary>The text of all pages, each after its name, and then that of the background pages.</summary>
    public string GetText(CancellationToken cancellationToken = default)
    {
        var text = new StringBuilder();
        foreach (var page in _pages.Concat(_backgroundPages))
        {
            text.Append(text.Length > 0 ? "\n\n" : "").Append(page.Name);
            if (page.GetText(cancellationToken) is { Length: > 0 } own)
            {
                text.Append('\n').Append(own);
            }
        }

        return text.ToString();
    }

    /// <summary>Writes the pages as a PDF file.</summary>
    public void WritePdf(Stream output, VisioPdfOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new VisioPdfOptions();
        IReadOnlyList<VisioPage> pages = [.. _pages.Where(p => options.IncludeHiddenPages || !p.IsHidden)];
        if (options.IncludeMastersOfStencils && _masters.Count > 0 && !Data.Pages.Exists(p => p.Shapes.Count > 0))
        {
            pages = [.. _masters.Where(m => !m.IsHidden)];
        }

        WritePdf(output, pages, options, cancellationToken);
    }

    /// <summary>The pages as a PDF file.</summary>
    public byte[] ToPdf(VisioPdfOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var output = new MemoryStream();
        WritePdf(output, options, cancellationToken);
        return output.ToArray();
    }

    internal void WritePdf(Stream output, IReadOnlyList<VisioPage> pages, VisioPdfOptions options, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(output);
        token.ThrowIfCancellationRequested();
        var context = NewContext(token);
        using var pdf = FontSet.CreateEngine(options.FontDirectories).Create();
        SetProperties(pdf);
        var fonts = new FontSet(pdf);
        var writer = new PdfWriter(pdf, context);
        var scene = new SceneBuilder(Data, fonts, context);
        var written = options.MaxPages > 0 ? pages.Take(options.MaxPages).ToList() : pages;
        foreach (var page in written)
        {
            writer.AddPage(page.Draw(scene, options.IncludeBackgroundPages, context), page.IsMaster ? int.MinValue + page.Index : page.Id);
        }

        // A new document has an empty page, which stays only when there is no other.
        if (written.Count == 0)
        {
            context.Warn("There is no page to write; the PDF has one empty page.");
        }
        else
        {
            pdf.Pages.RemoveAt(0);
        }

        writer.Finish();
        if (options.IncludeBookmarks && written.Count > 1)
        {
            var outline = pdf.CreateOutline();
            for (var i = 0; i < written.Count; i++)
            {
                outline.Add(TextLayout.TitleOf(written[i].Name)).Destination = pdf.CreateDestination(pdf.Pages[i], PdfDestinationView.Fit);
            }
        }

        AddFontWarning(fonts, context);
        AddWarnings(context);
        token.ThrowIfCancellationRequested();
        pdf.Save(output);
    }

    internal ReadContext NewContext(CancellationToken token) => new(_options, token);

    internal int MaxImagePixels => _options.MaxImagePixels;

    internal void AddWarnings(ReadContext context)
    {
        lock (_warnings)
        {
            foreach (var warning in context.Warnings)
            {
                if (_warnings.Count < _options.MaxWarnings && !_warnings.Contains(warning))
                {
                    _warnings.Add(warning);
                }
            }
        }
    }

    internal static void AddFontWarning(FontSet fonts, ReadContext context)
    {
        foreach (var name in fonts.Missing.Order(StringComparer.OrdinalIgnoreCase).Take(20))
        {
            context.Warn($"The font \"{name}\" is not installed; another one took its place.");
        }
    }

    private static void Append(MemoryStream buffer, byte[] block, int read)
    {
        if (buffer.Length + read > int.MaxValue - 1024)
        {
            throw new VisioFormatException("The stream is too long to read into memory.");
        }

        buffer.Write(block, 0, read);
    }

    private static VisioFileFormat? Detect(ReadOnlySpan<byte> data) =>
        data.StartsWith("PK"u8) ? VisioFileFormat.Package
        : CompoundFile.HasSignature(data) || Vsd.VsdReader.IsDrawing(data) ? VisioFileFormat.Binary
        : VdxReader.IsVdx(data) ? VisioFileFormat.Xml
        : null;

    /// <summary>"VisioDocument" in UTF-16, as the directory of a compound file has it.</summary>
    private static ReadOnlySpan<byte> BinaryStreamName => "V\0i\0s\0i\0o\0D\0o\0c\0u\0m\0e\0n\0t\0"u8;

    private static DrawingData ReadBinary(ReadOnlyMemory<byte> data, ReadContext context)
    {
        if (Vsd.VsdReader.IsDrawing(data.Span))
        {
            return new Vsd.VsdReader(context).Read(data);
        }

        var file = new CompoundFile(data, context.Token);
        if (!file.Contains("VisioDocument"))
        {
            throw new VisioFormatException("The compound file is not a Visio drawing: it has no VisioDocument stream.");
        }

        var stream = file.Read("VisioDocument", context.Token, context.Options.MaxDecompressedSize)
            ?? throw new VisioFormatException("The drawing is larger than VisioLoadOptions.MaxDecompressedSize.");
        var drawing = new Vsd.VsdReader(context).Read(stream);
        PropertySets.Read(file, drawing.Properties, context);
        drawing.HasMacros |= file.StreamNames.Any(n => n.EndsWith("VBA/dir", StringComparison.OrdinalIgnoreCase));
        return drawing;
    }

    private static DrawingData ReadPackage(ReadOnlyMemory<byte> data, ReadContext context)
    {
        using var package = new Package(data, context);
        var root = package.Relationships("");
        var main = root.Find(r => r is { Kind: "document", IsExternal: false } && r.Type.Contains("visio", StringComparison.OrdinalIgnoreCase)).Target
            ?? package.FirstPart(static name => name.Equals("visio/document.xml", StringComparison.OrdinalIgnoreCase))
            ?? throw new VisioFormatException("The package is not a Visio drawing: it has no Visio document part.");
        var drawing = new VsdxReader(package, context).Read(main);
        PropertyReader.Read(package, root, drawing.Properties);
        return drawing;
    }

    private void SetProperties(PdfDocument pdf)
    {
        var target = pdf.Properties;
        var source = Properties;
        target.Title = source.Title ?? target.Title;
        target.Author = source.Author ?? target.Author;
        target.Subject = source.Subject ?? target.Subject;
        target.Keywords = source.Keywords ?? target.Keywords;
        target.Creator = source.Application ?? "Microsoft Visio";
        target.Producer = "X-Ray.Visio";
    }
}
