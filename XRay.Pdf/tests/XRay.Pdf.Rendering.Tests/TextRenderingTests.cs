using System.Text;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Text through glyph outlines in the software rasterizer (ISO 32000-2 §9.2.4, §9.3.6, §9.4.4): each glyph's outline is filled,
/// stroked, both or neither as the text rendering mode says, at the place the text matrix gives it, inside the clip.
/// </summary>
public sealed class TextRenderingTests
{
    private static readonly Rgba White = new(255, 255, 255, 255);
    private static readonly Rgba Black = new(0, 0, 0, 255);
    private static readonly Rgba Blue = new(51, 102, 204, 255);
    private static readonly Rgba Red = new(204, 26, 26, 255);

    [Fact]
    public void An_embedded_glyph_is_filled_where_its_outline_lies_and_nowhere_else()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("text-truetype-embedded.pdf"));
        using var rasterizer = new SoftwareRasterizer();

        using Bitmap bitmap = rasterizer.Render(document.Pages[0]);

        // H at 24 pt from (72, 700): its left stem spans x 74.4-79.2, its crossbar y 707.2-709.6 (device rows 82.4-84.8); between
        // the stems above and below the crossbar is empty.
        Assert.Equal(Black, bitmap.At(76, 84));
        Assert.Equal(Black, bitmap.At(81, 83));
        Assert.Equal(White, bitmap.At(81, 78));
        Assert.Equal(White, bitmap.At(81, 89));
        Assert.Equal(White, bitmap.At(76, 70));
    }

    [Fact]
    public void Each_text_rendering_mode_fills_strokes_both_or_neither()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("text-render-modes.pdf"));
        using var rasterizer = new SoftwareRasterizer();

        using Bitmap bitmap = rasterizer.Render(document.Pages[0]);

        // The H's left stem spans x 44.8-54.4 at 48 pt; the 4-unit stroke covers 2 units either side of its edges.
        Assert.Equal(Blue, bitmap.At(49, 53));
        Assert.Equal(White, bitmap.At(49, 113));
        Assert.Equal(Red, bitmap.At(44, 113));
        Assert.Equal(Blue, bitmap.At(49, 173));
        Assert.Equal(Red, bitmap.At(44, 173));

        // Mode 3 paints nothing but advances: the I shown after the invisible HI starts at x 97.6 and paints its stem at 102.4-112.
        Assert.Equal(White, bitmap.At(49, 233));
        Assert.Equal(Blue, bitmap.At(107, 233));
    }

    [Fact]
    public void Text_in_a_tiling_pattern_is_tiled_from_the_pattern_origin_inside_its_outlines_only()
    {
        // §8.7.3.1 NOTE 1: Tj uses the pattern to tile the area it paints. The I at 100 pt covers x 110 to 130, y 600 to 670; a 4 x 4
        // cell with a blue 2 x 2 square in its lower left corner, tiled from the page origin, is blue where x mod 4 and y mod 4 are
        // both under 2. Device row 191 is user y 600 to 601.
        using PdfDocument document = PdfDocument.Open(TrueTypeTextSamples.Page(
            "/Pattern cs /P0 scn BT /F1 100 Tf 100 600 Td (I) Tj ET",
            "/Pattern << /P0 8 0 R >>",
            ContentSamples.Stream("0 0 1 rg 0 0 2 2 re f", "/PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 4 4] /XStep 4 /YStep 4 /Resources << >>")));
        using var rasterizer = new SoftwareRasterizer();

        using Bitmap bitmap = rasterizer.Render(document.Pages[0]);

        var blue = new Rgba(0, 0, 255, 255);
        Assert.Equal(blue, bitmap.At(112, 191));
        Assert.Equal(blue, bitmap.At(129, 190));
        Assert.Equal(White, bitmap.At(114, 191));
        Assert.Equal(White, bitmap.At(112, 189));
        Assert.Equal(blue, bitmap.At(112, 187));
        Assert.Equal(White, bitmap.At(108, 191));
        Assert.Equal(White, bitmap.At(132, 191));
        Assert.Equal(White, bitmap.At(112, 195));
        Assert.Equal(White, bitmap.At(112, 119));
    }

    [Fact]
    public void Text_stroked_in_a_shading_pattern_over_a_plain_fill_paints_both_with_the_line_width_of_user_space()
    {
        // §9.3.6 mode 2 and §8.7.4.1: a black fill, then a 4-unit stroke in a shading from red at x = 100 to green at x = 140. The I
        // covers x 110 to 130, y 600 to 670, so the stroke covers x 108 to 112 and 128 to 132.
        using PdfDocument document = PdfDocument.Open(TrueTypeTextSamples.Page(
            "0 g /Pattern CS /P0 SCN 4 w BT /F1 100 Tf 2 Tr 100 600 Td (I) Tj ET",
            "/Pattern << /P0 << /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [100 0 140 0] "
            + "/Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 1 0] /N 1 >> >> >> >>"));
        using var rasterizer = new SoftwareRasterizer();

        using Bitmap bitmap = rasterizer.Render(document.Pages[0]);

        Assert.Equal(Black, bitmap.At(120, 150));
        Assert.Equal(White, bitmap.At(106, 150));
        Assert.Equal(White, bitmap.At(133, 150));
        foreach (int x in new[] { 109, 111, 129, 131 })
        {
            double t = (x + 0.5 - 100) / 40;
            Rgba pixel = bitmap.At(x, 150);
            Assert.InRange(pixel.R, (255 * (1 - t)) - 3, (255 * (1 - t)) + 3);
            Assert.InRange(pixel.G, (255 * t) - 3, (255 * t) + 3);
            Assert.Equal(0, pixel.B);
        }
    }

    [Fact]
    public void Glyphs_are_cut_by_the_clipping_path()
    {
        // Four A glyphs at 50 pt, 30 points apart, behind a clip that ends at x = 100: the first two paint, the last two do not.
        byte[] content = Encoding.ASCII.GetBytes("0 0 100 792 re W n BT /F1 50 Tf 50 400 Td (AAAA) Tj ET");
        using PdfDocument document = PdfDocument.Open(TextSamples.Page(content));
        using var rasterizer = new SoftwareRasterizer();

        using Bitmap bitmap = rasterizer.Render(document.Pages[0]);

        Assert.Equal(Black, bitmap.At(54, 389));
        Assert.Equal(Black, bitmap.At(84, 389));
        Assert.Equal(White, bitmap.At(114, 389));
        Assert.Equal(White, bitmap.At(144, 389));
    }

    [Fact]
    public void Forcing_outlines_is_off_by_default_and_changes_nothing_in_the_software_rasterizer_which_always_draws_them()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("text-render-modes.pdf"));
        using var rasterizer = new SoftwareRasterizer();
        var options = new RenderOptions();
        Assert.False(options.ForceOutlines);

        using Bitmap native = rasterizer.Render(document.Pages[0], options);
        using Bitmap outlines = rasterizer.Render(document.Pages[0], options.WithForceOutlines(true));

        Assert.True(options.ForceOutlines);
        Assert.True(native.Pixels.SequenceEqual(outlines.Pixels));
    }
}
