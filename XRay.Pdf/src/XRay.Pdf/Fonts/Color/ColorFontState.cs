using System.Buffers.Binary;
using XRay.Pdf.Fonts.TrueType;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Fonts.Color;

/// <summary>
/// One color program embedded in a document: the shared subset Type 0 font its outline glyphs go to (none for a program with only
/// bitmaps), the companion Type 3 fonts its color glyphs go to, and which glyph went where.
/// </summary>
/// <remarks>
/// ISO 32000-2 §9.6.4, §9.7.6 and §9.10.3. Every <see cref="ColorCanvasFont"/> of the program in the document is a view over this
/// state. Used only by mutations (showing text) and saves, which are single-threaded.
/// </remarks>
internal sealed class ColorFontState
{
    private readonly FontCharacterMap _cmap;
    private readonly SfntFile _sfnt;
    private OpenType.OpenTypeLayout? _layout;
    private bool _layoutRead;

    private ColorFontState(SharedFontSubset? subset, FontProgram program, FontCharacterMap cmap, SfntFile sfnt, ColorGlyphSource source, ColorType3Fonts companions, CosReference reference)
    {
        Subset = subset;
        Program = program;
        _cmap = cmap;
        _sfnt = sfnt;
        Source = source;
        Companions = companions;
        Reference = reference;
        Scale = program.FontMatrix.A * 1000;
        if (subset is not null)
        {
            (Name, Ascent, Descent, CapHeight, XHeight, FontBBox) = (subset.PostScriptName, subset.Ascent, subset.Descent, subset.CapHeight, subset.XHeight, subset.FontBBox);
        }
        else
        {
            Name = SharedFontSubset.Sanitize(program.PostScriptName);
            (double ascender, double descender) = SharedFontSubset.ReadAscent(program, sfnt);
            (double ascent, double descent) = (Math.Round(ascender * Scale), Math.Round(descender * Scale));
            Ascent = ascent > 0 ? ascent : 800;
            Descent = descent < 0 ? descent : -200;
            (double capHeight, double xHeight, _, _) = SharedFontSubset.ReadOs2(sfnt, Scale);
            CapHeight = capHeight > 0 ? capHeight : Ascent;
            XHeight = Math.Max(xHeight, 0);
            PdfRectangle box = program.FontBBox;
            FontBBox = new PdfRectangle(Math.Round(box.Left * Scale), Math.Round(box.Bottom * Scale), Math.Round(box.Right * Scale), Math.Round(box.Top * Scale));
        }
    }

    /// <summary>Gets the shared subset the outline glyphs go to, or <see langword="null"/> for a program with only bitmaps.</summary>
    public SharedFontSubset? Subset { get; }

    /// <summary>Gets the parsed program.</summary>
    public FontProgram Program { get; }

    /// <summary>Gets the program's color data.</summary>
    public ColorGlyphSource Source { get; }

    /// <summary>Gets the companion Type 3 fonts.</summary>
    public ColorType3Fonts Companions { get; }

    /// <summary>Gets the font dictionary <c>Tf</c> selects: the Type 0 font, or the first Type 3 font of a program with only bitmaps.</summary>
    public CosReference Reference { get; }

    /// <summary>Gets the scale from font units to thousandths of text space.</summary>
    public double Scale { get; }

    /// <summary>Gets the program's PostScript name, without a subset tag.</summary>
    public string Name { get; }

    /// <summary>Gets the ascent, in thousandths of the font size.</summary>
    public double Ascent { get; }

    /// <summary>Gets the descent (negative), in thousandths of the font size.</summary>
    public double Descent { get; }

    /// <summary>Gets the height of flat capitals, in thousandths of the font size.</summary>
    public double CapHeight { get; }

    /// <summary>Gets the height of flat lowercase letters, in thousandths of the font size, or 0.</summary>
    public double XHeight { get; }

    /// <summary>Gets the program's bounding box, in thousandths of the font size.</summary>
    public PdfRectangle FontBBox { get; }

    /// <summary>Gets the program's OpenType layout tables (read once), or <see langword="null"/>.</summary>
    public OpenType.OpenTypeLayout? Layout
    {
        get
        {
            if (Subset is not null)
            {
                return Subset.Layout;
            }

            if (!_layoutRead)
            {
                _layout = OpenType.OpenTypeLayout.Read(_sfnt, Program.GlyphCount, Scale);
                _layoutRead = true;
            }

            return _layout;
        }
    }

    /// <summary>
    /// Embeds a color program, or returns <see langword="null"/>: with <paramref name="problem"/> when it cannot be embedded at all;
    /// without, when it has no usable color data (the caller embeds it monochrome) and <paramref name="unsupported"/> when that is
    /// because its only color table is an <c>SVG </c> table.
    /// </summary>
    public static ColorFontState? Create(PdfDocument document, FontResolution resolution, out string? problem, out bool unsupported)
    {
        problem = null;
        unsupported = false;
        if (SfntFile.Open(resolution.Data, new FontProgramContext { FaceIndex = resolution.FaceIndex }) is not { } sfnt)
        {
            return null;
        }

        if (!ColorGlyphSource.HasColorTables(sfnt))
        {
            unsupported = ColorGlyphSource.HasOnlyUnsupportedColor(sfnt);
            return null;
        }

        SharedFontSubset? subset = null;
        FontProgram program;
        FontCharacterMap? cmap;
        var companions = new ColorType3Fonts(SharedFontSubset.Sanitize(sfnt.ReadPostScriptName()));
        CosReference reference;
        bool outlines = sfnt.Has(SfntFile.Tag("glyf")) || sfnt.Has(SfntFile.Tag("CFF "));
        if (outlines)
        {
            if (EmbeddedCanvasFont.Get(document, resolution, [], out _, out problem, cff: true) is null
                || document.FontSubsets.Find(document, resolution) is not { } shared)
            {
                return null;
            }

            subset = shared;
            program = shared.Program;
            cmap = shared.CharacterMap;
            reference = shared.Font;
        }
        else
        {
            if ((problem = SharedFontSubset.EmbeddingRestriction(sfnt, out _)) is not null)
            {
                return null;
            }

            program = BitmapProgram(document, sfnt);
            if ((cmap = EmbeddedCanvasFont.PickCharacterMap(program)) is null)
            {
                problem = "it has no Unicode cmap subtable (3, 10), (3, 1) or (0, any) to map characters to glyphs";
                return null;
            }

            reference = companions.FontAt(document, 0);
        }

        if (ColorGlyphSource.Open(sfnt, program, document.CreateFontProgramContext(reference)) is not { } source)
        {
            problem = outlines ? null : "its color tables are malformed and it has no glyf or CFF outlines to fall back to";
            return null;
        }

        return new ColorFontState(subset, program, cmap, sfnt, source, companions, reference);
    }

    /// <summary>
    /// The program of a font with only bitmaps (no <c>glyf</c> or <c>CFF </c> table): its <c>cmap</c>, metrics and names read as a
    /// TrueType program whose every glyph is empty.
    /// </summary>
    private static TrueTypeFontProgram BitmapProgram(PdfDocument document, SfntFile sfnt)
    {
        ReadOnlyMemory<byte>? Read(string tag) => sfnt.TryGetTable(SfntFile.Tag(tag), out ReadOnlyMemory<byte> table) ? table : null;
        ReadOnlyMemory<byte>? maxp = Read("maxp");
        int glyphs = maxp is { Length: >= 6 } table ? BinaryPrimitives.ReadUInt16BigEndian(table.Span[4..]) : 0;
        return TrueTypeFontProgram.Create(
            sfnt, ReadOnlyMemory<byte>.Empty, new byte[(glyphs + 1) * 4], document.CreateFontProgramContext(null), Read("head"), Read("hhea"), Read("hmtx"), maxp, Read("cmap"), Read("post"));
    }

    /// <summary>Whether the font's objects are still the document's.</summary>
    public bool IsIntact(PdfDocument document) =>
        (Subset is null || Subset.IsIntact(document)) && document.Resolve(Reference) is CosDictionary;

    /// <summary>The glyph the program's Unicode cmap gives <paramref name="scalar"/>, or 0 when it has none.</summary>
    public int GlyphFor(int scalar)
    {
        int glyph = _cmap.GetGlyphId(scalar);
        return glyph > 0 && glyph < Program.GlyphCount ? glyph : 0;
    }

    /// <summary>The advance of <paramref name="glyph"/> in thousandths of the font size.</summary>
    public double WidthOf(int glyph) => Subset?.WidthOf(glyph) ?? Math.Round(Program.GetMetrics(glyph).AdvanceWidth * Scale, 3);

    /// <summary>
    /// Records a shown glyph: a color glyph (every glyph of a program with only bitmaps) in a companion Type 3 font, writing its
    /// procedure the first time; any other in the shared subset.
    /// </summary>
    /// <returns>Whether <c>ToUnicode</c> maps the glyph to exactly <paramref name="text"/>.</returns>
    public bool OnShown(PdfDocument document, in CanvasGlyph glyph, ReadOnlySpan<char> text, double fontSize)
    {
        int id = glyph.Key;
        double width = glyph.Width;
        if (Source.HasColor(id) || Subset is null)
        {
            int strike = Source.StrikeFor(id, fontSize);
            if (Companions.Include(document, id, strike, width, text, resources => Source.Write(document, id, strike, width, resources), out bool mapped))
            {
                return mapped;
            }

            // The glyph's color data was malformed (and reported): its outline instead, or, without outlines, an empty glyph.
            if (Subset is null)
            {
                strike = Source.StrikeFor(id, fontSize);
                _ = Companions.Include(document, id, strike, width, text, resources => Source.Write(document, id, strike, width, resources), out mapped);
                return mapped;
            }
        }

        return Subset!.Include(document, id, text);
    }

    /// <summary>The companion font and one-byte code a shown glyph is written with, or <see langword="null"/> when it is in the shared subset.</summary>
    public CosReference? CompanionOf(int glyph, double fontSize, out byte code)
    {
        if (Companions.TryGet(glyph, Source.StrikeFor(glyph, fontSize), out CosReference font, out code))
        {
            return font;
        }

        code = 0;
        return null;
    }
}

/// <summary>A document's color programs, one per embedded program (its bytes and face).</summary>
/// <remarks>Used only by mutations, which are single-threaded.</remarks>
internal sealed class ColorFontStates
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PdfDocument, ColorFontStates> Documents = new();
    private readonly Dictionary<(ReadOnlyMemory<byte> Data, int FaceIndex), ColorFontState> _states = [];

    /// <summary>The intact state of a program, or <see langword="null"/> when the document has none (or its fonts were removed).</summary>
    public ColorFontState? Find(PdfDocument document, FontResolution resolution)
    {
        var key = (resolution.Data, resolution.FaceIndex);
        if (_states.TryGetValue(key, out ColorFontState? state) && !state.IsIntact(document))
        {
            _ = _states.Remove(key);
            return null;
        }

        return state;
    }

    /// <summary>The color programs of <paramref name="document"/>, created on first use and released with the document.</summary>
    public static ColorFontStates Of(PdfDocument document) => Documents.GetValue(document, static _ => new ColorFontStates());

    /// <summary>Records <paramref name="state"/> as the program's.</summary>
    public void Add(FontResolution resolution, ColorFontState state) => _states[(resolution.Data, resolution.FaceIndex)] = state;
}
