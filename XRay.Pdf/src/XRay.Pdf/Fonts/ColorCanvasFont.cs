using System.Text;
using XRay.Pdf.Fonts.Color;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Fonts;

/// <summary>
/// An embedded color program a canvas shows text with: outline glyphs through the program's shared subset Type 0 font, color glyphs
/// through companion Type 3 fonts; the canvas switches between them (<c>Tf</c>) inside a run without changing its advances.
/// </summary>
/// <remarks>
/// ISO 32000-2 §9.6.4 (Type 3 fonts), §9.7.6 (Type 0 fonts) and §9.10.3 (<c>ToUnicode</c>); see <see cref="ColorFontState"/>,
/// <see cref="ColorGlyphSource"/> and <see cref="ColorType3Fonts"/>. Characters map to glyphs, and shaping, measuring and kerning
/// work, as for <see cref="EmbeddedCanvasFont"/>. A program with only bitmaps has no Type 0 font: every glyph goes to a Type 3
/// font, and <c>Tf</c> selects the first one.
/// </remarks>
internal sealed class ColorCanvasFont : PdfCanvasFont
{
    private readonly ColorFontState _state;

    private ColorCanvasFont(PdfDocument document, ColorFontState state)
        : base(document, state.Reference) => _state = state;

    /// <inheritdoc/>
    public override string Name => _state.Name;

    /// <inheritdoc/>
    public override double Ascent => _state.Ascent;

    /// <inheritdoc/>
    public override double Descent => _state.Descent;

    /// <inheritdoc/>
    public override double CapHeight => _state.CapHeight;

    /// <inheritdoc/>
    public override double XHeight => _state.XHeight;

    /// <inheritdoc/>
    public override PdfRectangle FontBBox => _state.FontBBox;

    /// <inheritdoc/>
    internal override int CodeLength => 2;

    /// <inheritdoc/>
    internal override bool HasCompanionFonts => true;

    /// <summary>Gets the feature (and PDF version) the outline font needs, or <see langword="null"/> for a program with only bitmaps.</summary>
    public Writing.VersionedFeature? Feature => _state.Subset?.Feature;

    /// <summary>
    /// Returns the document's color font for a program, adding it the first time; <see langword="null"/> with
    /// <paramref name="problem"/> when it cannot be embedded, or without when it has no usable color data (and
    /// <paramref name="unsupported"/> when its only color table is an SVG table).
    /// </summary>
    public static ColorCanvasFont? Get(PdfDocument document, FontResolution resolution, out string? problem, out bool unsupported)
    {
        problem = null;
        unsupported = false;
        if (!MayHaveColor(resolution))
        {
            // Most programs: a scan of the table directory, nothing allocated.
            return null;
        }

        if (document.ColorFonts.Find(document, resolution) is { } known)
        {
            return new ColorCanvasFont(document, known);
        }

        if (ColorFontState.Create(document, resolution, out problem, out unsupported) is not { } state)
        {
            return null;
        }

        document.ColorFonts.Add(resolution, state);
        return new ColorCanvasFont(document, state);
    }

    /// <summary>Whether the program's table directory has a color table (or an SVG table to report), or names a later face of a collection.</summary>
    private static bool MayHaveColor(FontResolution resolution)
    {
        ReadOnlySpan<byte> data = resolution.Data.Span;
        if (resolution.FaceIndex > 0)
        {
            return true;
        }

        foreach (string tag in (ReadOnlySpan<string>)["COLR", "sbix", "CBLC", "SVG "])
        {
            if (TrueType.SfntFile.HasTable(data, TrueType.SfntFile.Tag(tag)))
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc/>
    internal override bool TryGetGlyph(int scalar, out CanvasGlyph glyph)
    {
        int id = _state.GlyphFor(scalar);
        glyph = id > 0 ? new CanvasGlyph((uint)id, _state.WidthOf(id), id, scalar) : default;
        return id > 0;
    }

    /// <inheritdoc/>
    internal override bool TryGetGlyphById(int glyphId, out CanvasGlyph glyph)
    {
        bool valid = glyphId >= 0 && glyphId < _state.Program.GlyphCount;
        glyph = valid ? new CanvasGlyph((uint)glyphId, _state.WidthOf(glyphId), glyphId) : default;
        return valid;
    }

    /// <inheritdoc/>
    internal override bool OnShown(in CanvasGlyph glyph, ReadOnlySpan<char> text) => OnShown(glyph, text, 12);

    /// <inheritdoc/>
    internal override bool OnShown(in CanvasGlyph glyph, ReadOnlySpan<char> text, double fontSize) => _state.OnShown(Document, glyph, text, fontSize);

    /// <inheritdoc/>
    internal override CosReference? GetCompanion(in CanvasGlyph glyph, double fontSize, out byte code) => _state.CompanionOf(glyph.Key, fontSize, out code);

    /// <inheritdoc/>
    internal override OpenType.OpenTypeLayout? OpenTypeLayout => _state.Layout;

    /// <inheritdoc/>
    internal override int GetKerning(in CanvasGlyph left, in CanvasGlyph right)
    {
        if (_state.Layout is not { } layout)
        {
            return 0;
        }

        double adjustment = layout.PairAdjustment(left.Key, right.Key, out bool exhausted);
        if (exhausted)
        {
            OpenType.OpenTypeShaper.ReportExhausted(this, substitution: false);
        }

        return (int)Math.Round(adjustment);
    }

    /// <inheritdoc/>
    internal override string DescribeUnencodable(Rune character, int index) =>
        $"The character {Describe(character)} at index {index} has no glyph in the embedded font {Name}: its Unicode cmap maps it to none "
        + "(ISO 32000-2 §9.7.4.2). Show it in a font whose program has a glyph for it.";
}
