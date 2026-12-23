using System.Globalization;
using System.Text;
using XRay.Pdf.Internal;

namespace XRay.Pdf;

/// <summary>
/// Writes a PDF file to a stream, page after page. Images and finished pages go out at once, so memory does not
/// grow with the length of the document, and the stream does not have to be seekable.
/// </summary>
/// <remarks>
/// One page is written at a time: <see cref="AddPage"/> finishes the page before. The file is complete after
/// <see cref="Finish"/>; disposing without it leaves the output unfinished. Not thread-safe.
/// </remarks>
public sealed class PdfDocumentWriter : IDisposable
{
    private readonly Stream _stream;
    private readonly PdfWriterOptions _options;
    private readonly PdfOutput _output;
    private readonly int _pagesNumber;
    private readonly List<int> _pages = [];
    private readonly List<PdfFont> _fonts = [];
    private readonly List<HiddenFont> _hiddenFonts = [];
    private PdfPageWriter? _page;
    private bool _finished;

    /// <summary>Starts a document.</summary>
    /// <param name="output">Where the file goes. It is left open unless the options say otherwise.</param>
    /// <param name="options">The document's properties and limits.</param>
    public PdfDocumentWriter(Stream output, PdfWriterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        _stream  = output;
        _options = options ?? new PdfWriterOptions();
        _output  = new PdfOutput(output);
        _output.WriteHeader();
        _pagesNumber = _output.Reserve();
    }

    /// <summary>The number of pages added so far.</summary>
    public int PageCount => _pages.Count + (_page is null ? 0 : 1);

    /// <summary>Adds a page and finishes the one before.</summary>
    /// <param name="width">The width in points, 1/72 inch.</param>
    /// <param name="height">The height in points.</param>
    /// <param name="cancellationToken">Cancels writing the page before.</param>
    public PdfPageWriter AddPage(double width, double height, CancellationToken cancellationToken = default)
    {
        RequireOpen();
        if (!(width > 0 && double.IsFinite(width))) throw new ArgumentOutOfRangeException(nameof(width));
        if (!(height > 0 && double.IsFinite(height))) throw new ArgumentOutOfRangeException(nameof(height));
        FinishPage(cancellationToken);
        return _page = new PdfPageWriter(this, width, height);
    }

    /// <summary>
    /// Adds a JPEG or PNG image. JPEG data, and PNG data without transparency or interlacing, is copied as it is.
    /// </summary>
    /// <exception cref="PdfWriterException">The image is damaged, too large, or neither JPEG nor PNG.</exception>
    public PdfImage AddImage(ReadOnlySpan<byte> file, CancellationToken cancellationToken = default)
    {
        RequireOpen();
        if (file.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8])) return AddJpeg(file, cancellationToken);
        if (PngImage.IsPng(file)) return AddPng(PngImage.Read(file, _options.MaxImagePixels), cancellationToken);
        throw new PdfWriterException("Only JPEG and PNG files can be added. Decode other images and add their pixels.");
    }

    /// <summary>Adds an image from its pixels, rows from top to bottom without padding (but see <see cref="PdfPixelFormat.Gray1"/>).</summary>
    /// <exception cref="PdfWriterException">The image is larger than <see cref="PdfWriterOptions.MaxImagePixels"/>.</exception>
    public PdfImage AddImage(ReadOnlySpan<byte> pixels, int width, int height, PdfPixelFormat format, CancellationToken cancellationToken = default)
    {
        RequireOpen();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        PdfImageChecks.RequireSize(width, height, _options.MaxImagePixels);

        int bits = format switch { PdfPixelFormat.Gray1 => 1, PdfPixelFormat.Gray8 => 8, PdfPixelFormat.Rgb24 => 24, _ => 32 };
        if (pixels.Length != ((long)width * bits + 7) / 8 * height) throw new ArgumentException("The number of bytes does not fit the size and format.", nameof(pixels));

        if (bits < 32) return AddSamples(pixels, width, height, bits == 24 ? "/DeviceRGB" : "/DeviceGray", bits == 1 ? 1 : 8, "", cancellationToken);

        int red = format == PdfPixelFormat.Bgra32 ? 2 : 0, count = checked(width * height);
        byte[] color = new byte[checked(count * 3)], alpha = new byte[count];
        for (int i = 0; i < count; i++)
        {
            if (i % (1 << 20) == 0) cancellationToken.ThrowIfCancellationRequested();
            color[i * 3]     = pixels[i * 4 + red];
            color[i * 3 + 1] = pixels[i * 4 + 1];
            color[i * 3 + 2] = pixels[i * 4 + 2 - red];
            alpha[i]         = pixels[i * 4 + 3];
        }

        return AddSamples(color, width, height, "/DeviceRGB", 8, SoftMask(alpha, width, height, 8, cancellationToken), cancellationToken);
    }

    /// <summary>Adds a TrueType or OpenType font, embedded with the glyphs that get used.</summary>
    /// <param name="font">The font file.</param>
    /// <param name="collectionIndex">Which font of a collection (.ttc) to take.</param>
    /// <exception cref="PdfWriterException">The font is damaged or not of a supported kind.</exception>
    /// <remarks>Whether a font may be embedded is a question of its licence, which is not checked.</remarks>
    public PdfFont AddFont(byte[] font, int collectionIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(font);
        RequireOpen();
        var added = new PdfFont(this, _output.Reserve(), SfntFont.Read(font, collectionIndex));
        _fonts.Add(added);
        return added;
    }

    /// <summary>Writes the last page, the fonts and the end of the file.</summary>
    /// <exception cref="InvalidOperationException">The document has no page, or was finished before.</exception>
    public void Finish(CancellationToken cancellationToken = default)
    {
        RequireOpen();
        if (PageCount == 0) throw new InvalidOperationException("A PDF needs at least one page.");
        FinishPage(cancellationToken);

        foreach (PdfFont font in _fonts) font.Write(_output, cancellationToken);
        foreach (HiddenFont font in _hiddenFonts) font.Write(_output);

        _output.WriteObject(_pagesNumber, $"<< /Type /Pages /Count {_pages.Count} /Kids [{string.Join(' ', _pages.Select(page => $"{page} 0 R"))}] >>");
        string language = string.IsNullOrEmpty(_options.Language) ? "" : $" /Lang {PdfOutput.TextString(_options.Language)}";
        int catalog = _output.WriteObject($"<< /Type /Catalog /Pages {_pagesNumber} 0 R{language} >>");
        _output.WriteTrailer(catalog, _output.WriteObject(Information()));
        _finished = true;
    }

    /// <summary>Closes the output stream when <see cref="PdfWriterOptions.LeaveOpen"/> is off. It does not finish the file.</summary>
    public void Dispose()
    {
        _finished = true;
        if (!_options.LeaveOpen) _stream.Dispose();
    }

    internal HiddenFont HiddenFontFor(int characters)
    {
        if (_hiddenFonts.Count == 0 || _hiddenFonts[^1].IsFull(characters)) _hiddenFonts.Add(new HiddenFont(_output.Reserve()));
        return _hiddenFonts[^1];
    }

    private void FinishPage(CancellationToken cancellationToken)
    {
        if (_page is null) return;
        _pages.Add(_page.Write(_output, _pagesNumber, cancellationToken));
        _page = null;
    }

    private PdfImage AddJpeg(ReadOnlySpan<byte> file, CancellationToken cancellationToken)
    {
        var header = JpegHeader.Read(file);
        PdfImageChecks.RequireSize(header.Width, header.Height, _options.MaxImagePixels);
        string space = header.Components switch { 1 => "/DeviceGray", 3 => "/DeviceRGB", _ => "/DeviceCMYK" };
        // Photoshop and what follows it store CMYK inverted.
        string decode = header is { Components: 4, AdobeMarker: true } ? " /Decode [1 0 1 0 1 0 1 0]" : "";
        int number = _output.WriteStream($"{ImageEntries(header.Width, header.Height, space, 8)}{decode} /Filter /DCTDecode", file, cancellationToken);
        return new PdfImage(this, number, header.Width, header.Height, header.Orientation);
    }

    private PdfImage AddPng(PngImage png, CancellationToken cancellationToken)
    {
        int depth = png.BitDepth;
        string space = png.ColorType switch
        {
            3      => $"[/Indexed /DeviceRGB {png.Palette!.Length / 3 - 1} <{Convert.ToHexString(png.Palette)}>]",
            2 or 6 => "/DeviceRGB",
            _      => "/DeviceGray",
        };

        string extra = "";
        byte[]? pixels = null;
        if (png.Transparency is { Length: > 0 } transparency)
        {
            if (png.ColorType == 3) extra = PaletteMask(png, pixels = png.Decode(cancellationToken), transparency, cancellationToken);
            else if (transparency.Length >= png.Channels * 2 && png.ColorType is 0 or 2)
            {
                // One color is transparent.
                var key = Enumerable.Range(0, png.Channels).Select(i => (transparency[i * 2] << 8 | transparency[i * 2 + 1]) & ((1 << depth) - 1));
                extra = $" /Mask [{string.Join(' ', key.Select(sample => $"{sample} {sample}"))}]";
            }
        }

        if (png.CanCopy)
        {
            string parameters = $"/DecodeParms << /Predictor 15 /Colors {png.Channels} /BitsPerComponent {depth} /Columns {png.Width} >>";
            int number = _output.WriteStream($"{ImageEntries(png.Width, png.Height, space, depth)}{extra} /Filter /FlateDecode {parameters}", png.Data, cancellationToken);
            return new PdfImage(this, number, png.Width, png.Height, 1);
        }

        pixels ??= png.Decode(cancellationToken);
        if (png.ColorType is 4 or 6)
        {
            int size = depth / 8, colorBytes = (png.Channels - 1) * size, step = colorBytes + size, count = pixels.Length / step;
            byte[] color = new byte[(long)count * colorBytes], alpha = new byte[(long)count * size];
            for (int i = 0; i < count; i++)
            {
                if (i % (1 << 20) == 0) cancellationToken.ThrowIfCancellationRequested();
                pixels.AsSpan(i * step, colorBytes).CopyTo(color.AsSpan(i * colorBytes));
                pixels.AsSpan(i * step + colorBytes, size).CopyTo(alpha.AsSpan(i * size));
            }

            pixels = color;
            extra  = SoftMask(alpha, png.Width, png.Height, depth, cancellationToken);
        }

        return AddSamples(pixels, png.Width, png.Height, space, depth, extra, cancellationToken);
    }

    private string PaletteMask(PngImage png, byte[] pixels, byte[] transparency, CancellationToken cancellationToken)
    {
        int depth = png.BitDepth, stride = pixels.Length / png.Height;
        var alpha = new byte[checked((long)png.Width * png.Height)];
        for (int y = 0; y < png.Height; y++)
        {
            if (y % 256 == 0) cancellationToken.ThrowIfCancellationRequested();
            for (int x = 0; x < png.Width; x++)
            {
                int index = pixels[y * stride + x * depth / 8] >> (8 - depth - x * depth % 8) & ((1 << depth) - 1);
                alpha[y * png.Width + x] = index < transparency.Length ? transparency[index] : (byte)255;
            }
        }

        return SoftMask(alpha, png.Width, png.Height, 8, cancellationToken);
    }

    /// <summary>Writes an image's opacity and returns the entry that refers to it, nothing when all of it is opaque.</summary>
    private string SoftMask(byte[] alpha, int width, int height, int depth, CancellationToken cancellationToken)
    {
        if (!alpha.AsSpan().ContainsAnyExcept((byte)255)) return "";
        return $" /SMask {_output.WriteCompressed(ImageEntries(width, height, "/DeviceGray", depth), alpha, cancellationToken)} 0 R";
    }

    private PdfImage AddSamples(ReadOnlySpan<byte> samples, int width, int height, string space, int depth, string extra, CancellationToken cancellationToken)
    {
        int number = _output.WriteCompressed(ImageEntries(width, height, space, depth) + extra, samples, cancellationToken);
        return new PdfImage(this, number, width, height, 1);
    }

    private static string ImageEntries(int width, int height, string space, int depth) =>
        $"/Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace {space} /BitsPerComponent {depth}";

    private string Information()
    {
        var entries = new StringBuilder("<<");
        void Add(string key, string? value)
        {
            if (!string.IsNullOrEmpty(value)) entries.Append($" /{key} {PdfOutput.TextString(value)}");
        }

        Add("Title", _options.Title);
        Add("Author", _options.Author);
        Add("Subject", _options.Subject);
        Add("Keywords", _options.Keywords);
        Add("Creator", _options.Creator);
        Add("Producer", _options.Producer);
        if (_options.Created is { } created) Add("CreationDate", created.ToUniversalTime().ToString("'D:'yyyyMMddHHmmss'Z'", CultureInfo.InvariantCulture));
        return entries.Append(" >>").ToString();
    }

    private void RequireOpen()
    {
        if (_finished) throw new InvalidOperationException("The document is finished.");
    }
}
