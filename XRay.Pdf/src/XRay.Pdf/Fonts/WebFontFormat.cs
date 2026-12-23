namespace XRay.Pdf.Fonts;

/// <summary>The web font formats <see cref="WebFont.Decode"/> turns into sfnt font programs.</summary>
/// <remarks>WOFF File Format 1.0 §4 and WOFF File Format 2.0 §3.2: the signature that starts each file.</remarks>
public enum WebFontFormat
{
    /// <summary>WOFF 1.0: signature <c>wOFF</c>, each table compressed with zlib (WOFF File Format 1.0).</summary>
    Woff,

    /// <summary>WOFF2: signature <c>wOF2</c>, every table in one Brotli stream, "glyf", "loca" and "hmtx" optionally transformed (WOFF File Format 2.0).</summary>
    Woff2,
}
