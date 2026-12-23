using System.Text;
using XRay.Pdf;
using XRay.Publisher.Internal;
using XRay.Publisher.Mspub;

namespace XRay.Publisher;

/// <summary>Which generation of the format a file has.</summary>
public enum PublisherFileFormat
{
    /// <summary>Publisher 97.</summary>
    Publisher97,

    /// <summary>Publisher 98 and 2000, which share a format.</summary>
    Publisher2000,

    /// <summary>Publisher 2002 and later.</summary>
    Publisher2002,
}

/// <summary>A Microsoft Publisher file.</summary>
/// <remarks>
/// Damaged parts are skipped and reported in <see cref="Warnings"/>. Only data that is not a publication, and data over a limit, throws
/// <see cref="PublisherFormatException"/>. A document does not change after it was read; several threads may write from it at once.
/// </remarks>
public sealed class PublisherDocument
{
    private const string QuillPath = "Quill/QuillSub/CONTENTS";

    private readonly PublisherLoadOptions _options;
    private readonly List<string> _warnings = [];
    private readonly List<PublisherPage> _pages = [];
    private readonly List<PublisherPage> _masters = [];

    private PublisherDocument(Publication data, PublisherFileFormat format, PublisherLoadOptions options, ReadContext context)
    {
        (Data, Format, _options) = (data, format, options);
        AddWarnings(context);
        Pictures = [.. data.Images.Select(static p => new PublisherPicture(p.Key, p.Value))];
        foreach (var page in data.Pages)
        {
            page.Number = _pages.Count + 1;
            _pages.Add(new PublisherPage(this, page, _pages.Count, false));
        }

        foreach (var master in data.Masters)
        {
            _masters.Add(new PublisherPage(this, master, _masters.Count, true));
        }
    }

    public PublisherFileFormat Format { get; }

    public PublisherProperties Properties => Data.Properties;

    /// <summary>The pages in their order.</summary>
    public IReadOnlyList<PublisherPage> Pages => _pages;

    /// <summary>The master pages, which others show behind their own content.</summary>
    public IReadOnlyList<PublisherPage> MasterPages => _masters;

    /// <summary>All pictures the file holds.</summary>
    public IReadOnlyList<PublisherPicture> Pictures { get; }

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

    internal Publication Data { get; }

    /// <summary>
    /// Whether data looks like a Publisher file. Give the whole file when there is one: what tells it from another compound file may stand
    /// anywhere in it.
    /// </summary>
    public static bool IsPublisher(ReadOnlySpan<byte> data) =>
        CompoundFile.HasSignature(data) && data.IndexOf("C\0o\0n\0t\0e\0n\0t\0s\0\0\0"u8) >= 0 && (data.IndexOf<byte>([0xE8, 0xAC, 0x2C, 0x00]) >= 0 || data.IndexOf<byte>([0xE8, 0xAC, 0x22, 0x00]) >= 0);

    /// <summary>Reads a publication.</summary>
    /// <exception cref="PublisherFormatException">The data is not a Publisher file or exceeds a limit.</exception>
    public static PublisherDocument Load(ReadOnlyMemory<byte> data, PublisherLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new PublisherLoadOptions();
        var context = new ReadContext(options, cancellationToken);
        if (!CompoundFile.HasSignature(data.Span))
        {
            throw new PublisherFormatException("The data is not a Publisher file: it is not an OLE compound file.");
        }

        var file = new CompoundFile(data, cancellationToken);
        if (!file.Contains("Contents"))
        {
            throw new PublisherFormatException("The compound file is not a Publisher file: it has no Contents stream.");
        }

        var contents = file.Read("Contents", cancellationToken, options.MaxPartSize) ?? throw new PublisherFormatException("The Contents stream is larger than PublisherLoadOptions.MaxPartSize.");
        var quill = Stream(QuillPath);
        Publication publication;
        PublisherFileFormat format;
        if (LegacyReader.IsLegacy(contents))
        {
            format = quill is null ? PublisherFileFormat.Publisher97 : PublisherFileFormat.Publisher2000;
            publication = LegacyReader.Read(contents, quill, context);
        }
        else if (contents.AsSpan().StartsWith<byte>([0xE8, 0xAC, 0x2C, 0x00]))
        {
            format = PublisherFileFormat.Publisher2002;
            publication = ContentsReader.Read(contents, quill, Stream("Escher/EscherStm"), Stream("Escher/EscherDelayStm"), context);
        }
        else
        {
            throw new PublisherFormatException("The compound file is not a Publisher file, or of a version this library does not know.");
        }

        PropertySets.Read(file, publication.Properties, context);
        publication.HasMacros = file.StreamNames.Any(static n => n.EndsWith("VBA/dir", StringComparison.OrdinalIgnoreCase));
        if (publication.Pages.Count == 0)
        {
            context.Warn("The publication has no pages.");
        }

        return new PublisherDocument(publication, format, options, context);

        byte[]? Stream(string path)
        {
            var bytes = file.Contains(path) ? file.Read(path, cancellationToken, options.MaxPartSize) : null;
            if (bytes is null && file.Contains(path))
            {
                throw new PublisherFormatException($"The stream {path} is larger than PublisherLoadOptions.MaxPartSize.");
            }

            return bytes;
        }
    }

    /// <summary>Reads a publication from a stream, from its current position to its end. The stream stays open.</summary>
    /// <exception cref="PublisherFormatException">The data is not a Publisher file or exceeds a limit.</exception>
    public static PublisherDocument Load(Stream stream, PublisherLoadOptions? options = null, CancellationToken cancellationToken = default)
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

    /// <summary>Reads a publication from a stream without blocking on it. The stream stays open.</summary>
    /// <exception cref="PublisherFormatException">The data is not a Publisher file or exceeds a limit.</exception>
    public static async Task<PublisherDocument> LoadAsync(Stream stream, PublisherLoadOptions? options = null, CancellationToken cancellationToken = default)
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

    /// <summary>The text of all pages in reading order, and then that of the master pages, an empty line between two.</summary>
    public string GetText(CancellationToken cancellationToken = default)
    {
        var text = new StringBuilder();
        foreach (var page in _pages.Concat(_masters))
        {
            if (page.GetText(cancellationToken) is { Length: > 0 } own)
            {
                text.Append(text.Length > 0 ? "\n\n" : "").Append(own);
            }
        }

        return text.ToString();
    }

    /// <summary>Writes the pages as a PDF file. The stream stays open.</summary>
    public void WritePdf(Stream output, PublisherPdfOptions? options = null, CancellationToken cancellationToken = default) =>
        WritePdf(output, _pages, options ?? new PublisherPdfOptions(), cancellationToken);

    /// <summary>The pages as a PDF file.</summary>
    public byte[] ToPdf(PublisherPdfOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var output = new MemoryStream();
        WritePdf(output, options, cancellationToken);
        return output.ToArray();
    }

    internal void WritePdf(Stream output, IReadOnlyList<PublisherPage> pages, PublisherPdfOptions options, CancellationToken token)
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
            writer.AddPage(scene.Build(page.Model, options.IncludeMasterPages));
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

        if (options.IncludeBookmarks && written.Count > 1)
        {
            var outline = pdf.CreateOutline();
            for (var i = 0; i < written.Count; i++)
            {
                outline.Add(string.Concat(written[i].Name.EnumerateRunes().Where(static r => r.Value >= ' '))).Destination = pdf.CreateDestination(pdf.Pages[i], PdfDestinationView.Fit);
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
            throw new PublisherFormatException("The stream is too long to read into memory.");
        }

        buffer.Write(block, 0, read);
    }

    private void SetProperties(PdfDocument pdf)
    {
        var target = pdf.Properties;
        var source = Properties;
        target.Title = source.Title ?? target.Title;
        target.Author = source.Author ?? target.Author;
        target.Subject = source.Subject ?? target.Subject;
        target.Keywords = source.Keywords ?? target.Keywords;
        target.Creator = source.Application ?? "Microsoft Publisher";
        target.Producer = "X-Ray.Publisher";
    }
}
