using System.Text;
using XRay.Pdf.Fonts.Cff;
using XRay.Pdf.Fonts.TrueType;

namespace XRay.Pdf.Fonts;

/// <summary>
/// An embedded TrueType, OpenType or CFF program a canvas (or a form field appearance) shows text with: a Type 0 font with
/// <c>Identity-H</c> two-byte codes over a CIDFontType2 (TrueType outlines) or CIDFontType0 (CFF outlines) whose CIDs are the
/// program's glyph ids, backed by the document's one growing subset of the program.
/// </summary>
/// <remarks>
/// ISO 32000-2 §9.7.4–§9.7.6, §9.8, §9.9 and §9.10.3; see <see cref="SharedFontSubset"/> for the objects written and how the subset
/// grows and is completed before a save. A character maps to the glyph the program's Unicode <c>cmap</c> subtable gives it ((3, 10),
/// else (3, 1), else (0, any)), or for a bare CFF program, which has none, to the glyph its charset names after the character (Adobe
/// Glyph List); every glyph the canvas writes is recorded in the subset with the character it was written for, which
/// the <c>ToUnicode</c> CMap maps it back to. <see cref="PdfCanvasFont.Shape"/> applies the program's <c>GSUB</c> table; the font has no
/// kerning of its own yet (the program's <c>kern</c> and <c>GPOS</c> tables are issue 175 upstream).
/// <para>ISO 19005-2 §6.2.11.</para>
/// </remarks>
internal sealed class EmbeddedCanvasFont : PdfCanvasFont
{
    private readonly SharedFontSubset _subset;
    private readonly Func<int, double>? _verticalAdvance;

    private EmbeddedCanvasFont(PdfDocument document, SharedFontSubset subset)
        : base(document, subset.Font) => _subset = subset;

    /// <summary>The vertical font over <paramref name="subset"/>: only <see cref="GetVerticalFont"/> makes one, so the vertical code stays out of apps that never call it.</summary>
    private EmbeddedCanvasFont(PdfDocument document, SharedFontSubset subset, Objects.CosReference vertical)
        : base(document, vertical)
    {
        _subset = subset;
        _verticalAdvance = subset.VerticalAdvanceOf;
    }

    private bool IsVertical => _verticalAdvance is not null;

    /// <summary>The font over <paramref name="subset"/>, a shared subset of <paramref name="document"/>; no glyph is added.</summary>
    public static EmbeddedCanvasFont Over(PdfDocument document, SharedFontSubset subset) => new(document, subset);

    /// <inheritdoc/>
    /// <remarks>ISO 32000-2 §9.7.5.2: <c>Identity-H</c> or <c>Identity-V</c>.</remarks>
    public override WritingMode WritingMode => IsVertical ? WritingMode.Vertical : WritingMode.Horizontal;

    /// <inheritdoc/>
    /// <remarks>
    /// ISO 32000-2 §9.7.5.2 (<c>Identity-V</c>), §9.7.6 and §9.7.4.3 (<c>W2</c>, <c>DW2</c>): a second Type 0 font dictionary over the same
    /// CIDFont, program and <c>ToUnicode</c> CMap (see <see cref="SharedFontSubset.VerticalFont"/>), added on the first call. Its glyphs'
    /// advances are vertical: <see cref="PdfCanvasFont.MeasureWidth(ReadOnlySpan{char}, double)"/> measures down the column.
    /// </remarks>
    public override PdfCanvasFont GetVerticalFont()
    {
        if (IsVertical)
        {
            return this;
        }

        if (_subset.VerticalCanvasFont is not { } vertical || !vertical.Reference.Equals(_subset.VerticalFont(Document)))
        {
            _subset.VerticalCanvasFont = vertical = new EmbeddedCanvasFont(Document, _subset, _subset.VerticalFont(Document));
            Document.RequireFeature(Writing.VersionedFeatures.VerticalCompositeFont);
        }

        return vertical;
    }

    /// <inheritdoc/>
    public override string Name => _subset.PostScriptName;

    /// <inheritdoc/>
    public override double Ascent => _subset.Ascent;

    /// <inheritdoc/>
    public override double Descent => _subset.Descent;

    /// <inheritdoc/>
    public override double CapHeight => _subset.CapHeight;

    /// <inheritdoc/>
    public override double XHeight => _subset.XHeight;

    /// <inheritdoc/>
    public override PdfRectangle FontBBox => _subset.FontBBox;

    /// <inheritdoc/>
    internal override int CodeLength => 2;

    /// <summary>Gets the feature (and PDF version) the font needs: <c>FontFile2</c>, or <c>FontFile3</c> <c>CIDFontType0C</c> or <c>OpenType</c>.</summary>
    public Writing.VersionedFeature Feature => _subset.Feature;

    /// <summary>
    /// Returns the document's font for a TrueType program (or, with <paramref name="cff"/>, an OpenType or bare CFF program with CFF
    /// outlines), adding the subset font to the document the first time the program is embedded; the glyphs of
    /// <paramref name="text"/> are added to its subset at once.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="resolution">The program's bytes and face (from a caller or a font resolver).</param>
    /// <param name="text">Text the font must be able to show, whose glyphs it includes at once; may be empty.</param>
    /// <param name="uncovered">The first character of <paramref name="text"/> the program has no glyph for, else <see langword="null"/>.</param>
    /// <param name="problem">Why the program cannot be embedded, else <see langword="null"/>.</param>
    /// <param name="cff">Whether a program with CFF outlines may be embedded (as <c>FontFile3</c>, issue 151 upstream).</param>
    /// <returns>The font, or <see langword="null"/> when <paramref name="uncovered"/> or <paramref name="problem"/> is set.</returns>
    public static EmbeddedCanvasFont? Get(PdfDocument document, FontResolution resolution, IReadOnlyList<string> text, out string? uncovered, out string? problem, bool cff = false)
    {
        uncovered = null;
        problem = null;
        Dictionary<int, int>? glyphs;
        if (document.FontSubsets.Find(document, resolution) is { } shared)
        {
            if ((glyphs = shared.Cover(text, out uncovered)) is null)
            {
                return null;
            }

            shared.Include(document, glyphs);
            return new EmbeddedCanvasFont(document, shared);
        }

        if (Prepare(document, resolution, cff, out problem) is not { } prepared)
        {
            return null;
        }

        if ((glyphs = SharedFontSubset.Cover(prepared.Map, prepared.Program.GlyphCount, text, out uncovered)) is null
            || SharedFontSubset.Create(document, prepared.Source, prepared.Program, prepared.Map, glyphs, out problem) is not { } created)
        {
            return null;
        }

        document.FontSubsets.Add(resolution, created);
        return new EmbeddedCanvasFont(document, created);
    }

    /// <summary>
    /// Embeds the glyphs <paramref name="glyphs"/> (character to glyph id) of a resolved program in the document's shared subset of
    /// it, created when the document has none (issue 229 upstream: the program of a font a PDF/A conversion embeds). TrueType, OpenType,
    /// bare CFF and Type 1 programs are accepted, as by <see cref="PdfDocument.EmbedFont(ReadOnlyMemory{byte}, int)"/>.
    /// </summary>
    /// <returns>The shared subset, or <see langword="null"/> with <paramref name="problem"/> when the program cannot be embedded.</returns>
    public static SharedFontSubset? Embed(PdfDocument document, FontResolution resolution, Dictionary<int, int> glyphs, out string? problem)
    {
        problem = null;
        if (document.FontSubsets.Find(document, resolution) is { } shared)
        {
            shared.Include(document, glyphs);
            return shared;
        }

        if (Prepare(document, resolution, cff: true, out problem) is not { } prepared
            || SharedFontSubset.Create(document, prepared.Source, prepared.Program, prepared.Map, glyphs, out problem) is not { } created)
        {
            return null;
        }

        document.FontSubsets.Add(resolution, created);
        return created;
    }

    /// <summary>
    /// Adds a subset of <paramref name="glyphs"/> of a program as a font of its own, which no other text shares or grows (issue 669 upstream:
    /// a font whose widths differ from the program's keeps them in its own CIDFont); <see langword="null"/> with the reason when the
    /// program cannot be embedded.
    /// </summary>
    public static SharedFontSubset? EmbedUnshared(PdfDocument document, FontResolution resolution, Dictionary<int, int> glyphs, out string? problem) =>
        Prepare(document, resolution, cff: true, out problem) is { } prepared
            ? SharedFontSubset.Create(document, prepared.Source, prepared.Program, prepared.Map, glyphs, out problem)
            : null;

    /// <summary>The program to embed, its parsed form and its Unicode map; <see langword="null"/> with the reason when it cannot be embedded.</summary>
    private static (EmbeddedProgram Source, FontProgram Program, FontCharacterMap Map)? Prepare(PdfDocument document, FontResolution resolution, bool cff, out string? problem)
    {
        problem = null;
        EmbeddedProgram source;
        FontResolution parsed = resolution;
        if (cff && resolution.FaceIndex == 0 && CffFont.IsHeader(resolution.Data.Span))
        {
            source = new EmbeddedProgram(EmbeddedOutlines.Cff, null, resolution.Data);
        }
        else if (cff && resolution.FaceIndex == 0 && Type1.Type1FontProgramParser.IsType1(resolution.Data.Span))
        {
            // Issue 152 upstream: a Type 1 program converts to a bare CFF program, which embeds and subsets as one.
            if (document.GetSubstituteProgram(resolution, reference: null) is not Type1.Type1FontProgram type1)
            {
                problem = "it is a damaged Type 1 program";
                return null;
            }

            if (Type1.Type1CffConverter.Convert(type1, out problem) is not { } converted)
            {
                return null;
            }

            source = new EmbeddedProgram(EmbeddedOutlines.Cff, null, converted);
            parsed = new FontResolution(converted, resolution.Name, resolution.MatchKind);
        }
        else if (SfntFile.Open(resolution.Data, new FontProgramContext { FaceIndex = resolution.FaceIndex }) is { } sfnt)
        {
            if (sfnt.Has(SfntFile.Tag("glyf")))
            {
                source = new EmbeddedProgram(EmbeddedOutlines.TrueType, sfnt, resolution.Data);
            }
            else if (cff && sfnt.Has(SfntFile.Tag("CFF ")))
            {
                source = new EmbeddedProgram(EmbeddedOutlines.OpenTypeCff, sfnt, resolution.Data);
            }
            else
            {
                problem = cff
                    ? "it has neither a glyf nor a CFF table (CFF2 and bitmap-only programs are not embedded)"
                    : "it has no glyf table (an OpenType program with CFF outlines, which EmbedFont embeds as FontFile3)";
                return null;
            }
        }
        else
        {
            problem = cff
                ? "it is not a TrueType, OpenType, CFF or Type 1 program (or the face index is out of range)"
                : "it is not a TrueType or OpenType program (or the face index is out of range)";
            return null;
        }

        if (document.GetSubstituteProgram(parsed, reference: null) is not { } program
            || (PickCharacterMap(program) ?? GlyphNameCharacterMap.Create(program)) is not { } cmap)
        {
            problem = source.Outlines == EmbeddedOutlines.Cff
                ? "its glyphs have no names the Adobe Glyph List maps to characters (a CID-keyed CFF program has none)"
                : "it has no Unicode cmap subtable (3, 10), (3, 1) or (0, any) to map characters to glyphs";
            return null;
        }

        return (source, program, cmap);
    }

    /// <inheritdoc/>
    internal override bool TryGetGlyph(int scalar, out CanvasGlyph glyph)
    {
        int id = _subset.GlyphFor(scalar);
        glyph = id > 0 ? new CanvasGlyph((uint)id, AdvanceOf(id), id, scalar) : default;
        return id > 0;
    }

    /// <inheritdoc/>
    internal override bool OnShown(in CanvasGlyph glyph, ReadOnlySpan<char> text) => _subset.Include(Document, glyph.Key, text);

    /// <inheritdoc/>
    internal override OpenType.OpenTypeLayout? OpenTypeLayout => _subset.Layout;

    /// <inheritdoc/>
    /// <remarks>The program's <c>GPOS</c> pair adjustment under the default features, else its <c>kern</c> table (OpenType "GPOS" lookup type 2, "kern" format 0).</remarks>
    internal override int GetKerning(in CanvasGlyph left, in CanvasGlyph right)
    {
        if (IsVertical || _subset.Layout is not { } layout)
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

    /// <summary>A glyph's advance along the line: its width, or in the vertical font its vertical advance (§9.2.4, w0 or w1).</summary>
    private double AdvanceOf(int glyph) => _verticalAdvance is { } vertical ? vertical(glyph) : _subset.WidthOf(glyph);

    /// <inheritdoc/>
    internal override bool TryGetGlyphById(int glyphId, out CanvasGlyph glyph)
    {
        bool valid = glyphId >= 0 && glyphId < _subset.GlyphCount;
        glyph = valid ? new CanvasGlyph((uint)glyphId, AdvanceOf(glyphId), glyphId) : default;
        return valid;
    }

    /// <inheritdoc/>
    internal override string DescribeUnencodable(Rune character, int index) =>
        $"The character {Describe(character)} at index {index} has no glyph in the embedded font {Name}: its Unicode cmap maps it to none "
        + "(ISO 32000-2 §9.7.4.2). Show it in a font whose program has a glyph for it.";

    /// <summary>The Unicode subtable: (3, 10), else (3, 1), else (0, any).</summary>
    internal static FontCharacterMap? PickCharacterMap(FontProgram program)
    {
        FontCharacterMap? best = null;
        int rank = 0;
        foreach (FontCharacterMap map in program.CharacterMaps)
        {
            int candidate = (map.PlatformId, map.EncodingId) switch
            {
                (3, 10) => 3,
                (3, 1) => 2,
                (0, _) => 1,
                _ => 0,
            };
            if (candidate > rank)
            {
                (best, rank) = (map, candidate);
            }
        }

        return best;
    }
}
