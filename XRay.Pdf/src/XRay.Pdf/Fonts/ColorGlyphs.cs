namespace XRay.Pdf.Fonts;

/// <summary>Whether an embedded font shows glyphs from the program's color data (<c>COLR</c>/<c>CPAL</c>, <c>sbix</c>, <c>CBDT</c>/<c>CBLC</c>) or from its outlines.</summary>
/// <remarks>
/// ISO 32000-2 §9.6.4: PDF fonts carry no color tables, so a color glyph is written as a glyph procedure of a companion Type 3
/// font. See <see cref="PdfDocument.EmbedFont(ReadOnlyMemory{byte}, ColorGlyphs)"/>.
/// </remarks>
public enum ColorGlyphs
{
    /// <summary>Glyphs that have color data are drawn from it, through a companion Type 3 font; the others from their outlines.</summary>
    Auto,

    /// <summary>Every glyph is drawn from its outline, as for a program without color data.</summary>
    Monochrome,
}
