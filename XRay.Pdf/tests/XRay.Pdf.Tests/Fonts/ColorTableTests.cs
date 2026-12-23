using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts;
using XRay.Pdf.Fonts.Color;
using XRay.Pdf.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Fonts;

/// <summary>
/// The color table parsers of issue 685 upstream over synthesized tables (<see cref="ColorTableBuilder"/>) and malformed ones: every
/// COLR version 1 paint format, version 0 records, CPAL palettes, sbix strikes with <c>dupe</c> glyphs, and every CBLC index
/// subtable format with CBDT image formats 17 to 19. OpenType specification, "COLR", "CPAL", "sbix", "CBLC" and "CBDT".
/// </summary>
public sealed class ColorTableTests
{
    [Fact]
    public void Every_colr_version_1_paint_format_decodes_to_its_paint()
    {
        var context = new FontProgramContext();
        ColrTable colr = ColrTable.Read(ColorTableBuilder.ColrV1(), context)!;
        Assert.Equal(1, colr.Version);
        Assert.Equal([ColorTableBuilder.LayersGlyph, ColorTableBuilder.MultiplyGlyph, ColorTableBuilder.ReuseGlyph, ColorTableBuilder.XorGlyph, ColorTableBuilder.Version0Glyph], colr.BaseGlyphs());

        var layers = Assert.IsType<ColrLayersPaint>(colr.GetPaint(ColorTableBuilder.LayersGlyph, out string? problem));
        Assert.Null(problem);
        Assert.Equal(28, layers.Layers.Length);
        Assert.Equal(new ColrSolidPaint(0, 1), Assert.IsType<ColrGlyphPaint>(layers.Layers[0]).Paint);
        Assert.Equal(new ColrSolidPaint(3, 0.5), Assert.IsType<ColrGlyphPaint>(layers.Layers[1]).Paint);
        var linear = Assert.IsType<ColrLinearGradientPaint>(Assert.IsType<ColrGlyphPaint>(layers.Layers[2]).Paint);
        Assert.Equal((new PathPoint(0, 0), new PathPoint(500, 0), new PathPoint(0, 500)), (linear.P0, linear.P1, linear.P2));
        Assert.Equal([new ColrColorStop(0, 0, 1), new ColrColorStop(1, 1, 1), new ColrColorStop(0.5, 2, 0.5)], linear.Line.Stops);
        Assert.Equal(1, Assert.IsType<ColrLinearGradientPaint>(((ColrGlyphPaint)layers.Layers[3]).Paint).Line.Extend);
        var radial = Assert.IsType<ColrRadialGradientPaint>(((ColrGlyphPaint)layers.Layers[4]).Paint);
        Assert.Equal((new PathPoint(400, 350), 0d, new PathPoint(600, 350), 400d, 2), (radial.Center0, radial.Radius0, radial.Center1, radial.Radius1, radial.Line.Extend));
        Assert.IsType<ColrRadialGradientPaint>(((ColrGlyphPaint)layers.Layers[5]).Paint);
        var sweep = Assert.IsType<ColrSweepGradientPaint>(((ColrGlyphPaint)layers.Layers[6]).Paint);
        Assert.Equal((0d, 180d), (sweep.StartAngle, sweep.EndAngle));
        Assert.IsType<ColrSweepGradientPaint>(((ColrGlyphPaint)layers.Layers[7]).Paint);

        // Formats 12 to 31, each normalized to a matrix.
        Matrix[] matrices = [.. layers.Layers.Skip(8).Select(layer => Assert.IsType<ColrTransformPaint>(layer).Matrix)];
        AssertMatrix(new Matrix(1, 0, 0.2, 1, 10, 20), matrices[0]);
        AssertMatrix(new Matrix(0.9, 0, 0, 0.9, 0, 0), matrices[1]);
        AssertMatrix(Matrix.CreateTranslation(30, -40), matrices[2]);
        AssertMatrix(Matrix.CreateTranslation(30, -40), matrices[3]);
        AssertMatrix(Matrix.CreateScale(0.5, 1.5), matrices[4]);
        AssertMatrix(new Matrix(0.5, 0, 0, 0.75, 250, 87.5), matrices[6]);
        AssertMatrix(Matrix.CreateScale(0.8, 0.8), matrices[8]);
        AssertMatrix(new Matrix(0.8, 0, 0, 0.8, 100, 70), matrices[10]);
        double half = Math.Sqrt(0.5);
        AssertMatrix(new Matrix(half, half, -half, half, 0, 0), matrices[12]);
        PathPoint pivot = matrices[14].Transform(500, 350);
        Assert.Equal((500, 350), (Math.Round(pivot.X, 6), Math.Round(pivot.Y, 6)));
        AssertMatrix(new Matrix(1, Math.Tan(-0.1 * Math.PI), -Math.Tan(0.1 * Math.PI), 1, 0, 0), matrices[16]);
        PathPoint skewPivot = matrices[18].Transform(500, 350);
        Assert.Equal((500, 350), (Math.Round(skewPivot.X, 6), Math.Round(skewPivot.Y, 6)));

        var composite = Assert.IsType<ColrCompositePaint>(colr.GetPaint(ColorTableBuilder.MultiplyGlyph, out _));
        Assert.Equal(23, composite.Mode);
        var reuse = Assert.IsType<ColrTransformPaint>(colr.GetPaint(ColorTableBuilder.ReuseGlyph, out _));
        Assert.Equal(28, Assert.IsType<ColrLayersPaint>(reuse.Paint).Layers.Length);
        Assert.True(colr.TryGetClipBox(ColorTableBuilder.ReuseGlyph, out PdfRectangle box));
        Assert.Equal(new PdfRectangle(-100, -200, 1100, 900), box);
        Assert.True(colr.TryGetClipBox(ColorTableBuilder.XorGlyph, out box));
        Assert.Equal(new PdfRectangle(0, 0, 1000, 700), box);
        Assert.False(colr.TryGetClipBox(ColorTableBuilder.Version0Glyph, out _));
        Assert.Empty(context.Diagnostics);
    }

    [Fact]
    public void A_version_0_base_glyph_is_layers_of_outlines_in_palette_colors_and_the_text_color()
    {
        ColrTable colr = ColrTable.Read(ColorTableBuilder.ColrV0(), new FontProgramContext())!;
        Assert.True(colr.HasColor(ColorTableBuilder.Version0Glyph));
        Assert.False(colr.HasColor(1));
        Assert.Null(colr.GetPaint(1, out string? problem));
        Assert.Null(problem);
        var layers = Assert.IsType<ColrLayersPaint>(colr.GetPaint(ColorTableBuilder.Version0Glyph, out _));
        Assert.Equal([new ColrGlyphPaint(1, new ColrSolidPaint(0, 1)), new ColrGlyphPaint(2, new ColrSolidPaint(ColrTable.Foreground, 1))], layers.Layers);
    }

    [Fact]
    public void A_paint_that_reaches_itself_or_nests_too_deep_is_a_malformed_glyph()
    {
        // A PaintTranslate whose child offset is 0: itself.
        byte[] loop = Colr((14, 0, 0, 0, 0, 0, 0, 0));
        Assert.Null(ColrTable.Read(loop, new FontProgramContext())!.GetPaint(5, out string? problem));
        Assert.Contains("reaches itself", problem, StringComparison.Ordinal);

        // PaintColrGlyph naming its own glyph.
        byte[] self = Colr((11, 0, 5));
        Assert.Null(ColrTable.Read(self, new FontProgramContext())!.GetPaint(5, out problem));
        Assert.Contains("PaintColrGlyph", problem, StringComparison.Ordinal);

        // 70 translations in a chain, each child just after its parent.
        byte[] deep = Colr([.. Enumerable.Range(0, 70).SelectMany(_ => (byte[])[14, 0, 0, 8, 0, 0, 0, 0]), 2, 0, 0, 0x40, 0]);
        Assert.Null(ColrTable.Read(deep, new FontProgramContext())!.GetPaint(5, out problem));
        Assert.Contains("deeper", problem, StringComparison.Ordinal);

        byte[] unknown = Colr((99, 0));
        Assert.Null(ColrTable.Read(unknown, new FontProgramContext())!.GetPaint(5, out problem));
        Assert.Contains("format 99", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_header_past_the_end_drops_the_table_with_a_warning()
    {
        var context = new FontProgramContext();
        Assert.Null(ColrTable.Read(ColorTableBuilder.ColrV1().AsMemory(0, 20), context));
        Assert.Null(ColrTable.Read((byte[])[0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], context));
        Assert.Null(CpalTable.Read((byte[])[0, 0, 0, 4, 0, 1, 0, 2, 0, 0, 0, 14, 0, 0], context));
        Assert.Null(SbixTable.Read((byte[])[0, 1, 0, 1, 0, 0, 0, 0], 4, context));
        Assert.Null(CbdtTable.Read((byte[])[0, 2, 0, 0, 0, 0, 0, 1], ReadOnlyMemory<byte>.Empty, context));
        Diagnostic diagnostic = Assert.Single(context.Diagnostics);
        Assert.Equal(FontDiagnostics.ColorGlyphTableInvalid, diagnostic.Kind);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Throws<DiagnosticException>(() => ColrTable.Read(ColorTableBuilder.ColrV1().AsMemory(0, 20), new FontProgramContext { ReadingMode = PdfReadingMode.Strict }));
    }

    [Fact]
    public void Cpal_colors_are_read_from_blue_green_red_alpha_records()
    {
        CpalTable cpal = CpalTable.Read(ColorTableBuilder.Cpal([0xFF000080, 0x00FF00FF], [0x0000FFFF, 0x10203040]), new FontProgramContext())!;
        Assert.Equal((2, 2), (cpal.PaletteCount, cpal.EntryCount));
        Assert.True(cpal.TryGetColor(0, 0, out ColorRecord color));
        Assert.Equal(new ColorRecord(255, 0, 0, 0x80), color);
        Assert.True(cpal.TryGetColor(1, 1, out color));
        Assert.Equal(new ColorRecord(0x10, 0x20, 0x30, 0x40), color);
        Assert.False(cpal.TryGetColor(2, 0, out _));
        Assert.False(cpal.TryGetColor(0, 2, out _));
    }

    [Fact]
    public void Sbix_strikes_give_png_images_and_follow_dupe_glyphs()
    {
        SbixTable sbix = SbixTable.Read(ColorTableBuilder.Sbix(ColorTableBuilder.GlyphCount), ColorTableBuilder.GlyphCount, new FontProgramContext())!;
        Assert.Equal([20, 109], sbix.StrikeSizes.ToArray());
        Assert.True(sbix.TryGetBitmap(4, 1, out ColorBitmap bitmap));
        Assert.Equal((ColorBitmapFormat.Png, 109, 0d, -21d, 109, 109), (bitmap.Format, bitmap.PixelsPerEm, bitmap.Left, bitmap.Bottom, bitmap.Width, bitmap.Height));
        Assert.True(sbix.TryGetBitmap(5, 0, out ColorBitmap dupe));
        Assert.True(sbix.TryGetBitmap(4, 0, out ColorBitmap original));
        Assert.True(dupe.Data.Span.SequenceEqual(original.Data.Span));
        Assert.False(sbix.HasColor(6));
        Assert.False(sbix.HasColor(7));
        Assert.True(sbix.HasColor(5));
        Assert.False(sbix.TryGetBitmap(4, 2, out _));
        Assert.False(sbix.TryGetBitmap(ColorTableBuilder.GlyphCount, 0, out _));
    }

    [Fact]
    public void Every_cblc_index_format_locates_its_cbdt_image()
    {
        (byte[] cblc, byte[] cbdt) = ColorTableBuilder.Cbdt(40);
        CbdtTable table = CbdtTable.Read(cblc, cbdt, new FontProgramContext())!;
        Assert.Equal([40], table.StrikeSizes.ToArray());
        foreach (int glyph in (ReadOnlySpan<int>)[4, 5, 6, 7, 8, 9])
        {
            Assert.True(table.TryGetBitmap(glyph, 0, out ColorBitmap bitmap), $"glyph {glyph}");
            Assert.Equal((40, 0d, -8d, 40, 40), (bitmap.PixelsPerEm, bitmap.Left, bitmap.Bottom, bitmap.Width, bitmap.Height));
        }

        Assert.False(table.HasColor(3));
        Assert.False(table.HasColor(10));
        Assert.False(table.TryGetBitmap(4, 1, out _));
    }

    [Fact]
    public void A_png_size_comes_from_its_ihdr_chunk()
    {
        Assert.Equal((7, 3), ColorBitmap.PngSize(ColorTableBuilder.Png(7, 3, 0xFFFFFFFF)));
        Assert.Equal((0, 0), ColorBitmap.PngSize("not a png file at all, really"u8));
    }

    private static void AssertMatrix(Matrix expected, Matrix actual)
    {
        double[] e = [expected.A, expected.B, expected.C, expected.D, expected.E, expected.F];
        double[] a = [actual.A, actual.B, actual.C, actual.D, actual.E, actual.F];
        for (int index = 0; index < 6; index++)
        {
            Assert.Equal(e[index], a[index], 0.05);
        }
    }

    /// <summary>A COLR version 1 table whose only base glyph, 5, has the paint <paramref name="paint"/> (offsets relative to its start).</summary>
    private static byte[] Colr(params byte[] paint) =>
        [0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 34, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 5, 0, 0, 0, 10, .. paint];

    private static byte[] Colr((byte, byte, byte, byte, byte, byte, byte, byte) paint) =>
        Colr(paint.Item1, paint.Item2, paint.Item3, paint.Item4, paint.Item5, paint.Item6, paint.Item7, paint.Item8);

    private static byte[] Colr((byte, byte, byte) paint) => Colr(paint.Item1, paint.Item2, paint.Item3);

    private static byte[] Colr((byte, byte) paint) => Colr(paint.Item1, paint.Item2);
}
