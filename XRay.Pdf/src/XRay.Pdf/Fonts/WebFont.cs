using System.Buffers.Binary;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts.WebFonts;

namespace XRay.Pdf.Fonts;

/// <summary>
/// Decodes WOFF and WOFF2 web fonts into the sfnt font programs they wrap (TrueType, OpenType, or a TrueType collection), which
/// <see cref="PdfDocument.EmbedFont(ReadOnlyMemory{byte})"/> and the font program parsers read.
/// </summary>
/// <remarks>
/// <para>
/// WOFF File Format 1.0 (tables compressed with zlib, RFC 1950) and WOFF File Format 2.0 (one Brotli stream, RFC 7932; the "glyf" and
/// "loca" transform of §5.1 to §5.3, the "hmtx" transform of §5.4, and the collection directory of §4.2). The decoded program has its
/// tables in ascending tag order, each padded to four bytes, with recomputed checksums and <c>head.checkSumAdjustment</c>; a WOFF 1.0
/// file made from a well-formed font decodes to that font byte for byte. The extended metadata and private data blocks are skipped.
/// </para>
/// <para>
/// Decoding is lenient: a deviation from the recommendations is repaired where it can be, recorded through the context, and
/// the rest of the font kept; strict mode throws instead. Hostile input is bounded: the decoded size by
/// <see cref="FontProgramContext.MaxDecodedWebFontLength"/>, checked before anything is allocated; table and glyph counts by the
/// 16-bit fields that hold them and by the data actually present; the points of one glyph by <see cref="FontProgramContext.MaxGlyphPoints"/>.
/// </para>
/// <para>Thread safety: the methods keep no state and may be called from any thread.</para>
/// </remarks>
public static class WebFont
{
    /// <summary>Tells whether the bytes start with a WOFF or WOFF2 signature.</summary>
    /// <param name="data">The file's bytes.</param>
    /// <returns>The format, or <see langword="null"/> when the data is neither.</returns>
    /// <remarks>WOFF File Format 1.0 §4 (<c>0x774F4646</c>) and WOFF File Format 2.0 §3.2 (<c>0x774F4632</c>).</remarks>
    public static WebFontFormat? Detect(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            return null;
        }

        return BinaryPrimitives.ReadUInt32BigEndian(data) switch
        {
            WoffDecoder.Signature => WebFontFormat.Woff,
            Woff2Decoder.Signature => WebFontFormat.Woff2,
            _ => null,
        };
    }

    /// <summary>Decodes a WOFF or WOFF2 file into the sfnt font program it holds.</summary>
    /// <param name="data">The file's bytes.</param>
    /// <param name="context">
    /// The reading mode, the limits and the diagnostics sink; <see langword="null"/> for a lenient context of its own, whose diagnostics
    /// are then not available.
    /// </param>
    /// <returns>
    /// The program: an sfnt file whose version is the web font's <c>flavor</c> (<c>00 01 00 00</c>, <c>OTTO</c>, <c>true</c>), or a
    /// TrueType collection (<c>ttcf</c>) for a WOFF2 collection; <see langword="null"/> when nothing is usable, after a
    /// <see cref="WebFontDiagnostics.WebFontInvalid"/> or <see cref="WebFontDiagnostics.WebFontTooLarge"/> diagnostic.
    /// </returns>
    /// <exception cref="DiagnosticException">In strict mode, on the first deviation from the recommendations.</exception>
    /// <remarks>WOFF File Format 1.0 §2, §3, §4, §5, §6; WOFF File Format 2.0 §2, §3.1, §3.2, §4.1, §4.2, §5.</remarks>
    public static byte[]? Decode(ReadOnlySpan<byte> data, FontProgramContext? context = null)
    {
        context ??= new FontProgramContext();
        switch (Detect(data))
        {
            case WebFontFormat.Woff:
                return WoffDecoder.Decode(data, context);
            case WebFontFormat.Woff2:
                return Woff2Decoder.Decode(data, context);
            default:
                context.Report(WebFontDiagnostics.WebFontInvalid, DiagnosticSeverity.Error,
                    "The data does not start with the WOFF signature wOFF (WOFF File Format 1.0 §4) or the WOFF2 signature wOF2 (WOFF File Format 2.0 §3.2); it is not a web font.");
                return null;
        }
    }
}
