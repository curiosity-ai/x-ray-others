using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts;
using XRay.Pdf.Fonts.Color;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.TestSupport;
using XRay.Pdf.Text;

namespace XRay.Pdf.Tests.Fonts;

/// <summary>
/// Color glyphs written as Type 3 fonts: the glyphs of a <c>COLR</c>/<c>CPAL</c>, <c>sbix</c> or <c>CBDT</c>/<c>CBLC</c>
/// program that have color data go to companion Type 3 fonts, the others stay in the subset Type 0 font, and the text reads back
/// as the code points it was shown for, ZWJ sequences included. The fonts are OFL subsets of Bungee Color and Noto Color Emoji in
/// <c>tests/Corpus/color-fonts/</c>. ISO 32000-2 §9.6.4, §9.6.5.3, §9.10.3, §8.7.4.5.3, §8.7.4.5.4 and §8.9.5.
/// </summary>
public sealed class ColorGlyphWritingTests
{
    private const string Grinning = "\U0001F600";
    private const string Family = "\U0001F468‍\U0001F469‍\U0001F467";

    [Fact]
    public void Colr_version_0_glyphs_are_type_3_glyphs_that_fill_each_layer_outline_in_its_palette_color()
    {
        byte[] saved = Draw(ColorFonts.BungeeColor, ColorGlyphs.Auto, "HI");

        using PdfDocument reopened = PdfDocument.Open(saved);
        TextPage text = reopened.Pages[0].ExtractText();
        Assert.Equal("HI", text.Text);
        var font = Assert.IsType<PdfType3Font>(text.Glyphs[0].Font);
        Assert.Same(font.Dictionary, Assert.IsType<PdfType3Font>(text.Glyphs[1].Font).Dictionary);
        Assert.Equal(new Matrix(0.001, 0, 0, 0.001, 0, 0), font.FontMatrix);

        // Each procedure starts with d0 (colors allowed) and draws its glyph's form, whose two layers fill in CPAL palette 0.
        string procedure = Encoding.ASCII.GetString(reopened.DecodeStream(font.GetCharProc((byte)text.Glyphs[0].CharacterCode)!).Span);
        Assert.Matches(@"^[0-9.]+ 0 d0\nq\n1 0 0 1 0 0 cm\n/Fm1 Do\nQ$", procedure.TrimEnd());
        string form = FormContent(reopened, font, "Fm1");
        Assert.Contains("0.7882 0.0353 0 rg", form, StringComparison.Ordinal);
        Assert.Contains("1 0.5843 0.502 rg", form, StringComparison.Ordinal);
        Assert.DoesNotContain(reopened.Diagnostics, diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);
    }

    [Fact]
    public void A_colr_version_1_glyph_draws_its_gradients_as_axial_and_radial_shadings_under_its_layer_clips()
    {
        byte[] saved = Draw(ColorFonts.NotoColrV1, ColorGlyphs.Auto, Grinning);

        using PdfDocument reopened = PdfDocument.Open(saved);
        TextPage text = reopened.Pages[0].ExtractText();
        Assert.Equal(Grinning, text.Text);
        var font = Assert.IsType<PdfType3Font>(Assert.Single(text.Glyphs).Font);
        var form = (CosStream)reopened.Resolve(XObjects(reopened, font.Resources!)[new CosName("Fm1")]);
        var shadings = (CosDictionary)reopened.Resolve(((CosDictionary)reopened.Resolve(form.Dictionary[KnownNames.Resources]))[new CosName("Shading")]);
        int[] types = [.. shadings.Values.Select(value => (int)((CosInteger)((CosDictionary)reopened.Resolve(value))[new CosName("ShadingType")]).Value).Distinct().Order()];
        Assert.Contains(3, types);
        string content = Encoding.ASCII.GetString(reopened.DecodeStream(form).Span);
        Assert.Matches(@"\bW\s+n\b", content);
        Assert.Matches(@"/Sh[0-9]+\s+sh\b", content);
    }

    [Theory]
    [InlineData("colrv1")]
    [InlineData("sbix")]
    [InlineData("cbdt")]
    public void A_zwj_sequence_shaped_into_one_glyph_extracts_as_its_code_points(string kind)
    {
        ReadOnlyMemory<byte> program = ColorFonts.Get(kind);
        using PdfDocument document = PdfDocument.Create();
        PdfCanvasFont font = document.EmbedFont(program, ColorGlyphs.Auto);
        Assert.True(font.HasColorGlyphs);
        ShapedText shaped = font.Shape(Family + " " + Grinning, TextShaping.Default);
        Assert.Equal(3, shaped.Glyphs.Length);
        using (PdfCanvas canvas = document.Pages[0].CreateCanvas())
        {
            canvas.BeginText();
            canvas.SetFont(font, 24);
            canvas.MoveText(72, 700);
            canvas.ShowText(shaped);
            canvas.EndText();
        }

        using PdfDocument reopened = PdfDocument.Open(Saved(document));
        TextPage text = reopened.Pages[0].ExtractText();
        Assert.Equal(Family + " " + Grinning, text.Text);
        Assert.IsType<PdfType3Font>(text.Glyphs[0].Font);
        Assert.IsType<PdfType3Font>(text.Glyphs[^1].Font);
    }

    [Fact]
    public void An_sbix_glyph_is_its_png_image_placed_by_the_strike_metrics_and_the_space_stays_in_the_type_0_font()
    {
        byte[] saved = Draw(ColorFonts.NotoSbix, ColorGlyphs.Auto, Grinning + " " + Grinning);

        using PdfDocument reopened = PdfDocument.Open(saved);
        TextPage text = reopened.Pages[0].ExtractText();
        Assert.Equal(Grinning + " " + Grinning, text.Text);
        var font = Assert.IsType<PdfType3Font>(text.Glyphs[0].Font);
        Assert.IsType<PdfType0Font>(text.Glyphs[1].Font);
        Assert.Same(font.Dictionary, Assert.IsType<PdfType3Font>(text.Glyphs[2].Font).Dictionary);

        // The strike is 109 pixels per em, its images 136 x 128 pixels with their bottom 27 pixels below the baseline.
        string procedure = Encoding.ASCII.GetString(reopened.DecodeStream(font.GetCharProc((byte)text.Glyphs[0].CharacterCode)!).Span);
        Assert.Matches(@"^1245\.117 0 d0\nq\n1247\.7064 0 0 1174\.3119 0 -247\.7064 cm\n/Im1 Do\nQ$", procedure.TrimEnd());
        var image = (CosStream)reopened.Resolve(XObjects(reopened, font.Resources!)[new CosName("Im1")]);
        Assert.True(image.Dictionary.ContainsKey(new CosName("SMask")));

        // The advances are the program's (2550 of 2048 units per em) and those of one run: each glyph starts where the one before ends.
        Assert.Equal(Math.Round(2550 * 1000 / 2048.0, 3), font.GetWidth((byte)text.Glyphs[0].CharacterCode), 3);
        Assert.Equal(24 * Math.Round(2550 * 1000 / 2048.0, 3) / 1000, text.Glyphs[0].Advance.X, 3);
        for (int index = 1; index < text.Glyphs.Count; index++)
        {
            Assert.Equal(text.Glyphs[index - 1].Origin.X + text.Glyphs[index - 1].Advance.X, text.Glyphs[index].Origin.X, 3);
        }
    }

    [Fact]
    public void A_cbdt_program_without_outlines_writes_every_glyph_to_type_3_fonts_with_an_empty_procedure_for_the_space()
    {
        byte[] saved = Draw(ColorFonts.NotoCbdt, ColorGlyphs.Auto, Grinning + " ❤");

        using PdfDocument reopened = PdfDocument.Open(saved);
        TextPage text = reopened.Pages[0].ExtractText();
        Assert.Equal(Grinning + " ❤", text.Text);
        Assert.All(text.Glyphs, glyph => Assert.IsType<PdfType3Font>(glyph.Font));
        var font = (PdfType3Font)text.Glyphs[1].Font;
        string space = Encoding.ASCII.GetString(reopened.DecodeStream(font.GetCharProc((byte)text.Glyphs[1].CharacterCode)!).Span);
        Assert.Matches(@"^[0-9.]+ 0 d0$", space.TrimEnd());
        Assert.NotEqual(32u, text.Glyphs[1].CharacterCode);
    }

    [Fact]
    public void Monochrome_embeds_the_outlines_only()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCanvasFont font = document.EmbedFont(ColorFonts.BungeeColor, ColorGlyphs.Monochrome);
        Assert.False(font.HasColorGlyphs);
        byte[] saved = Draw(ColorFonts.BungeeColor, ColorGlyphs.Monochrome, "HI");
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.All(reopened.Pages[0].ExtractText().Glyphs, glyph => Assert.IsType<PdfType0Font>(glyph.Font));
    }

    [Fact]
    public void A_program_with_color_data_is_embedded_in_color_by_default_and_a_cbdt_program_needs_no_outlines()
    {
        using PdfDocument document = PdfDocument.Create();
        Assert.True(document.EmbedFont(ColorFonts.NotoColrV1).HasColorGlyphs);
        Assert.True(document.EmbedFont(ColorFonts.NotoCbdt).HasColorGlyphs);
        Assert.False(document.EmbedTrueTypeFont(ColorFonts.NotoColrV1).HasColorGlyphs);
        Assert.Throws<ArgumentOutOfRangeException>(() => document.EmbedFont(ColorFonts.NotoColrV1, (ColorGlyphs)7));
    }

    [Fact]
    public void A_malformed_colr_table_falls_back_to_outlines_with_a_warning_and_strict_mode_throws()
    {
        byte[] damaged = ColorFonts.WithTable(ColorFonts.BungeeColor, "COLR", table => table.AsSpan(4, 4).Fill(0xFF));
        using PdfDocument document = PdfDocument.Create();
        PdfCanvasFont font = document.EmbedFont(damaged, ColorGlyphs.Auto);
        Assert.False(font.HasColorGlyphs);
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Kind == FontDiagnostics.ColorGlyphTableInvalid && diagnostic.Severity == DiagnosticSeverity.Warning);

        using PdfDocument strict = PdfDocument.Create(new PdfOptions().UseStrict());
        Assert.Throws<DiagnosticException>(() => strict.EmbedFont(damaged, ColorGlyphs.Auto));
    }

    [Fact]
    public void More_than_254_color_glyphs_open_another_type_3_font_and_codes_skip_32()
    {
        using PdfDocument document = PdfDocument.Create();
        var fonts = new ColorType3Fonts("Test");
        var codes = new HashSet<(CosReference, byte)>();
        for (int glyph = 1; glyph <= 300; glyph++)
        {
            Assert.True(fonts.Include(document, glyph, 0, 500, "x", _ => ("500 0 d0"u8.ToArray(), new PdfRectangle(0, 0, 500, 700)), out _));
            Assert.True(fonts.TryGet(glyph, 0, out CosReference font, out byte code));
            Assert.NotEqual(32, code);
            Assert.True(codes.Add((font, code)));
        }

        Assert.Equal(2, fonts.Count);
        Assert.Equal(300, codes.Count);
    }

    [Fact]
    public void Every_colr_version_1_paint_format_writes_with_soft_masks_for_varying_alpha_an_isolated_group_for_blending_and_approximations_recorded()
    {
        byte[] program = ColorTableBuilder.Font(("COLR", ColorTableBuilder.ColrV1()), ("CPAL", ColorTableBuilder.Cpal()));
        using PdfDocument document = PdfDocument.Create();
        byte[] saved = Draw(document, program, "ABCDE");

        // A sweep gradient and the xor composite mode are approximated, once per font, as information.
        Diagnostic approximated = Assert.Single(document.Diagnostics, diagnostic => diagnostic.Kind == FontDiagnostics.ColorGlyphApproximated);
        Assert.Equal(DiagnosticSeverity.Information, approximated.Severity);
        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);

        using PdfDocument reopened = PdfDocument.Open(saved);
        TextPage text = reopened.Pages[0].ExtractText();
        Assert.Equal("ABCDE", text.Text);
        Assert.All(text.Glyphs, glyph => Assert.IsType<PdfType3Font>(glyph.Font));
        string file = Encoding.Latin1.GetString(saved);
        Assert.Contains("/SMask", file, StringComparison.Ordinal);
        Assert.Contains("/BM /Multiply", file, StringComparison.Ordinal);
        Assert.Contains("/I true", file, StringComparison.Ordinal);
        Assert.Contains("/ShadingType 2", file, StringComparison.Ordinal);
        Assert.Contains("/ShadingType 3", file, StringComparison.Ordinal);
    }

    [Fact]
    public void A_glyph_whose_paint_graph_is_malformed_is_written_from_its_outline_and_the_others_in_color()
    {
        // Glyph 13's composite points its backdrop at itself; the layers glyph (A) is unaffected.
        byte[] colr = ColorTableBuilder.ColrV1();
        byte[] program = ColorTableBuilder.Font(("COLR", BreakComposite(colr)), ("CPAL", ColorTableBuilder.Cpal()));
        using PdfDocument document = PdfDocument.Create();
        byte[] saved = Draw(document, program, "AD");
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Kind == FontDiagnostics.ColorGlyphTableInvalid);

        using PdfDocument reopened = PdfDocument.Open(saved);
        TextPage text = reopened.Pages[0].ExtractText();
        Assert.Equal("AD", text.Text);
        Assert.IsType<PdfType3Font>(text.Glyphs[0].Font);
        Assert.IsType<PdfType0Font>(text.Glyphs[1].Font);
    }

    [Theory]
    [InlineData("colrv1")]
    [InlineData("cbdt")]
    public void An_emoji_document_saved_as_pdf_a_2u_validates(string kind)
    {
        using PdfDocument document = PdfDocument.Create();
        document.Properties.Title = "Broadside color glyphs";
        PdfCanvasFont font = document.EmbedFont(ColorFonts.Get(kind), ColorGlyphs.Auto);
        using (PdfCanvas canvas = document.Pages[0].CreateCanvas())
        {
            canvas.BeginText();
            canvas.SetFont(font, 24);
            canvas.MoveText(72, 700);
            canvas.ShowText(font.Shape(Grinning + " " + Family, TextShaping.Default));
            canvas.EndText();
        }

        using var stream = new MemoryStream();
        document.Save(stream, new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA2u));
        using PdfDocument reopened = PdfDocument.Open(stream.ToArray());
        PdfAValidation validation = reopened.ValidatePdfA(PdfAConformance.PdfA2u);
        Assert.True(validation.IsConformant, string.Join(Environment.NewLine, validation.Violations));
    }

    [Theory]
    [InlineData(12, 2)]
    [InlineData(40, 1)]
    [InlineData(200, 3)]
    [InlineData(5, 0)]
    public void The_strike_is_the_largest_at_most_four_times_the_size_else_the_smallest(double size, int expected) =>
        Assert.Equal(expected, ColorBitmap.ChooseStrike([20, 160, 48, 800], size));

    private static string FormContent(PdfDocument document, PdfType3Font font, string name) =>
        Encoding.ASCII.GetString(document.DecodeStream((CosStream)document.Resolve(XObjects(document, font.Resources!)[new CosName(name)])).Span);

    private static CosDictionary XObjects(PdfDocument document, CosDictionary resources) =>
        (CosDictionary)document.Resolve(resources[new CosName("XObject")]);

    private static byte[] Draw(ReadOnlyMemory<byte> program, ColorGlyphs colorGlyphs, string line)
    {
        using PdfDocument document = PdfDocument.Create();
        return Draw(document, program, line, colorGlyphs);
    }

    /// <summary>The COLR table with the xor composite of <see cref="ColorTableBuilder.XorGlyph"/> made to name itself as its backdrop.</summary>
    private static byte[] BreakComposite(byte[] colr)
    {
        ColrTable table = ColrTable.Read(colr, new FontProgramContext())!;
        Assert.IsType<ColrCompositePaint>(table.GetPaint(ColorTableBuilder.XorGlyph, out _));
        byte[] broken = (byte[])colr.Clone();

        // The xor glyph's record is the last of the BaseGlyphList; its paint is a PaintComposite (format 32, mode 11).
        int list = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(broken.AsSpan(14));
        int record = list + 4 + (3 * 6);
        int paint = list + (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(broken.AsSpan(record + 2));
        Assert.Equal((32, 11), (broken[paint], broken[paint + 4]));
        broken[paint + 5] = broken[paint + 6] = broken[paint + 7] = 0;
        return broken;
    }

    private static byte[] Draw(PdfDocument document, ReadOnlyMemory<byte> program, string line, ColorGlyphs colorGlyphs = ColorGlyphs.Auto)
    {
        PdfCanvasFont font = document.EmbedFont(program, colorGlyphs);
        using (PdfCanvas canvas = document.Pages[0].CreateCanvas())
        {
            canvas.BeginText();
            canvas.SetFont(font, 24);
            canvas.MoveText(72, 700);
            canvas.ShowText(line);
            canvas.EndText();
        }

        return Saved(document);
    }

    private static byte[] Saved(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream, new PdfSaveOptions().WithUpdateModificationDate(false));
        return stream.ToArray();
    }
}
