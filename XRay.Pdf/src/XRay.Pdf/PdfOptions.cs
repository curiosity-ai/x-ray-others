using XRay.Pdf.Filters;
using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.Security;
using Microsoft.Extensions.Logging;

namespace XRay.Pdf;

/// <summary>
/// The configuration of a <see cref="PdfEngine"/>, set fluently: <c>Use*</c> methods select an implementation or behavior,
/// <c>With*</c> methods set a value.
/// </summary>
/// <remarks>
/// An engine copies its options when it is constructed, so changing an options object afterwards does not change any engine built
/// from it. The properties are settable so the same type binds through the options pattern of dependency injection.
/// </remarks>
public sealed class PdfOptions
{
    /// <summary>The default of <see cref="MaxDecodedLength"/>: 1 GiB.</summary>
    public const long DefaultMaxDecodedLength = 1L << 30;

    /// <summary>The default of <see cref="StreamBufferLimit"/>: 64 MiB.</summary>
    public const long DefaultStreamBufferLimit = 64L << 20;

    /// <summary>The default of <see cref="RangeBlockSize"/>: 4 KiB.</summary>
    public const int DefaultRangeBlockSize = 4 * 1024;

    /// <summary>The default of <see cref="RangeCacheLimit"/>: 64 MiB.</summary>
    public const long DefaultRangeCacheLimit = 64L << 20;

    /// <summary>The default of <see cref="MaxImagePixels"/>: 2^28 (268,435,456) pixels, a 16384 x 16384 image.</summary>
    public const long DefaultMaxImagePixels = 1L << 28;

    /// <summary>The default of <see cref="ContentCacheBudget"/>: 32 MiB.</summary>
    public const long DefaultContentCacheBudget = 32L << 20;

    /// <summary>The default of <see cref="ImageCacheBudget"/>: 64 MiB.</summary>
    public const long DefaultImageCacheBudget = 64L << 20;

    /// <summary>The default of <see cref="GlyphCacheBudget"/>: 8 MiB.</summary>
    public const long DefaultGlyphCacheBudget = 8L << 20;

    /// <summary>The default of <see cref="DisplayListCacheBudget"/>: 32 MiB.</summary>
    public const long DefaultDisplayListCacheBudget = 32L << 20;

    /// <summary>The default of <see cref="MaxMeshVertices"/>: 2^22 (4,194,304) vertices.</summary>
    public const int DefaultMaxMeshVertices = 1 << 22;

    private readonly List<IStreamFilter> _filters = [];
    private readonly List<IStreamEncoder> _streamEncoders = [];
    private readonly List<ISecurityHandler> _securityHandlers = [];
    private readonly List<IFontProgramParser> _fontProgramParsers = [];
    private readonly List<IFontResolver> _fontResolvers = [];
    private List<IPlatformImageDecoder>? _platformImageDecoders;
    private HashSet<string>? _disabledPlatformImageDecoders;
    private long _maxDecodedLength = DefaultMaxDecodedLength;
    private long _streamBufferLimit = DefaultStreamBufferLimit;
    private int _rangeBlockSize = DefaultRangeBlockSize;
    private long _rangeCacheLimit = DefaultRangeCacheLimit;
    private long _maxImagePixels = DefaultMaxImagePixels;
    private long _contentCacheBudget = DefaultContentCacheBudget;
    private long _imageCacheBudget = DefaultImageCacheBudget;
    private long _glyphCacheBudget = DefaultGlyphCacheBudget;
    private long _displayListCacheBudget = DefaultDisplayListCacheBudget;
    private int _maxMeshVertices = DefaultMaxMeshVertices;
    private FilterRegistry? _imageCodecs;

    /// <summary>
    /// Initializes a new instance of the <see cref="PdfOptions"/> class with the defaults, including every managed image codec:
    /// <see cref="DctDecodeFilter"/>, <see cref="CcittFaxDecodeFilter"/>, <see cref="JpxDecodeFilter"/> and <see cref="Jbig2DecodeFilter"/>.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §7.4.6 to §7.4.9. An app that never decodes images and is trimmed (Native AOT) can start from
    /// <see cref="CreateWithoutImageCodecs"/> instead, so the codecs are not part of it.
    /// </remarks>
    public PdfOptions()
        : this(withoutImageCodecs: true)
    {
        UseImageCodecs();
    }

    // The constructor of CreateWithoutImageCodecs. It names no codec, so a trimmed app that only reaches it drops them; the parameter
    // only tells it apart from the public constructor.
    private PdfOptions(bool withoutImageCodecs)
    {
        _ = withoutImageCodecs;
    }

    /// <summary>
    /// Creates options with the defaults but no image codec: a stream whose filters include <c>DCTDecode</c>, <c>CCITTFaxDecode</c>,
    /// <c>JBIG2Decode</c> or <c>JPXDecode</c> is reported with <see cref="Diagnostics.FilterDiagnostics.FilterCodecNotRegistered"/>
    /// and left encoded from that filter on, like any stream this engine cannot decode.
    /// </summary>
    /// <returns>The options.</returns>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §7.4.6 to §7.4.9. For trimmed apps (Native AOT): the codecs are about 0.8 MB of an app that opens documents, and
    /// an app that never constructs options with <see cref="PdfOptions()"/>, never calls <see cref="UseImageCodecs"/> and never uses
    /// the entry points without options (<see cref="PdfDocument.Open(string)"/> and the like, which use the default options) does
    /// not carry them. Add back the codecs an app needs with <see cref="UseImageCodecs"/>, or one at a time with
    /// <see cref="UseFilter"/> (<c>UseFilter(new DctDecodeFilter())</c>).
    /// </para>
    /// <para>
    /// Without a codec, images in that encoding are not drawn and their pixels cannot be read; text, structure and everything else
    /// read as usual, and saving keeps the encoded data unchanged.
    /// </para>
    /// </remarks>
    public static PdfOptions CreateWithoutImageCodecs() => new(withoutImageCodecs: true);

    /// <summary>Gets or sets how deviations from the specification are treated. The default is <see cref="PdfReadingMode.Lenient"/>.</summary>
    /// <remarks>Lenient by default: a deviation is repaired and recorded as a diagnostic; strict mode throws instead.</remarks>
    public PdfReadingMode ReadingMode { get; set; } = PdfReadingMode.Lenient;

    /// <summary>Repairs deviations and records them as diagnostics on the document. The default.</summary>
    /// <returns>These options.</returns>
    public PdfOptions UseLenient()
    {
        ReadingMode = PdfReadingMode.Lenient;
        return this;
    }

    /// <summary>Throws a <see cref="Diagnostics.DiagnosticException"/> for the first deviation.</summary>
    /// <returns>These options.</returns>
    public PdfOptions UseStrict()
    {
        ReadingMode = PdfReadingMode.Strict;
        return this;
    }

    /// <summary>Gets or sets the most bytes one stream may decode to; longer output is truncated with a diagnostic. Default 1 GiB.</summary>
    /// <remarks>
    /// ISO 32000-2 §7.4. Guards against decompression bombs; a stream's <c>DL</c> entry is only a hint (§7.3.8.2, Table 5). It also
    /// bounds the composited frames of one GIF or WebP animation together (<see cref="PdfDocument.CreateImagesFromGif"/>,
    /// <see cref="PdfDocument.CreateImagesFromWebP"/>), at four bytes a pixel: the animation ends before the frame that would pass it.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public long MaxDecodedLength
    {
        get => _maxDecodedLength;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxDecodedLength = value;
        }
    }

    /// <summary>
    /// Gets the filters registered with <see cref="UseFilter"/> (and with <see cref="UseImageCodecs"/> after another registration),
    /// in registration order. The image codecs registered first are not copied here: they are the shared registry
    /// <see cref="CreateFilterRegistry"/> starts from, so default options allocate nothing for them.
    /// </summary>
    /// <remarks>ISO 32000-2 §7.4.1. Not public, so configuration binding never sees it; filters are code, set with <see cref="UseFilter"/>.</remarks>
    internal IReadOnlyList<IStreamFilter> Filters => _filters;

    /// <summary>
    /// Builds the registry an engine takes: the shared one when the options register exactly the image codecs or nothing at all, so
    /// the common cases build no dictionary.
    /// </summary>
    /// <returns>The registry.</returns>
    internal FilterRegistry CreateFilterRegistry() =>
        _filters.Count == 0 ? _imageCodecs ?? FilterRegistry.WithoutImageCodecs
        : _imageCodecs is null ? FilterRegistry.Create(_filters)
        : FilterRegistry.Create(_imageCodecs.Registrations.Concat(_filters));

    /// <summary>
    /// Uses the managed image codecs, <see cref="DctDecodeFilter"/>, <see cref="CcittFaxDecodeFilter"/>, <see cref="JpxDecodeFilter"/>
    /// and <see cref="Jbig2DecodeFilter"/>, for the streams that name them, as <see cref="UseFilter"/> would with each: a later
    /// registration of the same name wins. <see cref="PdfOptions()"/> already does; this is for options from
    /// <see cref="CreateWithoutImageCodecs"/>.
    /// </summary>
    /// <returns>These options.</returns>
    /// <remarks>ISO 32000-2 §7.4.6 to §7.4.9. The filter extension point.</remarks>
    public PdfOptions UseImageCodecs()
    {
        if (_filters.Count == 0)
        {
            // Nothing registered after them could be replaced: start from the shared registry instead of copying the codecs.
            _imageCodecs = ImageCodecRegistry.All;
        }
        else
        {
            _filters.AddRange(ImageCodecRegistry.Codecs);
        }

        return this;
    }

    /// <summary>
    /// Uses <paramref name="filter"/> for every stream whose <c>Filter</c> entry names <see cref="IStreamFilter.Name"/>, replacing the
    /// managed default of that name or adding a filter the defaults lack. A later registration of the same name wins.
    /// </summary>
    /// <param name="filter">The filter. Shared by every document and thread of the engine: it must keep no state between calls.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentException">
    /// The filter's name is <c>Crypt</c>, which the security handler decodes (§7.4.10), or an inline-image abbreviation such as
    /// <c>Fl</c> (§8.9.7, Table 92), which is always read as the full name it stands for.
    /// </exception>
    /// <remarks>ISO 32000-2 §7.4.1. The filter extension point.</remarks>
    public PdfOptions UseFilter(IStreamFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        CosName name = filter.Name ?? throw new ArgumentException("The filter has no name.", nameof(filter));
        if (name.Equals(FilterNames.Crypt) || InlineImageAbbreviations.TryExpandFilter(name, out _))
        {
            throw new ArgumentException(
                $"A filter cannot be registered under /{name.Value}: Crypt belongs to the security handler and abbreviations are read as full names.",
                nameof(filter));
        }

        _filters.Add(filter);
        return this;
    }

    /// <summary>Gets the platform image decoders registered with <see cref="UsePlatformImageDecoder"/> and not turned off, in registration order.</summary>
    /// <remarks>Not public, so configuration binding never sees it; decoders are code, set with <see cref="UsePlatformImageDecoder"/>.</remarks>
    internal IEnumerable<IPlatformImageDecoder> PlatformImageDecoders =>
        _platformImageDecoders?.Where(decoder => _disabledPlatformImageDecoders?.Contains(decoder.Name) != true) ?? [];

    /// <summary>Gets a value indicating whether any platform image decoder is registered.</summary>
    internal bool HasPlatformImageDecoders => _platformImageDecoders is { Count: > 0 };

    /// <summary>
    /// Offers the images a viewer is about to draw to <paramref name="decoder"/>, a platform's own decoder, before the managed codec:
    /// asynchronously, before a tile is drawn (<see cref="Rendering.DisplayList.PrefetchImagesAsync"/>). Registering the same decoder
    /// twice has no further effect; with several, the first that takes an image decodes it.
    /// </summary>
    /// <param name="decoder">The decoder. Shared by every document and thread of the engine.</param>
    /// <returns>These options.</returns>
    /// <remarks>
    /// ISO 32000-2 §7.4.8. The platform image decoder extension point; the managed codecs stay the default and the fallback, and the
    /// only decoders of <see cref="PdfImage.Decode()"/>, text extraction and export. Turn decoders off with
    /// <see cref="WithPlatformImageDecoding"/> (all) or <see cref="WithPlatformImageDecoder"/> (one).
    /// </remarks>
    public PdfOptions UsePlatformImageDecoder(IPlatformImageDecoder decoder)
    {
        ArgumentNullException.ThrowIfNull(decoder);
        _ = decoder.Name ?? throw new ArgumentException("The platform image decoder has no name.", nameof(decoder));
        _platformImageDecoders ??= [];
        if (!_platformImageDecoders.Contains(decoder))
        {
            _platformImageDecoders.Add(decoder);
        }

        return this;
    }

    /// <summary>Gets or sets a value indicating whether platform image decoders are used at all. The default is <see langword="true"/>.</summary>
    /// <remarks>
    /// ISO 32000-2 §7.4.8. Off, every image decodes with the managed codecs, as if no decoder were registered with
    /// <see cref="UsePlatformImageDecoder"/>.
    /// </remarks>
    public bool PlatformImageDecoding { get; set; } = true;

    /// <summary>Sets <see cref="PlatformImageDecoding"/>.</summary>
    /// <param name="enabled"><see langword="false"/> to decode every image with the managed codecs.</param>
    /// <returns>These options.</returns>
    public PdfOptions WithPlatformImageDecoding(bool enabled)
    {
        PlatformImageDecoding = enabled;
        return this;
    }

    /// <summary>Decodes every image with the managed codecs, whatever decoders are registered: <see cref="WithPlatformImageDecoding"/> with <see langword="false"/>.</summary>
    /// <returns>These options.</returns>
    public PdfOptions UseManagedImageDecoding() => WithPlatformImageDecoding(false);

    /// <summary>Turns one registered platform image decoder off, or on again, by its <see cref="IPlatformImageDecoder.Name"/>.</summary>
    /// <param name="name">The decoder's name.</param>
    /// <param name="enabled"><see langword="false"/> to leave the decoder out; <see langword="true"/> (every decoder's default) to use it.</param>
    /// <returns>These options.</returns>
    public PdfOptions WithPlatformImageDecoder(string name, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (enabled)
        {
            _disabledPlatformImageDecoders?.Remove(name);
        }
        else
        {
            (_disabledPlatformImageDecoders ??= new HashSet<string>(StringComparer.Ordinal)).Add(name);
        }

        return this;
    }

    /// <summary>
    /// Gets or sets a value indicating whether every platform decode is checked against the managed codec. The default is
    /// <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §7.4.8. For tests and diagnosis: each image a platform decoder returns is also decoded with the managed codec at
    /// the same reduction, and the document records <c>PlatformImageVerified</c> (Information) or, when the difference exceeds the
    /// decoder's <see cref="IPlatformImageDecoder.Fidelity"/>, <c>PlatformImageMismatch</c> (Warning), each with the largest
    /// difference, the PSNR and the share of pixels more than 2 levels apart. The platform's samples are still the ones drawn.
    /// </remarks>
    public bool VerifyPlatformImageDecoder { get; set; }

    /// <summary>Sets <see cref="VerifyPlatformImageDecoder"/>.</summary>
    /// <param name="verify"><see langword="true"/> to check every platform decode against the managed codec.</param>
    /// <returns>These options.</returns>
    public PdfOptions WithPlatformImageVerification(bool verify)
    {
        VerifyPlatformImageDecoder = verify;
        return this;
    }

    /// <summary>Gets the encoders registered with <see cref="UseStreamEncoder"/>, in registration order.</summary>
    /// <remarks>ISO 32000-2 §7.4.1. Not public, so configuration binding never sees it; encoders are code, set with <see cref="UseStreamEncoder"/>.</remarks>
    internal IReadOnlyList<IStreamEncoder> StreamEncoders => _streamEncoders;

    /// <summary>
    /// Uses <paramref name="encoder"/> to write data for the filter its <see cref="IStreamEncoder.Name"/> names, replacing the managed
    /// default of that name (<see cref="FlateEncoder"/>, <see cref="AsciiHexEncoder"/>, <see cref="Ascii85Encoder"/>,
    /// <see cref="RunLengthEncoder"/>) or adding an encoder the defaults lack. A later registration of the same name wins. Saving
    /// compresses streams with the encoder registered for <c>FlateDecode</c>.
    /// </summary>
    /// <param name="encoder">The encoder. Shared by every document and thread of the engine: it must keep no state between calls.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentException">
    /// The encoder's name is <c>Crypt</c>, which the security handler applies (§7.4.10), or an inline-image abbreviation such as
    /// <c>Fl</c> (§8.9.7, Table 92).
    /// </exception>
    /// <remarks>ISO 32000-2 §7.4.1. The encoding half of the filter extension point, separate from <see cref="UseFilter"/>.</remarks>
    public PdfOptions UseStreamEncoder(IStreamEncoder encoder)
    {
        ArgumentNullException.ThrowIfNull(encoder);
        CosName name = encoder.Name ?? throw new ArgumentException("The encoder has no name.", nameof(encoder));
        if (name.Equals(FilterNames.Crypt) || InlineImageAbbreviations.TryExpandFilter(name, out _))
        {
            throw new ArgumentException(
                $"An encoder cannot be registered under /{name.Value}: Crypt belongs to the security handler and abbreviations are not stream filter names.",
                nameof(encoder));
        }

        _streamEncoders.Add(encoder);
        return this;
    }

    /// <summary>
    /// Gets or sets the most pixels (width x height) one image may have; a larger image is not decoded, with a diagnostic. Default
    /// 2^28. The bytes of its samples are also limited by <see cref="MaxDecodedLength"/>.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §8.9.5.1, Table 87: <c>Width</c> and <c>Height</c> come from the file, so a few bytes can claim an image of any
    /// size; the limit is checked before any memory is taken.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public long MaxImagePixels
    {
        get => _maxImagePixels;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxImagePixels = value;
        }
    }

    /// <summary>Sets <see cref="MaxImagePixels"/>.</summary>
    /// <param name="maxPixels">The most pixels one image may have.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxPixels"/> is not positive.</exception>
    /// <remarks>ISO 32000-2 §8.9.5.1.</remarks>
    public PdfOptions WithMaxImagePixels(long maxPixels)
    {
        MaxImagePixels = maxPixels;
        return this;
    }

    /// <summary>
    /// Gets or sets the most bytes of decoded content streams (pages, form XObjects, tiling patterns, Type 3 glyphs) a document keeps
    /// for its next content run; the least recently used are dropped beyond it and decoded again when needed. Zero keeps none. Default
    /// 32 MiB.
    /// </summary>
    /// <remarks>
    /// Spec #33 viewer capability 13; ISO 32000-2 §7.8.2 (content streams, decoded through their filters, §7.4). Observed through
    /// <see cref="PdfDocument.CacheStatistics"/> (<see cref="PdfDocumentCacheStatistics.Content"/>). Changes nothing a run produces.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public long ContentCacheBudget
    {
        get => _contentCacheBudget;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _contentCacheBudget = value;
        }
    }

    /// <summary>Sets <see cref="ContentCacheBudget"/>.</summary>
    /// <param name="budget">The most bytes of decoded content a document keeps; zero for none.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="budget"/> is negative.</exception>
    /// <remarks>Spec #33 viewer capability 13; ISO 32000-2 §7.8.2.</remarks>
    public PdfOptions WithContentCacheBudget(long budget)
    {
        ContentCacheBudget = budget;
        return this;
    }

    /// <summary>
    /// Gets or sets the most bytes of decoded images (image XObjects with their masks, soft masks and colour tables, and stencil masks)
    /// a document keeps for its next display lists; the least recently used are dropped beyond it and decoded again when painted. An
    /// image larger than the budget is decoded for each list that paints it. Zero keeps none: each list decodes its own. Default
    /// 64 MiB.
    /// </summary>
    /// <remarks>
    /// Spec #33 viewer capability 13; ISO 32000-2 §8.9.5 (image XObjects), §8.9.6 and §11.6.5 (masks). Observed through
    /// <see cref="PdfDocument.CacheStatistics"/> (<see cref="PdfDocumentCacheStatistics.Images"/>). A display list holds the images it
    /// paints whatever this budget, so a list kept by the caller keeps its images alive after they leave the cache.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public long ImageCacheBudget
    {
        get => _imageCacheBudget;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _imageCacheBudget = value;
        }
    }

    /// <summary>Sets <see cref="ImageCacheBudget"/>.</summary>
    /// <param name="budget">The most bytes of decoded images a document keeps; zero for none.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="budget"/> is negative.</exception>
    /// <remarks>Spec #33 viewer capability 13; ISO 32000-2 §8.9.5.</remarks>
    public PdfOptions WithImageCacheBudget(long budget)
    {
        ImageCacheBudget = budget;
        return this;
    }

    /// <summary>
    /// Gets or sets the most bytes of glyph outlines a document keeps once read from its font programs; the least recently used are
    /// dropped beyond it and read again when shown. Zero keeps none: each display list reads its own. Default 8 MiB.
    /// </summary>
    /// <remarks>
    /// Spec #33 viewer capability 13; ISO 32000-2 §9.2.4 (glyph descriptions in font programs). Observed through
    /// <see cref="PdfDocument.CacheStatistics"/> (<see cref="PdfDocumentCacheStatistics.Glyphs"/>).
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public long GlyphCacheBudget
    {
        get => _glyphCacheBudget;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _glyphCacheBudget = value;
        }
    }

    /// <summary>Sets <see cref="GlyphCacheBudget"/>.</summary>
    /// <param name="budget">The most bytes of glyph outlines a document keeps; zero for none.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="budget"/> is negative.</exception>
    /// <remarks>Spec #33 viewer capability 13; ISO 32000-2 §9.2.4.</remarks>
    public PdfOptions WithGlyphCacheBudget(long budget)
    {
        GlyphCacheBudget = budget;
        return this;
    }

    /// <summary>
    /// Gets or sets the most bytes of display lists a document keeps, so that rendering a page again (another zoom, another tile)
    /// reuses its list while the document is unchanged; the least recently used are dropped beyond it. A list is charged its tables
    /// and the images it holds. Zero keeps none: <see cref="PdfPage.CreateDisplayList()"/> builds a new list on every call. Default
    /// 32 MiB.
    /// </summary>
    /// <remarks>
    /// Spec #33 viewer capability 13. Observed through <see cref="PdfDocument.CacheStatistics"/>
    /// (<see cref="PdfDocumentCacheStatistics.DisplayLists"/>).
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public long DisplayListCacheBudget
    {
        get => _displayListCacheBudget;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _displayListCacheBudget = value;
        }
    }

    /// <summary>Sets <see cref="DisplayListCacheBudget"/>.</summary>
    /// <param name="budget">The most bytes of display lists a document keeps; zero for none.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="budget"/> is negative.</exception>
    /// <remarks>Spec #33 viewer capability 13.</remarks>
    public PdfOptions WithDisplayListCacheBudget(long budget)
    {
        DisplayListCacheBudget = budget;
        return this;
    }

    /// <summary>
    /// Gets or sets the most vertices one mesh shading (Types 4 to 7) decodes, a patch counting as 16; the rest of a larger mesh is
    /// dropped with a <c>MeshSizeExceeded</c> diagnostic. Default 2^22.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §8.7.4.5.5 to §8.7.4.5.8: a mesh is as long as its stream, so a small compressed stream can decode to more
    /// triangles or patches than a page can usefully show; the limit bounds the memory and the time one shading takes. The data is
    /// also limited by <see cref="MaxDecodedLength"/>.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public int MaxMeshVertices
    {
        get => _maxMeshVertices;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxMeshVertices = value;
        }
    }

    /// <summary>Sets <see cref="MaxMeshVertices"/>.</summary>
    /// <param name="maxVertices">The most vertices one mesh shading decodes.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxVertices"/> is not positive.</exception>
    /// <remarks>ISO 32000-2 §8.7.4.5.5 to §8.7.4.5.8.</remarks>
    public PdfOptions WithMaxMeshVertices(int maxVertices)
    {
        MaxMeshVertices = maxVertices;
        return this;
    }

    /// <summary>Sets <see cref="MaxDecodedLength"/>.</summary>
    /// <param name="maxLength">The most bytes one stream may decode to.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxLength"/> is not positive.</exception>
    /// <remarks>ISO 32000-2 §7.4.</remarks>
    public PdfOptions WithMaxDecodedLength(long maxLength)
    {
        MaxDecodedLength = maxLength;
        return this;
    }

    /// <summary>
    /// Gets or sets how many bytes of a non-seekable stream are copied into memory when a document is opened from it; a longer stream
    /// is copied into a temporary file, deleted when the document is disposed, and read from there. Default 64 MiB.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §7.5.1: a file is read at random through its cross-reference table, starting from its end, which a non-seekable
    /// stream cannot do, so it is copied once at the open boundary. A seekable stream, a path and bytes are never copied: they are
    /// read in place or memory-mapped as objects are used.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public long StreamBufferLimit
    {
        get => _streamBufferLimit;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _streamBufferLimit = value;
        }
    }

    /// <summary>Sets <see cref="StreamBufferLimit"/>.</summary>
    /// <param name="limit">How many bytes of a non-seekable stream to copy into memory; 0 always uses a temporary file.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is negative.</exception>
    /// <remarks>ISO 32000-2 §7.5.1.</remarks>
    public PdfOptions WithStreamBufferLimit(long limit)
    {
        StreamBufferLimit = limit;
        return this;
    }

    /// <summary>
    /// Gets or sets the unit a remote file is fetched and cached in, in bytes: every request covers whole blocks. Default 4 KiB.
    /// </summary>
    /// <remarks>
    /// Spec #33, viewer capability 5; ISO 32000-2 §7.5.4 (random access through the cross-reference table). Applies to documents opened
    /// with <see cref="PdfEngine.OpenAsync(System.Net.Http.HttpClient, Uri, CancellationToken)"/>. A small block wastes little around
    /// each small object (a page object is a few hundred bytes); a large object is fetched in one request whatever the block size.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 512 or more than 16 MiB.</exception>
    public int RangeBlockSize
    {
        get => _rangeBlockSize;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 512);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 16 << 20);
            _rangeBlockSize = value;
        }
    }

    /// <summary>Sets <see cref="RangeBlockSize"/>.</summary>
    /// <param name="blockSize">The size of a fetched and cached block, in bytes.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="blockSize"/> is less than 512 or more than 16 MiB.</exception>
    /// <remarks>Spec #33, viewer capability 5.</remarks>
    public PdfOptions WithRangeBlockSize(int blockSize)
    {
        RangeBlockSize = blockSize;
        return this;
    }

    /// <summary>
    /// Gets or sets the most bytes of a remote file a document keeps cached; the least recently used blocks are dropped beyond it and
    /// fetched again when needed. Default 64 MiB.
    /// </summary>
    /// <remarks>
    /// Spec #33, viewer capability 5. Parsed objects are kept by the document whatever this limit; the cache holds the bytes stream data
    /// is read from. Where <see cref="SynchronousRangeFetch"/> is off, a page's objects must fit in the cache between its
    /// <see cref="PdfPage.PrefetchAsync"/> and its reading.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public long RangeCacheLimit
    {
        get => _rangeCacheLimit;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _rangeCacheLimit = value;
        }
    }

    /// <summary>Sets <see cref="RangeCacheLimit"/>.</summary>
    /// <param name="limit">The most bytes of a remote file kept cached.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is not positive.</exception>
    /// <remarks>Spec #33, viewer capability 5.</remarks>
    public PdfOptions WithRangeCacheLimit(long limit)
    {
        RangeCacheLimit = limit;
        return this;
    }

    /// <summary>
    /// Gets or sets whether a synchronous read of a remote document that needs bytes not yet fetched blocks on the request. When off,
    /// the read throws <see cref="PdfRangeNotLoadedException"/>, and a page is read after awaiting its <see cref="PdfPage.PrefetchAsync"/>.
    /// On by default, except on the browser platform (and WASI), which cannot block on HTTP; turning it on there has no effect.
    /// </summary>
    /// <remarks>Spec #33, viewer capability 5 (the asynchronous prefetch boundary).</remarks>
    public bool SynchronousRangeFetch { get; set; } = !OperatingSystem.IsBrowser() && !OperatingSystem.IsWasi();

    /// <summary>Sets <see cref="SynchronousRangeFetch"/>.</summary>
    /// <param name="enabled">Whether a synchronous read may block on fetching what it misses.</param>
    /// <returns>These options.</returns>
    /// <remarks>Spec #33, viewer capability 5.</remarks>
    public PdfOptions WithSynchronousRangeFetch(bool enabled)
    {
        SynchronousRangeFetch = enabled;
        return this;
    }

    /// <summary>Gets the logger factory set by <see cref="UseLoggerFactory"/>, or <see langword="null"/>.</summary>
    /// <remarks>Not a property, so configuration binding never sees it.</remarks>
    internal ILoggerFactory? LoggerFactory { get; private set; }

    /// <summary>
    /// Logs every diagnostic through <paramref name="loggerFactory"/> as well as recording it on the document. Without it, an engine
    /// built through dependency injection logs through the container's logger factory and any other engine logs nothing.
    /// </summary>
    /// <param name="loggerFactory">The logger factory, or <see langword="null"/> to use the container's or none.</param>
    /// <returns>These options.</returns>
    /// <remarks>
    /// Spec #33, user story 45. Diagnostics are logged under the category <c>XRay.Pdf.PdfDocument</c> with event id 1,
    /// <c>Diagnostic</c>, at <see cref="LogLevel.Warning"/> or <see cref="LogLevel.Error"/> after their severity, with the structured
    /// values <c>Code</c>, <c>Severity</c>, <c>Offset</c>, <c>ObjectReference</c> and <c>Message</c>. In strict mode the deviation is
    /// logged before it is thrown.
    /// </remarks>
    public PdfOptions UseLoggerFactory(ILoggerFactory? loggerFactory)
    {
        LoggerFactory = loggerFactory;
        return this;
    }

    /// <summary>Gets the clock set with <see cref="UseTimeProvider"/>; <see cref="TimeProvider.System"/> otherwise.</summary>
    /// <remarks>Not public, so configuration binding never sees it.</remarks>
    internal TimeProvider TimeProvider { get; private set; } = TimeProvider.System;

    /// <summary>
    /// Uses <paramref name="timeProvider"/> as the clock that dates what the engine writes, such as the modification date a save
    /// records (ISO 32000-2 §14.3.4), in place of <see cref="TimeProvider.System"/>.
    /// </summary>
    /// <param name="timeProvider">The clock; dates are written in its local time zone.</param>
    /// <returns>These options.</returns>
    /// <remarks>ISO 32000-2 §14.3.3 and §14.3.4. A fixed clock makes saved files reproducible.</remarks>
    public PdfOptions UseTimeProvider(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        TimeProvider = timeProvider;
        return this;
    }

    /// <summary>Gets the colour management set with <see cref="UseColorManagement"/>; <see cref="ManagedColorManagement.Default"/> otherwise.</summary>
    /// <remarks>Not public, so configuration binding never sees it.</remarks>
    internal IColorManagement ColorManagement { get; private set; } = ManagedColorManagement.Default;

    /// <summary>
    /// Uses <paramref name="colorManagement"/> to convert colours of device, CIE-based and ICCBased spaces to device colours, in place
    /// of <see cref="ManagedColorManagement.Default"/>.
    /// </summary>
    /// <param name="colorManagement">The colour management. Shared by every document and thread of the engine.</param>
    /// <returns>These options.</returns>
    /// <remarks>ISO 32000-2 §8.6.5, §10.3 and §10.4. The colour-management extension point.</remarks>
    public PdfOptions UseColorManagement(IColorManagement colorManagement)
    {
        ArgumentNullException.ThrowIfNull(colorManagement);
        ColorManagement = colorManagement;
        return this;
    }

    /// <summary>Gets the security handlers registered with <see cref="UseSecurityHandler"/>, in order.</summary>
    /// <remarks>Not public, so configuration binding never sees it.</remarks>
    internal IReadOnlyList<ISecurityHandler> SecurityHandlers => _securityHandlers;

    /// <summary>Gets the credentials set by <see cref="WithPassword"/> or <see cref="WithCredentials"/>, or <see langword="null"/>.</summary>
    /// <remarks>Not public, so configuration binding never sees a password.</remarks>
    internal PdfCredentials? Credentials { get; private set; }

    /// <summary>
    /// Uses <paramref name="handler"/> for encrypted documents whose encryption dictionary's <c>Filter</c> is
    /// <see cref="ISecurityHandler.Filter"/>, or whose <c>SubFilter</c> it lists, replacing the default of that name
    /// (<see cref="StandardSecurityHandler"/> for <c>Standard</c>). A later registration of the same name wins.
    /// </summary>
    /// <param name="handler">The handler. Shared by every document and thread of the engine: it must keep no state between calls.</param>
    /// <returns>These options.</returns>
    /// <remarks>ISO 32000-2 §7.6.2, Table 20. The security handler extension point.</remarks>
    public PdfOptions UseSecurityHandler(ISecurityHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _ = handler.Filter ?? throw new ArgumentException("The security handler has no Filter name.", nameof(handler));
        _securityHandlers.Add(handler);
        return this;
    }

    /// <summary>Offers <paramref name="password"/> to every encrypted document opened without credentials of its own.</summary>
    /// <param name="password">The user or owner password; <see langword="null"/> or empty for the default user password only.</param>
    /// <returns>These options.</returns>
    /// <remarks>
    /// ISO 32000-2 §7.6.4.1. To give each document its own password, pass it to <see cref="PdfEngine.Open(string, PdfCredentials)"/>
    /// instead. A password that opens neither as the user nor as the owner password makes opening throw <see cref="PdfPasswordException"/>,
    /// unless the document opens without one.
    /// </remarks>
    public PdfOptions WithPassword(string? password)
    {
        Credentials = string.IsNullOrEmpty(password) ? null : new PdfPassword(password);
        return this;
    }

    /// <summary>Gets the font program parsers registered with <see cref="UseFontProgramParser"/>, in registration order.</summary>
    /// <remarks>ISO 32000-2 §9.9. Not public, so configuration binding never sees it; parsers are code.</remarks>
    internal IReadOnlyList<IFontProgramParser> FontProgramParsers => _fontProgramParsers;

    /// <summary>
    /// Uses <paramref name="parser"/> for embedded font programs, tried before the managed defaults and before parsers registered
    /// earlier: the first parser whose <see cref="IFontProgramParser.CanParse"/> accepts a program's bytes reads it, so a parser for a
    /// format the defaults read replaces them, and a parser for a new format adds it.
    /// </summary>
    /// <param name="parser">The parser. Shared by every document and thread of the engine: it must keep no state between calls.</param>
    /// <returns>These options.</returns>
    /// <remarks>ISO 32000-2 §9.9. The font program parser extension point; the managed default reads TrueType programs.</remarks>
    public PdfOptions UseFontProgramParser(IFontProgramParser parser)
    {
        ArgumentNullException.ThrowIfNull(parser);
        _fontProgramParsers.Add(parser);
        return this;
    }

    /// <summary>Gets the font resolvers registered with <see cref="UseFontResolver"/>, in registration order.</summary>
    /// <remarks>ISO 32000-2 §9.6.2.2. Not public, so configuration binding never sees it; resolvers are code.</remarks>
    internal IReadOnlyList<IFontResolver> FontResolvers => _fontResolvers;

    /// <summary>Gets the operating system's font resolver, asked after the registered ones; <see langword="null"/> when turned off.</summary>
    /// <remarks>Not public, so configuration binding never sees it.</remarks>
    internal IFontResolver? SystemFontResolver { get; private set; } = Fonts.SystemFontResolver.Shared;

    /// <summary>
    /// Uses <paramref name="resolver"/> to find font programs for fonts that are not embedded, and named font resources (predefined
    /// CMaps, CID-to-Unicode tables). Resolvers are asked in registration order, all before the operating system's fonts; the first
    /// answer wins.
    /// </summary>
    /// <param name="resolver">The resolver. Shared by every document and thread of the engine: it must keep no state between calls.</param>
    /// <returns>These options.</returns>
    /// <remarks>
    /// ISO 32000-2 §9.6.2.2, §9.7.5.2 and §9.8. The font resolver extension point. The Standard 14
    /// fonts package registers its resolver with one call, <c>UseStandard14Fonts()</c>.
    /// </remarks>
    public PdfOptions UseFontResolver(IFontResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        _fontResolvers.Add(resolver);
        return this;
    }

    /// <summary>
    /// Uses <paramref name="resolver"/> in place of the operating system's fonts (<see cref="Fonts.SystemFontResolver"/>), asked after
    /// every resolver registered with <see cref="UseFontResolver"/>; <see langword="null"/> asks no operating-system fonts at all, so
    /// output does not depend on the machine.
    /// </summary>
    /// <param name="resolver">The resolver, or <see langword="null"/> for none.</param>
    /// <returns>These options.</returns>
    /// <remarks>ISO 32000-2 §9.5 NOTE 5 and §9.6.2.2. The default reads the platform's font directories, lazily, on the first font no other resolver has.</remarks>
    public PdfOptions UseSystemFontResolver(IFontResolver? resolver)
    {
        SystemFontResolver = resolver;
        return this;
    }

    /// <summary>
    /// Gets or sets the file where the default operating-system font resolver keeps the index of the font files it has read, so a
    /// later process finds installed fonts without reading their files again; <see langword="null"/> (the default) keeps no index and
    /// writes nothing.
    /// </summary>
    /// <remarks>
    /// The file is created, with its directory, after the first font the operating system's fonts are asked for, and
    /// rewritten when more font files have been read. Font files added, removed or changed since are read again, so the index never
    /// changes which font is found. Engines with the same path share one resolver in the process. Applies only to the default
    /// resolver: one set with <see cref="UseSystemFontResolver"/> keeps its own index (<see cref="Fonts.SystemFontResolver.IndexPath"/>).
    /// </remarks>
    public string? SystemFontIndexPath { get; set; }

    /// <summary>Sets <see cref="SystemFontIndexPath"/>.</summary>
    /// <param name="path">The index file, or <see langword="null"/> to keep none.</param>
    /// <returns>These options.</returns>
    /// <remarks>See <see cref="SystemFontIndexPath"/>.</remarks>
    public PdfOptions WithSystemFontIndexPath(string? path)
    {
        SystemFontIndexPath = path;
        return this;
    }

    /// <summary>Offers <paramref name="credentials"/> to every encrypted document opened without credentials of its own.</summary>
    /// <param name="credentials">The credentials, or <see langword="null"/> for none.</param>
    /// <returns>These options.</returns>
    /// <remarks>ISO 32000-2 §7.6.4 and §7.6.5: a password for the standard security handler, a certificate for a public-key handler.</remarks>
    public PdfOptions WithCredentials(PdfCredentials? credentials)
    {
        Credentials = credentials;
        return this;
    }
}
