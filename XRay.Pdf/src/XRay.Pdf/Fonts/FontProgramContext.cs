using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;

namespace XRay.Pdf.Fonts;

/// <summary>
/// Everything an <see cref="IFontProgramParser"/> may need beyond the program's bytes: where the program comes from, the font file
/// stream's length entries, the limits on hostile data, and the diagnostics sink. A parsed program keeps its context and reports
/// what it finds later (a damaged glyph) through it.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §9.9, Tables 124 and 125. A context created with the public constructor stands alone: its diagnostics are kept in
/// <see cref="Diagnostics"/> only, which is how a parser is tested or used outside a document. Inside a document, diagnostics are
/// recorded on the document against the font file stream, once per code.
/// </para>
/// <para>Thread safety: <see cref="Report"/> may be called from several threads at once (concurrent renders of one document).</para>
/// </remarks>
public sealed class FontProgramContext
{
    /// <summary>The default of <see cref="MaxCompositeDepth"/>.</summary>
    public const int DefaultMaxCompositeDepth = 16;

    /// <summary>The default of <see cref="MaxGlyphPoints"/>.</summary>
    public const int DefaultMaxGlyphPoints = 65536;

    /// <summary>The default of <see cref="MaxCharStringOperators"/>.</summary>
    public const int DefaultMaxCharStringOperators = 100_000;

    /// <summary>The default of <see cref="MaxDecodedWebFontLength"/>: 64 MiB.</summary>
    public const long DefaultMaxDecodedWebFontLength = 64L * 1024 * 1024;

    private readonly ContextDiagnostics _diagnostics;
    private int _reportCount;

    /// <summary>Initializes a new instance of the <see cref="FontProgramContext"/> class that stands alone, outside any document.</summary>
    public FontProgramContext()
    {
        _diagnostics = new ContextDiagnostics(null, null);
    }

    /// <summary>Initializes a new instance of the <see cref="FontProgramContext"/> class for a font file stream of a document.</summary>
    internal FontProgramContext(DiagnosticSink sink, CosReference? objectReference)
    {
        _diagnostics = new ContextDiagnostics(sink, objectReference);
        ReadingMode = _diagnostics.DefaultReadingMode;
    }

    /// <summary>Gets the font descriptor entry the program comes from; <see cref="FontProgramSource.Unspecified"/> outside a document.</summary>
    /// <remarks>ISO 32000-2 §9.8.1, Table 120.</remarks>
    public FontProgramSource Source { get; init; }

    /// <summary>Gets the font file stream's <c>Subtype</c> (<c>Type1C</c>, <c>CIDFontType0C</c>, <c>OpenType</c>), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §9.9, Table 125 (required for <c>FontFile3</c>), and Table 124.</remarks>
    public CosName? Subtype { get; init; }

    /// <summary>
    /// Gets the stream's <c>Length1</c>: the length of a TrueType program (the whole program), or of the clear-text portion of a Type 1
    /// program; <see langword="null"/> when absent.
    /// </summary>
    /// <remarks>ISO 32000-2 §9.9, Table 125.</remarks>
    public long? Length1 { get; init; }

    /// <summary>Gets the stream's <c>Length2</c>: the length of a Type 1 program's encrypted portion; <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §9.9, Table 125.</remarks>
    public long? Length2 { get; init; }

    /// <summary>Gets the stream's <c>Length3</c>: the length of a Type 1 program's fixed-content portion; <see langword="null"/> when absent.</summary>
    /// <remarks>ISO 32000-2 §9.9, Table 125.</remarks>
    public long? Length3 { get; init; }

    /// <summary>
    /// Gets a value indicating whether the program belongs to a CIDFont, which selects glyphs by CID rather than through the program's
    /// "cmap" table (so a TrueType program for a CIDFont needs none).
    /// </summary>
    /// <remarks>ISO 32000-2 §9.9 (the paragraph after Table 125) and §9.7.4.2.</remarks>
    public bool IsCidFont { get; init; }

    /// <summary>Gets which font of a font collection (a TrueType collection, "ttcf") to read when <see cref="FaceName"/> names none of them; default 0.</summary>
    public int FaceIndex { get; init; }

    /// <summary>
    /// Gets the PostScript name of the font to read from a font collection, such as the font's <c>BaseFont</c> without a subset
    /// prefix; <see langword="null"/> to use <see cref="FaceIndex"/>.
    /// </summary>
    public string? FaceName { get; init; }

    /// <summary>Gets how deviations are treated: in <see cref="PdfReadingMode.Strict"/> mode, <see cref="Report"/> throws.</summary>
    /// <remarks>Lenient by default: a deviation is repaired and recorded as a diagnostic; strict mode throws instead.</remarks>
    public PdfReadingMode ReadingMode { get; init; } = PdfReadingMode.Lenient;

    /// <summary>Gets how deeply composite glyphs may nest; a deeper component is skipped with a diagnostic. Default 16.</summary>
    /// <remarks>Guards against hostile programs (OpenType "glyf": composite glyph descriptions); the program's own maximum is only a hint.</remarks>
    public int MaxCompositeDepth { get; init; } = DefaultMaxCompositeDepth;

    /// <summary>Gets how many points one glyph may have, components included; a larger glyph is dropped with a diagnostic. Default 65,536.</summary>
    /// <remarks>
    /// Guards against composite fan-out: a few levels of many components each multiply into billions of points. TrueType counts the
    /// points it decodes, those of damaged components it then drops included, so dropped components cannot repeat the work unbounded.
    /// </remarks>
    public int MaxGlyphPoints { get; init; } = DefaultMaxGlyphPoints;

    /// <summary>
    /// Gets how many charstring operators and operands one glyph may execute, subroutine calls and accent components included; a glyph
    /// that needs more is dropped with a diagnostic. Default 100,000.
    /// </summary>
    /// <remarks>
    /// Guards against subroutine fan-out (Adobe Technical Note #5177 §4.7): ten nesting levels that each call the next many times
    /// multiply into an unbounded amount of work, which the nesting limit alone does not prevent.
    /// </remarks>
    public int MaxCharStringOperators { get; init; } = DefaultMaxCharStringOperators;

    /// <summary>
    /// Gets how many bytes <see cref="WebFont.Decode"/> may produce from one WOFF or WOFF2 file: the decompressed tables and the sfnt
    /// it writes; a larger font is not decoded, with a diagnostic. Default 64 MiB.
    /// </summary>
    /// <remarks>
    /// Guards against decompression bombs (WOFF File Format 2.0 Appendix C): a few kilobytes of Brotli or zlib data can declare and
    /// expand to gigabytes. The limit is checked against the lengths the directory declares before anything is allocated, and again
    /// while the data is decompressed and the transformed tables are rebuilt.
    /// </remarks>
    public long MaxDecodedWebFontLength { get; init; } = DefaultMaxDecodedWebFontLength;

    /// <summary>Gets how many deviations have been reported through this context, every code and repeat counted.</summary>
    /// <remarks>A parser compares it before and after reading a program to know whether the program needed a repair.</remarks>
    internal int ReportCount => Volatile.Read(ref _reportCount);

    /// <summary>Gets the diagnostics reported through this context: the first of each code, in order.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics.Items;

    /// <summary>Records a deviation found in the program and what the parser did about it. Only the first of each code is kept.</summary>
    /// <param name="code">
    /// The kind of deviation: a code of X-Ray.Pdf's catalog, such as <see cref="FontDiagnostics.FontGlyphInvalid"/>, or a third-party
    /// parser's own code made with <see cref="DiagnosticCode.Create"/>.
    /// </param>
    /// <param name="severity">Whether the repair kept the glyphs (<see cref="DiagnosticSeverity.Warning"/>) or lost some.</param>
    /// <param name="message">What was wrong and what the parser did.</param>
    /// <exception cref="DiagnosticException">In strict mode, unless the severity is <see cref="DiagnosticSeverity.Information"/>.</exception>
    /// <remarks>ISO 32000-2 §9.9. Inside a document the diagnostic is recorded on the document, against the font file stream.</remarks>
    public void Report(DiagnosticCode code, DiagnosticSeverity severity, string message)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(message);
        Interlocked.Increment(ref _reportCount);
        _diagnostics.Report(code, severity, message, ReadingMode);
    }
}
