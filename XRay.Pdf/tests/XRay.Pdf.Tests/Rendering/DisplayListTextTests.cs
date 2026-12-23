using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.Rendering;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Rendering;

/// <summary>
/// Text in the display list (ISO 32000-2 §9.4.3, §9.3.6, §9.2.4; ADR 0006): shown glyphs reach the backend as glyph runs carrying
/// the font program, glyph ids, text matrices and interned outlines, painted as the text rendering mode says.
/// </summary>
public sealed class DisplayListTextTests
{
    [Fact]
    public void Glyphs_of_an_embedded_truetype_font_reach_the_backend_as_one_run_with_their_ids_positions_and_outlines()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("text-truetype-embedded.pdf"));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // BT /F1 24 Tf 72 700 Td (HI) Tj ET: H is glyph 1 (width 800, so I starts 19.2 points later), I is glyph 2.
        Assert.Equal(
            [$"glyphs Fill TrueType 1 {new Matrix(24, 0, 0, 24, 72, 700)} 2 {new Matrix(24, 0, 0, 24, 72 + (800 * 24 / 1000.0), 700)} | fill DeviceGray 0"],
            recorder.Operations);

        // The program's glyph space is 1000 units per em, so a glyph maps to user space by its text matrix scaled by 1/1000.
        Assert.Equal(new Matrix(0.024, 0, 0, 0.024, 72, 700), recorder.Glyphs[0].Transform);
        Assert.Equal("M 100 0 L 100 700 L 300 700 L 300 0 Z", recorder.Glyphs[1].Outline);
        Assert.StartsWith("M 100 0 L 100 700 L 300 700 L 300 400", recorder.Glyphs[0].Outline, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("text-truetype-composite.pdf", "TrueType")]
    [InlineData("text-cff-embedded.pdf", "Cff")]
    [InlineData("text-opentype-cff-embedded.pdf", "OpenType")]
    [InlineData("text-type1-embedded.pdf", "Type1")]
    [InlineData("text-cid-identity-h.pdf", "TrueType")]
    [InlineData("text-cid-identity-v.pdf", "TrueType")]
    public void Glyphs_of_every_embedded_font_format_carry_their_program_and_outlines(string fileName, string format)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(fileName));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        Assert.All(recorder.Operations, line => Assert.StartsWith("glyphs Fill " + format + " ", line, StringComparison.Ordinal));
        Assert.Contains(recorder.Glyphs, glyph => glyph.Outline.Length > 0);
        Assert.All(recorder.Glyphs, glyph => Assert.Equal(format, glyph.Program?.Format.ToString()));
    }

    [Fact]
    public void A_composite_font_shows_the_glyph_each_cid_selects_and_cid_0s_glyph_for_a_cid_without_one()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("text-cid-identity-h.pdf"));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // <000100030002> at 24 pt: CIDs 1, 3, 2 select glyphs 1, 0 (past the program's three glyphs) and 2, advancing 19.2 and 14.4.
        Assert.Equal([1, 0, 2], recorder.Glyphs.Select(glyph => glyph.GlyphId));
        Assert.Equal([72, 91.2, 105.6], recorder.Glyphs.Select(glyph => Math.Round(glyph.Transform.E, 9)));
    }

    [Fact]
    public void A_vertical_composite_font_places_each_glyph_at_the_pen_minus_its_position_vector()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("text-cid-identity-v.pdf"));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // Pen at (300, 700), 671.2, 649.6 (w1y -1200 and -900 at 24 pt); position vectors (400, 880), (200, 880), (500, 900).
        Assert.Equal(
            [(290.4, 678.88), (295.2, 650.08), (288, 628)],
            recorder.Glyphs.Select(glyph => (Math.Round(glyph.Transform.E, 9), Math.Round(glyph.Transform.F, 9))));
    }

    [Fact]
    public void Each_rendering_mode_fills_strokes_both_or_neither_and_invisible_text_still_advances()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("text-render-modes.pdf"));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // 48 pt: H advances 0.8 x 48 and I 0.4 x 48; lines at y 230, 170, 110 and 50 from x 40.
        const string fill = " | fill DeviceRgb 0.2 0.4 0.8";
        const string stroke = " | stroke 4 Butt Round 10 [] 0 DeviceRgb 0.8 0.1 0.1";
        Assert.Equal(
            [
                $"glyphs Fill TrueType 1 {At(40, 230)} 2 {At(40 + (0.8 * 48), 230)}{fill}",
                $"glyphs Stroke TrueType 1 {At(40, 170)} 2 {At(40 + (0.8 * 48), 170)}{stroke}",
                $"glyphs FillStroke TrueType 1 {At(40, 110)} 2 {At(40 + (0.8 * 48), 110)}{fill}{stroke}",
                $"glyphs Invisible TrueType 1 {At(40, 50)} 2 {At(40 + (0.8 * 48), 50)}",
                $"glyphs Fill TrueType 2 {At(40 + (0.8 * 48) + (0.4 * 48), 50)}{fill}",
            ],
            recorder.Operations);

        static Matrix At(double x, double y) => new(48, 0, 0, 48, x, y);
    }

    private const string AxialPattern =
        "/Pattern << /P0 << /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 1 0] "
        + "/Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >> >> >> >>";

    [Fact]
    public void Text_in_a_shading_pattern_fills_each_glyph_outline_with_the_shading_and_keeps_the_run_for_its_positions()
    {
        // §8.7.4.1 with §9.4.3: /P0 is selected outside the text, so the shading stays in the page's space, not the text's.
        using PdfDocument document = PdfDocument.Open(TrueTypeTextSamples.Page("/Pattern cs /P0 scn BT /F1 10 Tf 100 700 Td (HI) Tj ET", AxialPattern));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        string shading = " | shading Axial " + Matrix.Identity + " background";
        Assert.Equal(
            [
                "transform " + recorder.Glyphs[0].Transform,
                "fill nonzero " + recorder.Glyphs[0].Outline + shading,
                "transform " + Matrix.Identity,
                $"glyphs Fill TrueType 1 {new Matrix(10, 0, 0, 10, 100, 700)}",
                "transform " + recorder.Glyphs[1].Transform,
                "fill nonzero " + recorder.Glyphs[1].Outline + shading,
                "transform " + Matrix.Identity,
                $"glyphs Fill TrueType 2 {new Matrix(10, 0, 0, 10, 108, 700)}",
            ],
            recorder.Operations);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_glyph_filled_in_a_colour_and_stroked_in_a_pattern_is_filled_by_the_run_then_stroked_in_user_space()
    {
        // §9.3.6 mode 2: the fill, then the stroke; the line width applies in user space, so the stroked outline is mapped there.
        using PdfDocument document = PdfDocument.Open(TrueTypeTextSamples.Page("0 0 1 rg /Pattern CS /P0 SCN 2 w BT /F1 10 Tf 2 Tr 100 700 Td (I) Tj ET", AxialPattern));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        Assert.Equal(2, recorder.Operations.Count);
        Assert.Equal($"glyphs FillStroke TrueType 2 {new Matrix(10, 0, 0, 10, 100, 700)} | fill DeviceRgb 0 0 1", recorder.Operations[0]);
        Assert.StartsWith("stroke 2 ", recorder.Operations[1], StringComparison.Ordinal);
        Assert.Contains("M 101 700 L 101 707 L 103 707 L 103 700 Z", recorder.Operations[1], StringComparison.Ordinal);
        Assert.Contains("shading Axial", recorder.Operations[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Text_in_a_tiling_pattern_paints_each_outline_with_the_cell_and_an_unusable_pattern_leaves_the_run_alone()
    {
        using PdfDocument document = PdfDocument.Open(TrueTypeTextSamples.Page(
            "/Pattern cs /Pattern CS BT /F1 10 Tf 2 Tr 100 700 Td /P0 scn /P0 SCN (I) Tj 0 Tr /None scn (I) Tj ET",
            "/Pattern << /P0 8 0 R >>",
            ContentSamples.Stream("0 0 1 rg 0 0 2 2 re f", "/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 4 4] /XStep 4 /YStep 4 /Resources << >>")));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // §9.3.6 mode 2 in patterns: the fill, the run that keeps the position, the stroke; then a run alone for what paints nothing.
        string[] paints = [.. recorder.Operations.Where(static line => !line.StartsWith("transform ", StringComparison.Ordinal)).Select(static line => line.Split(' ')[0])];
        Assert.Equal(["fill", "glyphs", "stroke", "glyphs"], paints);
        Assert.Equal([2, 2], recorder.Glyphs.Select(static glyph => glyph.GlyphId));
        Assert.DoesNotContain(recorder.Operations, static line => line.StartsWith("glyphs", StringComparison.Ordinal) && line.Contains('|', StringComparison.Ordinal));
    }

    [Fact]
    public void A_glyph_outline_is_read_from_the_program_once_per_list_however_often_it_is_shown()
    {
        var parser = new CountingParser();
        using PdfDocument document = new PdfEngine(new PdfOptions().UseFontProgramParser(parser)).Open(Corpus.Bytes("text-render-modes.pdf"));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // Nine glyphs shown, two distinct (H and I).
        Assert.Equal(9, recorder.Glyphs.Count);
        Assert.Equal(2, parser.Outlines);
    }

    [Fact]
    public void A_multiple_master_instance_whose_program_has_no_WeightVector_is_drawn_at_the_design_coordinates_of_its_BaseFont()
    {
        // ISO 32000-2 §9.6.2.3: /TestMM_550_ names the instance at weight 550 of an axis from 200 to 900, halfway between the two
        // masters (TN 5015 §3.7 to §3.9), so the blended width of the glyph is 100 + 200 × 0.5.
        Type1Builder builder = new Type1Builder()
            .Glyph(".notdef", "0 250 hsbw endchar")
            .Glyph("A", "0 500 hsbw 0 0 rmoveto 100 200 2 14 callothersubr pop hlineto 100 vlineto closepath endchar");
        builder.FontName = "TestMM";
        builder.ClearTextExtra = "/BlendDesignPositions [[0] [1]] def\n/BlendDesignMap [[[200 0] [900 1]]] def\n";
        (byte[] program, int length1, int length2, int length3) = builder.Build();
        byte[] file = ContentSamples.OnePage(
            "BT /F1 10 Tf 100 700 Td (A) Tj ET"u8.ToArray(),
            "/Font << /F1 5 0 R >>",
            "<< /Type /Font /Subtype /MMType1 /BaseFont /TestMM_550_ /FirstChar 65 /LastChar 65 /Widths [500] /FontDescriptor 6 0 R /Encoding /WinAnsiEncoding >>",
            "<< /Type /FontDescriptor /FontName /TestMM_550_ /Flags 32 /FontBBox [0 0 1000 1000] /ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 /FontFile 7 0 R >>",
            $"<< /Length {program.Length} /Length1 {length1} /Length2 {length2} /Length3 {length3} >>\nstream\n{System.Text.Encoding.Latin1.GetString(program)}\nendstream");
        using PdfDocument document = PdfDocument.Open(file);
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        Assert.Equal("M 0 0 L 200 0 L 200 100 Z", Assert.Single(recorder.Glyphs).Outline);
        Assert.Equal(["FontType1WeightVectorDerived"], [.. document.Diagnostics.Select(static diagnostic => diagnostic.Code)]);
    }

    /// <summary>Parses TrueType programs and counts the outlines read from them.</summary>
    private sealed class CountingParser : IFontProgramParser
    {
        private readonly XRay.Pdf.Fonts.TrueType.TrueTypeFontProgramParser _inner = new();

        public int Outlines { get; set; }

        public IReadOnlyList<FontProgramFormat> Formats => _inner.Formats;

        public bool CanParse(ReadOnlySpan<byte> data) => _inner.CanParse(data);

        public FontProgram? Parse(ReadOnlyMemory<byte> data, FontProgramContext context) =>
            _inner.Parse(data, context) is { } program ? new CountingProgram(program, this) : null;
    }

    /// <summary>A program that counts the outlines read from it and defers everything to the parsed one.</summary>
    private sealed class CountingProgram(FontProgram inner, CountingParser parser) : FontProgram
    {
        public override FontProgramFormat Format => inner.Format;

        public override int GlyphCount => inner.GlyphCount;

        public override Matrix FontMatrix => inner.FontMatrix;

        public override IReadOnlyList<FontCharacterMap> CharacterMaps => inner.CharacterMaps;

        public override GlyphOutlineStatus GetOutline(int glyphId, GlyphOutline outline)
        {
            parser.Outlines++;
            return inner.GetOutline(glyphId, outline);
        }

        public override GlyphMetrics GetMetrics(int glyphId) => inner.GetMetrics(glyphId);

        public override bool TryGetGlyphId(string glyphName, out int glyphId) => inner.TryGetGlyphId(glyphName, out glyphId);

        public override string? GetGlyphName(int glyphId) => inner.GetGlyphName(glyphId);
    }
}
