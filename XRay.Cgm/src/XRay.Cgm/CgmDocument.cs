using System.IO.Compression;
using XRay.Cgm.Internal;

namespace XRay.Cgm;

/// <summary>How a metafile is encoded.</summary>
public enum CgmEncoding
{
    /// <summary>ISO/IEC 8632-3, what almost every file uses.</summary>
    Binary,

    /// <summary>ISO/IEC 8632-4.</summary>
    ClearText,
}

/// <summary>
/// A Computer Graphics Metafile (ISO/IEC 8632): versions 1 to 4, WebCGM and the profiles of S1000D and ATA, in the binary and the
/// clear-text encoding, plain or compressed with gzip.
/// </summary>
/// <remarks>
/// An element that is damaged or not supported is skipped and reported in <see cref="Warnings"/>; a file cut short gives the pictures read
/// so far. Only data that is not a metafile, and data over a limit, throws <see cref="CgmFormatException"/>.
/// </remarks>
public sealed class CgmDocument
{
    private readonly List<CgmPicture> _pictures = [];
    private readonly List<string> _warnings = [];
    private string[] _fonts = [];

    private CgmDocument(CgmEncoding encoding) => Encoding = encoding;

    /// <summary>The name in BEGIN METAFILE, often the original file name.</summary>
    public string Name { get; internal set; } = "";

    /// <summary>METAFILE VERSION, 1 to 4.</summary>
    public int Version { get; internal set; } = 1;

    /// <summary>METAFILE DESCRIPTION: free text, in which profiles put pairs such as "ProfileId:WebCGM".</summary>
    public string Description { get; internal set; } = "";

    public CgmEncoding Encoding { get; }

    /// <summary>The names in FONT LIST.</summary>
    public IReadOnlyList<string> Fonts => _fonts;

    public IReadOnlyList<CgmPicture> Pictures => _pictures;

    /// <summary>What was skipped or read differently than the metafile meant. Each message appears once.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    internal int PictureCount => _pictures.Count;

    /// <summary>Whether data starts like a metafile. A few hundred bytes are enough. Compressed metafiles are not recognised: gzip does not say what it holds.</summary>
    public static bool IsCgm(ReadOnlySpan<byte> data) => Detect(data) is { } encoding && (encoding == CgmEncoding.ClearText || IsDescriptorNext(data));

    /// <summary>Reads a metafile.</summary>
    /// <exception cref="CgmFormatException">The data is not a metafile or exceeds a limit.</exception>
    public static CgmDocument Load(ReadOnlyMemory<byte> data, CgmLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new CgmLoadOptions();
        if (data.Span.StartsWith((ReadOnlySpan<byte>)[0x1F, 0x8B]))
        {
            data = Decompress(data, options, cancellationToken);
        }

        if (Detect(data.Span) is not { } encoding)
        {
            throw new CgmFormatException(IsCharacterEncoded(data.Span)
                ? "The metafile uses the character encoding (ISO/IEC 8632-2), which is not supported."
                : "The data is not a Computer Graphics Metafile.");
        }

        var document = new CgmDocument(encoding);
        var format = new NumberFormat();
        ElementReader reader = encoding == CgmEncoding.Binary ? new BinaryElementReader(data, format) : new ClearTextElementReader(data, format);
        new Interpreter(document, format, options, cancellationToken).Run(reader);
        return document;
    }

    /// <summary>Reads a metafile from a stream, from its current position to its end. The stream stays open.</summary>
    /// <exception cref="CgmFormatException">The data is not a metafile or exceeds a limit.</exception>
    public static CgmDocument Load(Stream stream, CgmLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new MemoryStream();
        Copy(stream, buffer, int.MaxValue - 1024, "The stream is too long to read into memory.", cancellationToken);
        return Load(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), options, cancellationToken);
    }

    /// <summary>Reads a metafile from a stream without blocking on it. The stream stays open.</summary>
    /// <exception cref="CgmFormatException">The data is not a metafile or exceeds a limit.</exception>
    public static async Task<CgmDocument> LoadAsync(Stream stream, CgmLoadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        return Load(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), options, cancellationToken);
    }

    private static ReadOnlyMemory<byte> Decompress(ReadOnlyMemory<byte> data, CgmLoadOptions options, CancellationToken token)
    {
        using var output = new MemoryStream();
        using var source = new MemoryStream(data.ToArray(), writable: false);
        using var gzip = new GZipStream(source, CompressionMode.Decompress);
        try
        {
            Copy(gzip, output, Math.Min(options.MaxDecompressedSize, int.MaxValue - 1024), "The compressed metafile expands to more than CgmLoadOptions.MaxDecompressedSize allows.", token);
        }
        catch (InvalidDataException e)
        {
            if (output.Length == 0)
            {
                throw new CgmFormatException("The compressed metafile is damaged.", e);
            }
        }

        return output.GetBuffer().AsMemory(0, (int)output.Length);
    }

    private static void Copy(Stream from, MemoryStream to, long limit, string message, CancellationToken token)
    {
        var block = new byte[81920];
        int read;
        while ((read = from.Read(block, 0, block.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            if (to.Length + read > limit)
            {
                throw new CgmFormatException(message);
            }

            to.Write(block, 0, read);
        }
    }

    private static CgmEncoding? Detect(ReadOnlySpan<byte> data)
    {
        // Binary: the header of BEGIN METAFILE is class 0, id 1 and any length in the last five bits.
        if (data.Length >= 2 && data[0] == 0 && (data[1] & 0xE0) == 0x20)
        {
            return CgmEncoding.Binary;
        }

        // Clear text: the word BEGMF, after white space and comments.
        var lexer = new ClearTextLexer(data[..Math.Min(data.Length, 4096)], 0);
        return lexer.Next(out var token) && token.Kind == TokenKind.Word && token.Length <= 32
            && ClearTextElementReader.Normalize(data.Slice(token.Start, token.Length)) == "BEGMF"
            ? CgmEncoding.ClearText
            : null;
    }

    /// <summary>
    /// The header of BEGIN METAFILE is eleven bits, which UTF-16 text can start with too. What follows the name of a metafile
    /// is its descriptor, an element of class 1; a name longer than the data at hand is given the benefit of the doubt.
    /// </summary>
    private static bool IsDescriptorNext(ReadOnlySpan<byte> data)
    {
        var length = data[1] & 0x1F;
        var next = 2;
        if (length == 0x1F)
        {
            if (data.Length < 4)
            {
                return false;
            }

            length = ((data[2] & 0x7F) << 8) | data[3];
            next = 4;
        }

        next += length + (length & 1);
        return next >= data.Length ? next > 2 : data[next] >> 4 == 1;
    }

    private static bool IsCharacterEncoded(ReadOnlySpan<byte> data) => data.Length > 4 && data[0] == 0x30 && data[1] == 0x20;

    internal void Add(CgmPicture picture) => _pictures.Add(picture);

    internal void AddWarning(string warning) => _warnings.Add(warning);

    internal void SetFonts(IEnumerable<string> names) => _fonts = [.. names];
}
