namespace XRay.Pdf.Diagnostics;

/// <summary>The codes of the diagnostics <see cref="Fonts.WebFont.Decode"/> records while it turns a WOFF or WOFF2 web font into an sfnt font program.</summary>
/// <remarks>
/// <para>
/// WOFF File Format 1.0 and WOFF File Format 2.0 (W3C Recommendations). Each code is reported under <see cref="DiagnosticArea.WebFont"/>;
/// see <see cref="DiagnosticCatalog"/> for every area. Both recommendations tell a user agent to reject a file that breaks one of their
/// rules; reading is lenient instead: what can be repaired is, the rest of the font is kept, and the deviation is recorded.
/// Strict mode throws the first deviation that is not informational, which is the rejection the recommendations ask for.
/// </para>
/// </remarks>
public static class WebFontDiagnostics
{
    /// <summary>
    /// Gets the <c>WebFontHeaderInvalid</c> code: a header field of a WOFF or WOFF2 file is wrong (its <c>length</c> is not the file's,
    /// its <c>totalSfntSize</c> is not the computed size, a WOFF <c>reserved</c> field is not zero); the field is ignored.
    /// </summary>
    /// <remarks>WOFF File Format 1.0 §4; WOFF File Format 2.0 §3.2</remarks>
    public static DiagnosticCode WebFontHeaderInvalid { get; } = new(nameof(WebFontHeaderInvalid), DiagnosticArea.WebFont, DiagnosticSeverity.Warning, "WOFF File Format 1.0 §4; WOFF File Format 2.0 §3.2",
        "A header field of a WOFF or WOFF2 file is wrong: its length is not the file's, its totalSfntSize is not the computed size, or a reserved field is not zero. The field is ignored and the font is decoded from its table directory.");

    /// <summary>
    /// Gets the <c>WebFontDirectoryInvalid</c> code: an entry of the table directory or the collection directory cannot be used (data
    /// outside the file or overlapping another table, <c>compLength</c> greater than <c>origLength</c>, a repeated tag, an unknown
    /// transform, an index past the table directory); the entry is left out.
    /// </summary>
    /// <remarks>WOFF File Format 1.0 §5; WOFF File Format 2.0 §4.1, §4.2</remarks>
    public static DiagnosticCode WebFontDirectoryInvalid { get; } = new(nameof(WebFontDirectoryInvalid), DiagnosticArea.WebFont, DiagnosticSeverity.Warning, "WOFF File Format 1.0 §5; WOFF File Format 2.0 §4.1, §4.2",
        "An entry of a web font's table directory or collection directory cannot be used: its data lies outside the file or overlaps another table, it is compressed to more than its original length, its tag repeats, its transform is unknown, or it indexes no table. The entry is left out of the decoded font.");

    /// <summary>
    /// Gets the <c>WebFontTableInvalid</c> code: a table's compressed data does not decompress to its original length (zlib or Brotli
    /// fails, or yields more or fewer bytes); a table cut short is left out, extra bytes are ignored.
    /// </summary>
    /// <remarks>WOFF File Format 1.0 §5, §6; WOFF File Format 2.0 §5</remarks>
    public static DiagnosticCode WebFontTableInvalid { get; } = new(nameof(WebFontTableInvalid), DiagnosticArea.WebFont, DiagnosticSeverity.Warning, "WOFF File Format 1.0 §5, §6; WOFF File Format 2.0 §5",
        "A web font's compressed table data does not decompress to the length its directory gives: the zlib or Brotli data is damaged, ends early or holds extra bytes. A table cut short is left out; extra bytes are ignored.");

    /// <summary>
    /// Gets the <c>WebFontTransformInvalid</c> code: a WOFF2 transformed "glyf", "loca" or "hmtx" table is malformed (a stream ends
    /// early, a glyph is damaged, a bounding box is missing, the index format disagrees with "head"); damaged glyphs become empty and
    /// the tables are rebuilt from what is readable.
    /// </summary>
    /// <remarks>WOFF File Format 2.0 §5.1 to §5.4</remarks>
    public static DiagnosticCode WebFontTransformInvalid { get; } = new(nameof(WebFontTransformInvalid), DiagnosticArea.WebFont, DiagnosticSeverity.Warning, "WOFF File Format 2.0 §5.1, §5.3, §5.4",
        "A WOFF2 transformed glyf, loca or hmtx table is malformed: one of its streams ends early, a glyph is damaged or has no bounding box where one is required, or its index format disagrees with the head table. Damaged glyphs are left empty and the tables are rebuilt from what can be read.");

    /// <summary>
    /// Gets the <c>WebFontTooLarge</c> code: the decoded font would be larger than <see cref="Fonts.FontProgramContext.MaxDecodedWebFontLength"/>;
    /// it is not decoded.
    /// </summary>
    /// <remarks>WOFF File Format 2.0 Appendix C (security considerations); WOFF File Format 1.0 §6</remarks>
    public static DiagnosticCode WebFontTooLarge { get; } = new(nameof(WebFontTooLarge), DiagnosticArea.WebFont, DiagnosticSeverity.Error, "WOFF File Format 1.0 §6; WOFF File Format 2.0 Appendix C",
        "A web font's tables would decode to more bytes than the configured limit (64 MiB by default). The font is not decoded.");

    /// <summary>
    /// Gets the <c>WebFontInvalid</c> code: the data is not a WOFF or WOFF2 file, its header or directories are cut short, or none of its
    /// tables can be decoded; there is no font.
    /// </summary>
    /// <remarks>WOFF File Format 1.0 §3, §4; WOFF File Format 2.0 §3, §4</remarks>
    public static DiagnosticCode WebFontInvalid { get; } = new(nameof(WebFontInvalid), DiagnosticArea.WebFont, DiagnosticSeverity.Error, "WOFF File Format 1.0 §3, §4; WOFF File Format 2.0 §3, §4",
        "The data is not a WOFF or WOFF2 web font, its header or directories end early, or none of its tables can be decoded. No font program is produced.");

    /// <summary>Gets every code of this area, in declaration order.</summary>
    internal static DiagnosticCode[] Codes { get; } =
    [
        WebFontHeaderInvalid,
        WebFontDirectoryInvalid,
        WebFontTableInvalid,
        WebFontTransformInvalid,
        WebFontTooLarge,
        WebFontInvalid,
    ];
}
