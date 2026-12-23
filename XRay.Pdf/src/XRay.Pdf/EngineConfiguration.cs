using XRay.Pdf.Caching;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters;
using XRay.Pdf.Fonts;
using XRay.Pdf.Fonts.Resolution;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.IO;
using XRay.Pdf.Security;
using Microsoft.Extensions.Logging;

namespace XRay.Pdf;

/// <summary>
/// The immutable snapshot of <see cref="PdfOptions"/> an engine takes at construction and every document it opens reads from.
/// </summary>
/// <remarks>
/// Each option a later issue adds (filters #38, security handlers #42, sources and limits #45, logging #46) gets a field here,
/// copied from the options in <see cref="From"/>, so no engine ever observes a change made to an options object after it was built.
/// </remarks>
internal sealed class EngineConfiguration
{
    private EngineConfiguration(PdfReadingMode readingMode) => ReadingMode = readingMode;

    /// <summary>Gets how deviations are treated.</summary>
    public PdfReadingMode ReadingMode { get; }

    /// <summary>
    /// Gets what sees each diagnostic as it is recorded, before strict mode throws it: the logger, or <see langword="null"/> when
    /// nothing logs, so a document without logging pays nothing.
    /// </summary>
    public Action<Diagnostic>? DiagnosticObserver { get; private set; }

    /// <summary>
    /// Gets the logger lazy loading is traced through (issue 45 upstream: <c>ObjectParsed</c>, <c>ObjectStreamDecoded</c>), or
    /// <see langword="null"/> when nothing logs.
    /// </summary>
    public ILogger? Logger { get; private init; }

    /// <summary>Gets the filters by name: the built-in filters with the options' registrations, image codecs included, applied.</summary>
    public FilterRegistry Filters { get; private init; } = FilterRegistry.WithoutImageCodecs;

    /// <summary>Gets the encoders by filter name: the managed defaults with the options' registrations applied.</summary>
    public StreamEncoderRegistry StreamEncoders { get; private init; } = StreamEncoderRegistry.Default;

    /// <summary>Gets the most bytes one stream may decode to.</summary>
    public long MaxDecodedLength { get; private init; } = PdfOptions.DefaultMaxDecodedLength;

    /// <summary>Gets the security handlers: the standard handler with the options' registrations applied.</summary>
    public SecurityHandlerRegistry SecurityHandlers { get; private init; } = SecurityHandlerRegistry.Default;

    /// <summary>Gets the credentials offered to encrypted documents opened without their own.</summary>
    public PdfCredentials? Credentials { get; private init; }

    /// <summary>Gets the font program parsers: the options' registrations, newest first, then the managed defaults.</summary>
    public FontProgramParserRegistry FontProgramParsers { get; private init; } = FontProgramParserRegistry.Default;

    /// <summary>Gets the font resolvers: the options' registrations, in order, then the operating system's.</summary>
    public required FontResolverChain FontResolvers { get; init; }

    /// <summary>Gets the colour management colours are converted through.</summary>
    public IColorManagement ColorManagement { get; private init; } = ManagedColorManagement.Default;

    /// <summary>Gets how many bytes of a non-seekable stream are copied into memory before a temporary file is used.</summary>
    public long StreamBufferLimit { get; private init; } = PdfOptions.DefaultStreamBufferLimit;

    /// <summary>Gets how a remote file is fetched and cached.</summary>
    public RangeSourceSettings RangeSource { get; private init; } = new(PdfOptions.DefaultRangeBlockSize, PdfOptions.DefaultRangeCacheLimit, SynchronousFetch: true);

    /// <summary>Gets the most pixels one image may have.</summary>
    public long MaxImagePixels { get; private init; } = PdfOptions.DefaultMaxImagePixels;

    /// <summary>Gets the byte budgets of each document's render caches.</summary>
    public CacheBudgets CacheBudgets { get; private init; } = CacheBudgets.Default;
    /// <summary>Gets the most vertices one mesh shading decodes.</summary>
    public int MaxMeshVertices { get; private init; } = PdfOptions.DefaultMaxMeshVertices;

    /// <summary>Gets the clock that dates what the engine writes.</summary>
    public TimeProvider TimeProvider { get; private init; } = TimeProvider.System;

    /// <summary>Gets the platform image decoders and their verification, or <see langword="null"/> when images decode with the managed codecs only.</summary>
    public PlatformImageDecoding? PlatformImages { get; private init; }

    /// <summary>Returns a copy whose diagnostics are seen by <paramref name="observer"/> instead.</summary>
    /// <param name="observer">The observer, or <see langword="null"/> for none.</param>
    /// <returns>The copy.</returns>
    public EngineConfiguration WithDiagnosticObserver(Action<Diagnostic>? observer)
    {
        var copy = (EngineConfiguration)MemberwiseClone();
        copy.DiagnosticObserver = observer;
        return copy;
    }

    /// <summary>Copies the current values of <paramref name="options"/>.</summary>
    /// <param name="options">The options.</param>
    /// <param name="hostLoggerFactory">The container's logger factory, used when the options set none.</param>
    /// <returns>The snapshot.</returns>
    public static EngineConfiguration From(PdfOptions options, ILoggerFactory? hostLoggerFactory = null) => new(options.ReadingMode)
    {
        DiagnosticObserver = DiagnosticLog.CreateObserver(options.LoggerFactory ?? hostLoggerFactory),
        Logger = ObjectLog.CreateLogger(options.LoggerFactory ?? hostLoggerFactory),
        Filters = options.CreateFilterRegistry(),
        StreamEncoders = options.StreamEncoders.Count == 0 ? StreamEncoderRegistry.Default : StreamEncoderRegistry.Create(options.StreamEncoders),
        MaxDecodedLength = options.MaxDecodedLength,
        SecurityHandlers = options.SecurityHandlers.Count == 0 ? SecurityHandlerRegistry.Default : SecurityHandlerRegistry.Create(options.SecurityHandlers),
        Credentials = options.Credentials,
        StreamBufferLimit = options.StreamBufferLimit,
        MaxImagePixels = options.MaxImagePixels,
        CacheBudgets = new(options.ContentCacheBudget, options.ImageCacheBudget, options.GlyphCacheBudget, options.DisplayListCacheBudget),
        MaxMeshVertices = options.MaxMeshVertices,
        RangeSource = new(
            options.RangeBlockSize,
            Math.Max(options.RangeCacheLimit, options.RangeBlockSize),
            options.SynchronousRangeFetch && !OperatingSystem.IsBrowser() && !OperatingSystem.IsWasi()),
        FontProgramParsers = FontProgramParserRegistry.Create(options.FontProgramParsers),
        ColorManagement = options.ColorManagement,
        TimeProvider = options.TimeProvider,
        FontResolvers = CreateFontResolvers(options),
        PlatformImages = PlatformImageDecoding.Create(options),
    };

    private static FontResolverChain CreateFontResolvers(PdfOptions options)
    {
        IFontResolver? system = options.SystemFontResolver;
        if (ReferenceEquals(system, SystemFontResolver.Shared) && !string.IsNullOrEmpty(options.SystemFontIndexPath))
        {
            system = SystemFontResolver.ForIndexPath(options.SystemFontIndexPath);
        }

        return options.FontResolvers.Count == 0 && ReferenceEquals(system, SystemFontResolver.Shared)
            ? FontResolverChain.CreateDefault()
            : new FontResolverChain(options.FontResolvers, system);
    }
}
