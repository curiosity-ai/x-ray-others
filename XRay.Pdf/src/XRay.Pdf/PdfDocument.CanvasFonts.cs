using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;

namespace XRay.Pdf;

/// <summary>Writing text: the fonts a <see cref="PdfCanvas"/> shows text with.</summary>
public sealed partial class PdfDocument
{
    /// <summary>Returns a non-embedded Standard 14 font a <see cref="PdfCanvas"/> of this document can show text with, adding its font dictionary the first time.</summary>
    /// <param name="font">The font.</param>
    /// <returns>
    /// The font: the twelve Latin fonts in <c>WinAnsiEncoding</c>, Symbol and ZapfDingbats in their built-in encodings. Every call for
    /// the same font uses one font dictionary of the document (with <c>Widths</c> and a <c>FontDescriptor</c> from the AFM metrics,
    /// and no font program).
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="font"/> is not a defined font.</exception>
    /// <remarks>
    /// ISO 32000-2 §9.6.2.2 (Standard 14 fonts), §9.6.2.1 (Table 109) and Annex D (WinAnsiEncoding, the Symbol and ZapfDingbats
    /// encodings). A font that is not embedded is drawn by the reader's own copy of the font or a substitute; PDF/A and PDF/UA require
    /// embedded fonts. Text the font's encoding has no code for needs an embedded font. A mutation (the first call for a font).
    /// </remarks>
    public PdfCanvasFont GetStandard14Font(Standard14Font font)
    {
        if (!Enum.IsDefined(font))
        {
            throw new ArgumentOutOfRangeException(nameof(font), font, "Not a Standard 14 font.");
        }

        return Standard14CanvasFont.Get(this, font);
    }

    /// <summary>Embeds a TrueType program a <see cref="PdfCanvas"/> of this document can show any text its glyphs cover with, subset to the glyphs shown.</summary>
    /// <param name="program">The TrueType (<c>glyf</c>) program: a <c>.ttf</c> file, or the first face of a TrueType collection (<c>.ttc</c>).</param>
    /// <returns>The font, as for <see cref="EmbedTrueTypeFont(ReadOnlyMemory{byte}, int)"/>.</returns>
    /// <exception cref="ArgumentException">The program cannot be embedded, as for <see cref="EmbedTrueTypeFont(ReadOnlyMemory{byte}, int)"/>.</exception>
    /// <remarks>ISO 32000-2 §9.7.6, §9.7.4, §9.8, §9.9 and §9.10.3. As <see cref="EmbedTrueTypeFont(ReadOnlyMemory{byte}, int)"/> with face 0.</remarks>
    public PdfCanvasFont EmbedTrueTypeFont(ReadOnlyMemory<byte> program) => EmbedTrueTypeFont(program, 0);

    /// <summary>Embeds a TrueType program a <see cref="PdfCanvas"/> of this document can show any text its glyphs cover with, subset to the glyphs shown.</summary>
    /// <param name="program">The TrueType (<c>glyf</c>) program: a <c>.ttf</c> file, or a TrueType collection (<c>.ttc</c>) with <paramref name="faceIndex"/>.</param>
    /// <param name="faceIndex">The face of a collection; 0 for a single font.</param>
    /// <returns>
    /// The font. Calls with the same program memory and face return fonts over one font of the document, so every canvas and page
    /// that shows the program shares one embedded subset.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="faceIndex"/> is negative.</exception>
    /// <exception cref="ArgumentException">
    /// The program cannot be embedded: it is not a TrueType program, has CFF outlines (embed it with <see cref="EmbedFont(ReadOnlyMemory{byte}, int)"/>), has
    /// no Unicode <c>cmap</c> subtable, is damaged, or its <c>OS/2</c> <c>fsType</c> says its licence restricts embedding.
    /// </exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §9.7.6 (a Type 0 font with the <c>Identity-H</c> CMap, §9.7.5.2: each character is a two-byte code), §9.7.4
    /// (its CIDFontType2 descendant, whose CIDs are the program's glyph ids, with a <c>W</c> array and a <c>CIDToGIDMap</c> stream),
    /// §9.8 (the font descriptor, with metrics from the program's <c>head</c>, <c>hhea</c>, <c>OS/2</c> and <c>post</c> tables), §9.9
    /// (the program as <c>FontFile2</c>), §9.9.2 (a subset with a six-letter tag that names its glyph set) and §9.10.3 (a
    /// <c>ToUnicode</c> CMap mapping each glyph back to the character it was shown for, so the text extracts as written).
    /// </para>
    /// <para>
    /// Each shown glyph is added to the subset as it is drawn; a save reduces the program to the glyphs shown, glyph 0 and the
    /// glyphs their composites are built from, renumbered, with the same bytes for the same glyphs on every run. Until then the
    /// document holds the whole program, so it renders and extracts before it is saved. A program whose <c>fsType</c> forbids
    /// subsetting is embedded whole. Needs PDF 1.2 (Type 0 fonts and <c>ToUnicode</c>); a save raises an older document. A mutation:
    /// the font's objects are added on the first call for a program.
    /// </para>
    /// </remarks>
    public PdfCanvasFont EmbedTrueTypeFont(ReadOnlyMemory<byte> program, int faceIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(faceIndex);
        var resolution = new FontResolution(program, "embedded", FontMatchKind.Exact) { FaceIndex = faceIndex };
        if (EmbeddedCanvasFont.Get(this, resolution, [], out _, out string? problem) is not { } font)
        {
            throw new ArgumentException($"The font program cannot be embedded: {problem} (ISO 32000-2 §9.9, Table 124).", nameof(program));
        }

        RequireFeature(Writing.VersionedFeatures.EmbeddedTrueTypeFont);
        return font;
    }

    /// <summary>Embeds the TrueType program the document's font resolvers find for <paramref name="query"/>, as <see cref="EmbedTrueTypeFont(ReadOnlyMemory{byte}, int)"/> does.</summary>
    /// <param name="query">What to look for: a PostScript or family name, and optionally style, weight and a Standard 14 stand-in.</param>
    /// <returns>The font, or <see langword="null"/> when no resolver finds a program for the query or the program it finds cannot be embedded (not TrueType, restricted).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="query"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// ISO 32000-2 §9.7.4–§9.7.6, §9.8, §9.9 and §9.10.3. The resolvers are the ones the document was opened or created with
    /// (<c>PdfOptions.UseFontResolver</c>, <c>UseStandard14Fonts</c>, the system font resolver); set the query's <c>FontType</c> to
    /// TrueType to ask for a TrueType program. A mutation the first time a program is embedded.
    /// </remarks>
    public PdfCanvasFont? EmbedTrueTypeFont(FontQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (FontResolvers.ResolveFont(query) is not { } resolution || EmbeddedCanvasFont.Get(this, resolution, [], out _, out _) is not { } font)
        {
            return null;
        }

        RequireFeature(Writing.VersionedFeatures.EmbeddedTrueTypeFont);
        return font;
    }

    /// <summary>
    /// Embeds a TrueType, OpenType, CFF or Type 1 program a <see cref="PdfCanvas"/> of this document can show any text its glyphs cover with,
    /// subset to the glyphs shown.
    /// </summary>
    /// <param name="program">
    /// The program: a TrueType or OpenType file (<c>.ttf</c>, <c>.otf</c>, with <c>glyf</c> or <c>CFF </c> outlines), the first face
    /// of a collection (<c>.ttc</c>, <c>.otc</c>), a bare CFF program with Type 2 charstrings, or a Type 1 program (<c>.pfa</c>,
    /// <c>.pfb</c>).
    /// </param>
    /// <returns>The font, as for <see cref="EmbedFont(ReadOnlyMemory{byte}, int)"/>.</returns>
    /// <exception cref="ArgumentException">The program cannot be embedded, as for <see cref="EmbedFont(ReadOnlyMemory{byte}, int)"/>.</exception>
    /// <remarks>ISO 32000-2 §9.7.6, §9.7.4, §9.9 and §9.10.3. As <see cref="EmbedFont(ReadOnlyMemory{byte}, int)"/> with face 0.</remarks>
    public PdfCanvasFont EmbedFont(ReadOnlyMemory<byte> program) => EmbedFont(program, 0);

    /// <summary>
    /// Embeds a TrueType, OpenType, CFF or Type 1 program a <see cref="PdfCanvas"/> of this document can show any text its glyphs cover with,
    /// subset to the glyphs shown.
    /// </summary>
    /// <param name="program">
    /// The program: a TrueType or OpenType file (<c>.ttf</c>, <c>.otf</c>, with <c>glyf</c> or <c>CFF </c> outlines), a collection
    /// (<c>.ttc</c>, <c>.otc</c>) with <paramref name="faceIndex"/>, a bare CFF program with Type 2 charstrings, or a Type 1 program
    /// (<c>.pfa</c>, <c>.pfb</c>).
    /// </param>
    /// <param name="faceIndex">The face of a collection; 0 for a single font.</param>
    /// <returns>The font. Calls with the same program memory and face return fonts over one font of the document.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="faceIndex"/> is negative.</exception>
    /// <exception cref="ArgumentException">
    /// The program cannot be embedded: it is none of those formats, has no Unicode <c>cmap</c> subtable (a bare CFF program: no glyph
    /// names the Adobe Glyph List maps), is damaged, or its <c>OS/2</c> <c>fsType</c> says its licence restricts embedding.
    /// </exception>
    /// <remarks>
    /// <para>
    /// TrueType outlines embed as <see cref="EmbedTrueTypeFont(ReadOnlyMemory{byte}, int)"/> does. CFF outlines embed as a Type 0 font
    /// (§9.7.6, <c>Identity-H</c>) over a CIDFontType0 (§9.7.4) whose CIDs are the program's glyph ids, with a <c>W</c> array, a
    /// <c>ToUnicode</c> CMap (§9.10.3) and a subset tag (§9.9.2); its CFF program (an OpenType program's <c>CFF </c> table) is
    /// <c>FontFile3</c> with subtype <c>CIDFontType0C</c> (§9.9, Table 124), which needs PDF 1.3. A save subsets it to the
    /// glyphs shown and glyph 0 as a CID-keyed CFF font whose charset maps each CID to its glyph (§9.7.4.2), with the charstrings
    /// copied unchanged and only the subroutines they reach (Adobe Technical Notes #5176 and #5177); until then the document holds
    /// the whole program. A save raises an older document to the version the font needs. A mutation: the font's objects are added on
    /// the first call for a program.
    /// </para>
    /// <para>
    /// A Type 1 program (Type 1 Font Format) is converted to a CFF program first and then embeds as one: each glyph's charstring
    /// becomes a Type 2 charstring drawing the same outline (subroutines, flex and multiple master blends resolved, <c>seac</c>
    /// accented characters composed), without hints. Its glyphs map to characters through their names (Adobe Glyph List, and the
    /// ITC Zapf Dingbats list for names such as <c>a1</c>).
    /// </para>
    /// <para>
    /// A program with color data (<c>COLR</c>/<c>CPAL</c>, <c>sbix</c>, <c>CBDT</c>/<c>CBLC</c>: an emoji font) draws the glyphs that have
    /// it in color through companion Type 3 fonts, as <see cref="EmbedFont(ReadOnlyMemory{byte}, ColorGlyphs)"/> with
    /// <see cref="ColorGlyphs.Auto"/> describes (ISO 32000-2 §9.6.4); a program with only bitmaps embeds that way too.
    /// </para>
    /// </remarks>
    public PdfCanvasFont EmbedFont(ReadOnlyMemory<byte> program, int faceIndex) => EmbedFont(program, faceIndex, ColorGlyphs.Auto);

    /// <summary>
    /// Embeds a TrueType, OpenType, CFF or Type 1 program as <see cref="EmbedFont(ReadOnlyMemory{byte}, int)"/> does, choosing whether
    /// the glyphs that have color data in the program are drawn from it.
    /// </summary>
    /// <param name="program">The program, as for <see cref="EmbedFont(ReadOnlyMemory{byte})"/>; face 0 of a collection.</param>
    /// <param name="colorGlyphs">
    /// <see cref="ColorGlyphs.Auto"/> to draw glyphs that have <c>COLR</c>/<c>CPAL</c>, <c>sbix</c> or <c>CBDT</c>/<c>CBLC</c> data
    /// from it; <see cref="ColorGlyphs.Monochrome"/> to draw every glyph from its outline.
    /// </param>
    /// <returns>The font; <see cref="PdfCanvasFont.HasColorGlyphs"/> says whether it draws color glyphs.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="colorGlyphs"/> is not a defined value.</exception>
    /// <exception cref="ArgumentException">The program cannot be embedded, as for <see cref="EmbedFont(ReadOnlyMemory{byte}, int)"/>.</exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §9.6.4 (Type 3 fonts), §9.6.5.3 (their encodings), §9.10.3 (<c>ToUnicode</c>), §8.7.4.5.3 and §8.7.4.5.4 (axial and
    /// radial shadings) and §8.9.5 (image XObjects). PDF fonts carry no color tables, so a glyph with color data is written to a
    /// companion Type 3 font whose glyph procedure (<c>d0</c>, which lets it set colors) draws it; the other glyphs stay in the
    /// program's subset Type 0 font. Showing text switches between the two (<c>Tf</c>) inside a run without changing its advances,
    /// and each Type 3 font's <c>ToUnicode</c> maps a glyph to the text it was shown for, a whole ZWJ sequence for a ligature. A
    /// glyph procedure is written once per glyph per document; a Type 3 font holds 254 glyphs (one-byte codes, 32 left out so word
    /// spacing never applies), and another is added when it is full.
    /// </para>
    /// <para>
    /// <c>COLR</c> version 0 layers are filled in their <c>CPAL</c> palette 0 colors (palette index 0xFFFF in the text's fill color);
    /// version 1 paints become paths, clips, axial and radial shadings (stops with varying alpha through a soft mask), transforms and
    /// blend modes in an isolated group, at the default instance of a variable font; a sweep gradient or a Porter-Duff composite mode
    /// is approximated and recorded as <c>ColorGlyphApproximated</c>. An <c>sbix</c> or <c>CBDT</c> glyph is its PNG (or JPEG) image
    /// from the strike chosen for the font size (the largest at most four times the size, else the smallest), placed by the strike's
    /// metrics. A program with only bitmaps and no outlines has no Type 0 font: every glyph goes to a Type 3 font.
    /// </para>
    /// <para>
    /// A malformed color table falls back to outline glyphs with a <c>ColorGlyphTableInvalid</c> warning (strict mode throws); a
    /// program whose only color table is <c>SVG </c> embeds monochrome with <c>ColorGlyphTableUnsupported</c>. Type 3 fonts are PDF
    /// 1.0, shadings in glyphs 1.3, images with soft masks 1.4; each is recorded. A mutation.
    /// </para>
    /// </remarks>
    public PdfCanvasFont EmbedFont(ReadOnlyMemory<byte> program, ColorGlyphs colorGlyphs) => EmbedFont(program, 0, colorGlyphs);

    private PdfCanvasFont EmbedFont(ReadOnlyMemory<byte> program, int faceIndex, ColorGlyphs colorGlyphs)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(faceIndex);
        if (!Enum.IsDefined(colorGlyphs))
        {
            throw new ArgumentOutOfRangeException(nameof(colorGlyphs), colorGlyphs, "Not a defined ColorGlyphs value.");
        }

        var resolution = new FontResolution(program, "embedded", FontMatchKind.Exact) { FaceIndex = faceIndex };
        return Embed(resolution, colorGlyphs, out string? problem)
            ?? throw new ArgumentException($"The font program cannot be embedded: {problem} (ISO 32000-2 §9.9, Table 124).", nameof(program));
    }

    /// <summary>The canvas font for a resolved program: its color font when it has usable color data and color is wanted, else its subset font.</summary>
    private PdfCanvasFont? Embed(FontResolution resolution, ColorGlyphs colorGlyphs, out string? problem)
    {
        bool unsupported = false;
        if (colorGlyphs == ColorGlyphs.Auto)
        {
            if (ColorCanvasFont.Get(this, resolution, out problem, out unsupported) is { } colored)
            {
                if (colored.Feature is { } feature)
                {
                    RequireFeature(feature);
                }

                return colored;
            }

            if (problem is not null)
            {
                return null;
            }
        }

        if (EmbeddedCanvasFont.Get(this, resolution, [], out _, out problem, cff: true) is not { } font)
        {
            return null;
        }

        RequireFeature(font.Feature);
        if (unsupported)
        {
            CreateFontProgramContext(font.Reference).Report(
                XRay.Pdf.Diagnostics.FontDiagnostics.ColorGlyphTableUnsupported,
                XRay.Pdf.Diagnostics.DiagnosticSeverity.Information,
                "The font program's only color table is an SVG table, which is not translated; its glyphs are written from their outlines (ISO 32000-2 §9.6.4).");
        }

        return font;
    }

    /// <summary>
    /// Embeds a TrueType, OpenType, CFF or Type 1 program as <see cref="EmbedFont(ReadOnlyMemory{byte})"/> does, and returns the font for
    /// <paramref name="writingMode"/>: the horizontal font, or its vertical variant (<see cref="PdfCanvasFont.GetVerticalFont"/>), a
    /// Type 0 font with <c>Identity-V</c> over the same subset.
    /// </summary>
    /// <param name="program">The program, as for <see cref="EmbedFont(ReadOnlyMemory{byte}, int)"/>; face 0 of a collection.</param>
    /// <param name="writingMode">The writing mode the font shows text in.</param>
    /// <returns>The font. Calls with the same program memory return fonts over one subset of the document, in either writing mode.</returns>
    /// <exception cref="ArgumentException">The program cannot be embedded, as for <see cref="EmbedFont(ReadOnlyMemory{byte}, int)"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="writingMode"/> is not a defined value.</exception>
    /// <remarks>
    /// ISO 32000-2 §9.7.5.2 (<c>Identity-H</c>, <c>Identity-V</c>), §9.7.6 and §9.7.4.3: the vertical font's CIDFont carries <c>W2</c> from
    /// the program's <c>vhea</c> and <c>vmtx</c> tables (vertical origins from <c>VORG</c>, else each glyph's top side bearing above its
    /// top), or <c>DW2</c> with the clause's defaults when it has none. The vertical font needs PDF 1.2. A mutation.
    /// </remarks>
    public PdfCanvasFont EmbedFont(ReadOnlyMemory<byte> program, WritingMode writingMode)
    {
        if (writingMode is not (WritingMode.Horizontal or WritingMode.Vertical))
        {
            throw new ArgumentOutOfRangeException(nameof(writingMode), writingMode, "The writing mode shall be Horizontal or Vertical.");
        }

        PdfCanvasFont font = EmbedFont(program, 0);
        return writingMode == WritingMode.Vertical ? font.GetVerticalFont()! : font;
    }

    /// <summary>Embeds the program the document's font resolvers find for <paramref name="query"/>, as <see cref="EmbedFont(ReadOnlyMemory{byte}, int)"/> does.</summary>
    /// <param name="query">What to look for: a PostScript or family name, and optionally style, weight and a Standard 14 stand-in.</param>
    /// <returns>The font, or <see langword="null"/> when no resolver finds a program for the query or the program it finds cannot be embedded.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="query"/> is <see langword="null"/>.</exception>
    /// <remarks>ISO 32000-2 §9.7.4–§9.7.6, §9.8, §9.9 and §9.10.3. A mutation the first time a program is embedded.</remarks>
    public PdfCanvasFont? EmbedFont(FontQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return FontResolvers.ResolveFont(query) is { } resolution ? Embed(resolution, ColorGlyphs.Auto, out _) : null;
    }
}
