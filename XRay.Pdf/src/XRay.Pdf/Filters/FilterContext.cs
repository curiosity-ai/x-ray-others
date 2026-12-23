using System.Globalization;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;

namespace XRay.Pdf.Filters;

/// <summary>
/// Everything a <see cref="IStreamFilter"/> may need beyond the bytes it decodes: its parameters, the stream it decodes, the means
/// to resolve references and decode other streams of the same document, the limits, and the diagnostics sink.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §7.3.8.2 (Table 5) and §7.4. A document creates one context per filter in a stream's chain. A context created with
/// the public constructor stands alone: it decodes other streams with the default filters, resolves no references, and keeps its
/// diagnostics in <see cref="Diagnostics"/> only, which is how a filter is tested or used outside a document.
/// </para>
/// <para>
/// Image codecs read the image's entries (<c>Width</c>, <c>Height</c>, <c>BitsPerComponent</c>, <c>ColorSpace</c>, <c>Decode</c>)
/// from <see cref="StreamDictionary"/> and decode auxiliary streams such as <c>JBIG2Globals</c> with <see cref="DecodeStream"/>.
/// </para>
/// <para>A context belongs to one decode call on one thread.</para>
/// </remarks>
public sealed class FilterContext
{
    // A document's decoder; for a stand-alone context, the filters its decoder is created with on first use. One field for both,
    // so a document's contexts (one per filter stage) are no larger than before issue 544 upstream.
    private object? _decoder;
    private readonly int _depth;
    private List<Diagnostic>? _diagnostics;

    /// <summary>Initializes a new instance of the <see cref="FilterContext"/> class that stands alone, outside any document.</summary>
    /// <remarks>Its <see cref="DecodeStream"/> uses the default filters, the image codecs included.</remarks>
    public FilterContext()
    {
        // Named here, not where the decoder is created on demand, so that only a stand-alone context reaches the image codecs: a
        // document's contexts share that code path and an app without codecs must not carry them.
        _decoder = ImageCodecRegistry.All;
    }

    /// <summary>Initializes a new instance of the <see cref="FilterContext"/> class for one filter of a document's chain.</summary>
    internal FilterContext(StreamDecoder decoder, int depth)
    {
        _decoder = decoder;
        _depth = depth;
        ReadingMode = decoder.ReadingMode;
        MaxDecodedLength = decoder.MaxDecodedLength;
        MaxImagePixels = decoder.MaxImagePixels;
    }

    /// <summary>Gets the filter's parameter dictionary, or <see langword="null"/> when it has none and every parameter takes its default.</summary>
    /// <remarks>
    /// ISO 32000-2 §7.3.8.2, Table 5: the stream's <c>DecodeParms</c> entry, or the element of its array that belongs to this filter.
    /// Values may be indirect references; read them through <see cref="Resolve"/>.
    /// </remarks>
    public CosDictionary? Parameters { get; init; }

    /// <summary>Gets the dictionary of the stream being decoded; for an inline image, its dictionary with abbreviations expanded.</summary>
    /// <remarks>ISO 32000-2 §7.3.8.2, Table 5; for an image, §8.9.5 Table 87.</remarks>
    public CosDictionary StreamDictionary { get; init; } = new();

    /// <summary>Gets how deviations are treated: in <see cref="PdfReadingMode.Strict"/> mode, <see cref="Report"/> throws.</summary>
    /// <remarks>Lenient by default: a deviation is repaired and recorded as a diagnostic; strict mode throws instead.</remarks>
    public PdfReadingMode ReadingMode { get; init; } = PdfReadingMode.Lenient;

    /// <summary>Gets the most bytes one stream may decode to; the pipeline truncates longer output with a diagnostic.</summary>
    /// <remarks>
    /// Guards against decompression bombs. A filter that must allocate for its output up front (an image codec sizing a buffer from
    /// its header) checks the size against this first.
    /// </remarks>
    public long MaxDecodedLength { get; init; } = PdfOptions.DefaultMaxDecodedLength;

    /// <summary>
    /// Gets the most pixels one image may have (<see cref="PdfOptions.MaxImagePixels"/>): the limit an image codec run as a plain
    /// filter (outside the image layer, which brings its own <see cref="ImageFilterContext.MaxPixels"/>) checks its header against.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §8.9.5.1, Table 87. Issue 620 upstream: a DCT-encoded content or object stream decoded through the plain filter path used
    /// to be checked against <see cref="MaxDecodedLength"/> alone, so a few header bytes could claim 2^28 pixels or more under the
    /// default limits whatever the engine's image limit said.
    /// </remarks>
    internal long MaxImagePixels { get; init; } = PdfOptions.DefaultMaxImagePixels;

    /// <summary>
    /// Gets the token that cancels the decode: a filter that runs long (an image codec, an inflater) checks it between units of work
    /// (a row of blocks, a code-block, a chunk of output) and throws <see cref="OperationCanceledException"/>, returning what it rented.
    /// </summary>
    /// <remarks>
    /// Viewer capability 2: building a display list hands its <see cref="Content.ContentOptions.CancellationToken"/> to
    /// the decodes of the page's content and images, so a long decode stops when the build is cancelled. The pipeline never turns
    /// the exception into a diagnostic. <see cref="CancellationToken.None"/> by default and for <see cref="DecodeStream"/>.
    /// </remarks>
    public CancellationToken CancellationToken { get; init; }

    /// <summary>Gets the diagnostics reported through this context, in order.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics => (IReadOnlyList<Diagnostic>?)_diagnostics ?? [];

    /// <summary>Records a deviation the filter found in its data and what it did about it.</summary>
    /// <param name="code">
    /// The kind of deviation: a code of X-Ray.Pdf's catalog, such as <see cref="FilterDiagnostics.FilterDataTruncated"/>, or a
    /// third-party filter's own code made with <see cref="DiagnosticCode.Create"/>.
    /// </param>
    /// <param name="severity">Whether the repair kept all content (<see cref="DiagnosticSeverity.Warning"/>) or probably lost some.</param>
    /// <param name="message">What was wrong and what the filter did.</param>
    /// <exception cref="ArgumentNullException"><paramref name="code"/> or <paramref name="message"/> is <see langword="null"/>.</exception>
    /// <exception cref="DiagnosticException">In strict mode, always: the decode ends here.</exception>
    /// <remarks>ISO 32000-2 §7.4. Inside a document the diagnostic is also recorded on the document.</remarks>
    public void Report(DiagnosticCode code, DiagnosticSeverity severity, string message)
    {
        ArgumentNullException.ThrowIfNull(code);
        var diagnostic = new Diagnostic(code, severity, message);
        (_diagnostics ??= []).Add(diagnostic);
        Decoder.Report(diagnostic);
    }

    /// <summary>Returns <paramref name="value"/>, or the object it refers to when it is an indirect reference.</summary>
    /// <param name="value">A value from <see cref="Parameters"/> or <see cref="StreamDictionary"/>, or <see langword="null"/>.</param>
    /// <returns>The direct object; <see cref="CosNull.Instance"/> for <see langword="null"/>, and, outside a document, for any reference.</returns>
    /// <remarks>ISO 32000-2 §7.3.10.</remarks>
    public CosObject Resolve(CosObject? value) => Decoder.Resolve(value);

    /// <summary>Decodes another stream of the same document through the same filters, such as a JBIG2 <c>JBIG2Globals</c> stream.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The decoded data.</returns>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation.</exception>
    /// <remarks>ISO 32000-2 §7.4.</remarks>
    public ReadOnlyMemory<byte> DecodeStream(CosStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return Decoder.Decode(stream, _depth + 1);
    }

    /// <summary>Gets the document's decoder, or, for a context that stands alone, one with the default filters created on first use.</summary>
    private StreamDecoder Decoder
    {
        get
        {
            if (_decoder is StreamDecoder decoder)
            {
                return decoder;
            }

            decoder = StreamDecoder.Standalone((FilterRegistry)_decoder!, ReadingMode, MaxDecodedLength);
            _decoder = decoder;
            return decoder;
        }
    }

    /// <summary>Reads an integer parameter; reports and returns the default when it is not an integer in range.</summary>
    /// <param name="key">The parameter.</param>
    /// <param name="defaultValue">The value when absent or invalid.</param>
    /// <param name="minimum">The least valid value.</param>
    /// <param name="maximum">The greatest valid value.</param>
    /// <returns>The value.</returns>
    internal long ReadInteger(CosName key, long defaultValue, long minimum, long maximum)
    {
        if (Parameters is null || !Parameters.TryGetValue(key, out CosObject? entry))
        {
            return defaultValue;
        }

        switch (Resolve(entry))
        {
            case CosNull:
                return defaultValue;
            case CosInteger { Value: var value } when value >= minimum && value <= maximum:
                return value;
            default:
                Report(
                    FilterDiagnostics.DecodeParmsInvalid,
                    DiagnosticSeverity.Warning,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"The {key.Value} parameter shall be an integer from {minimum} to {maximum}; the default {defaultValue} is used."));
                return defaultValue;
        }
    }
}
