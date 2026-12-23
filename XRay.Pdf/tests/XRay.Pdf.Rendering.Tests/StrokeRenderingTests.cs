using System.Text;
using XRay.Pdf.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Strokes rendered end to end (ISO 32000-2 §8.5.3.2 with the line parameters of §8.4.3 and stroke adjustment of §10.7.5), observed
/// as pixels. Each content stream starts with <c>1 0 0 -1 0 792 cm</c>, so user coordinates are the bitmap's pixel coordinates at
/// 72 DPI; expected pixels come from the geometry the clauses define, worked out in the comments.
/// </summary>
public sealed class StrokeRenderingTests
{
    private static readonly Rgba White = new(255, 255, 255, 255);
    private static readonly Rgba Black = new(0, 0, 0, 255);

    /// <summary>The circles <see cref="A_huge_pen_on_a_huge_curve_adds_no_more_edges_than_the_page_has"/> strokes.</summary>
    private const int HugeCircles = 300;

    /// <summary>The glyphs <see cref="StrokedGlyphEdges"/> draws.</summary>
    private const int StrokedGlyphs = 6000;

    [Fact]
    public void A_butt_capped_line_covers_exactly_the_rectangle_along_it()
    {
        using Bitmap bitmap = Render("10 w 100 50 m 200 50 l S");

        // Rows 45..54, columns 100..199 (§8.4.3.3 style 0: squared off at the endpoints).
        Assert.Equal(Black, bitmap.At(100, 45));
        Assert.Equal(Black, bitmap.At(199, 54));
        Assert.Equal(White, bitmap.At(99, 50));
        Assert.Equal(White, bitmap.At(200, 50));
        Assert.Equal(White, bitmap.At(150, 44));
        Assert.Equal(White, bitmap.At(150, 55));
    }

    [Fact]
    public void A_projecting_square_cap_extends_the_line_by_half_its_width()
    {
        using Bitmap bitmap = Render("2 J 10 w 100 50 m 200 50 l S");

        Assert.Equal(Black, bitmap.At(95, 45));
        Assert.Equal(Black, bitmap.At(204, 54));
        Assert.Equal(White, bitmap.At(94, 50));
        Assert.Equal(White, bitmap.At(205, 50));
    }

    [Fact]
    public void A_round_cap_is_a_half_disc_around_the_endpoint()
    {
        using Bitmap bitmap = Render("1 J 10 w 100 50 m 200 50 l S");

        // Pixel (96, 50) reaches at most 4.1 from (100, 50): inside the radius 5, like (203, 50) around (200, 50); pixel (95, 45)
        // comes no nearer than 5.7: outside.
        Assert.Equal(Black, bitmap.At(96, 50));
        Assert.Equal(Black, bitmap.At(203, 50));
        Assert.Equal(White, bitmap.At(95, 45));
        Assert.Equal(White, bitmap.At(205, 45));
    }

    [Theory]
    [InlineData(0, true, true)]
    [InlineData(1, false, true)]
    [InlineData(2, false, false)]
    public void Joins_are_mitered_rounded_or_bevelled(int join, bool tipPainted, bool roundPartPainted)
    {
        // Right, then down, 20 wide, around the corner (200, 100): the outer corner is (210, 90). Pixel (208, 92) lies beyond the
        // bevel line x - y = 110 and 11.3 from the corner (outside a round join); pixel (206, 94) is 8.5 from the corner (inside a
        // round join) and still beyond the bevel line.
        using Bitmap bitmap = Render($"{join} j 20 w 100 100 m 200 100 l 200 200 l S");

        Assert.Equal(tipPainted ? Black : White, bitmap.At(208, 92));
        Assert.Equal(roundPartPainted ? Black : White, bitmap.At(206, 94));
        Assert.Equal(Black, bitmap.At(200, 100));
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(3.5, false)]
    public void A_miter_longer_than_the_miter_limit_becomes_a_bevel(double limit, bool mitered)
    {
        // A 30 degree corner at (300, 100) between segments from (100, 100 - 200 tan 15°) and (100, 100 + 200 tan 15°): the miter
        // ratio is 1 / sin 15° = 3.86 (§8.4.3.5), so a limit of 4 keeps the miter and 3.5 cuts it. The miter tip lies 3.86 × 5 =
        // 19.3 beyond the corner on the axis; pixel (310, 99) is 10.5 beyond it, past a bevel (1.3 beyond).
        using Bitmap bitmap = Render($"{limit} M 10 w 100 46.41 m 300 100 l 100 153.59 l S");

        Assert.Equal(mitered ? Black : White, bitmap.At(310, 99));
        Assert.Equal(Black, bitmap.At(299, 99));
    }

    [Fact]
    public void Dashes_start_at_the_phase_and_cycle_through_the_array()
    {
        // [20 10] 5: 15 on (100..115), 10 off, 20 on (125..145), 10 off, 20 on (155..175), 10 off, 15 on (185..200).
        using Bitmap bitmap = Render("[20 10] 5 d 10 w 100 50 m 200 50 l S");

        Assert.Equal(Black, bitmap.At(100, 50));
        Assert.Equal(Black, bitmap.At(114, 50));
        Assert.Equal(White, bitmap.At(115, 50));
        Assert.Equal(White, bitmap.At(124, 50));
        Assert.Equal(Black, bitmap.At(125, 50));
        Assert.Equal(Black, bitmap.At(144, 50));
        Assert.Equal(White, bitmap.At(150, 50));
        Assert.Equal(Black, bitmap.At(160, 50));
        Assert.Equal(White, bitmap.At(180, 50));
        Assert.Equal(Black, bitmap.At(199, 50));
    }

    [Fact]
    public void Each_subpath_restarts_the_dash_pattern()
    {
        // Both subpaths start with a 10 on dash under [10 10] 0.
        using Bitmap bitmap = Render("[10 10] 0 d 10 w 100 50 m 135 50 l 100 80 m 135 80 l S");

        Assert.Equal(Black, bitmap.At(105, 50));
        Assert.Equal(White, bitmap.At(115, 50));
        Assert.Equal(Black, bitmap.At(125, 50));
        Assert.Equal(Black, bitmap.At(105, 80));
        Assert.Equal(White, bitmap.At(115, 80));
    }

    [Fact]
    public void Zero_length_dashes_get_caps_oriented_along_the_path()
    {
        // [0 20] with projecting square caps: 10 x 10 squares centred every 20 units along the line; with round caps, discs; with
        // butt caps, nothing (§8.5.3.2: zero-length dashes always paint their caps).
        using Bitmap square = Render("2 J [0 20] 0 d 10 w 100 50 m 200 50 l S");
        using Bitmap round = Render("1 J [0 20] 0 d 10 w 100 50 m 200 50 l S");
        using Bitmap butt = Render("0 J [0 20] 0 d 10 w 100 50 m 200 50 l S");

        Assert.Equal(Black, square.At(124, 54));
        Assert.Equal(White, square.At(130, 50));
        Assert.Equal(Black, round.At(120, 50));
        Assert.Equal(White, round.At(124, 54));
        Assert.True(IsBlank(butt));
    }

    [Theory]
    [InlineData("100 100 m 100 100 l")]
    [InlineData("100 100 m h")]
    [InlineData("100 100 m 100 100 100 100 100 100 c")]
    public void A_degenerate_subpath_paints_a_dot_only_with_round_caps(string subpath)
    {
        using Bitmap round = Render($"1 J 20 w {subpath} S");
        using Bitmap butt = Render($"0 J 20 w {subpath} S");
        using Bitmap square = Render($"2 J 20 w {subpath} S");

        Assert.Equal(Black, round.At(100, 100));
        Assert.Equal(Black, round.At(106, 106));
        Assert.Equal(White, round.At(108, 108));
        Assert.True(IsBlank(butt));
        Assert.True(IsBlank(square));
    }

    [Fact]
    public void A_lone_trailing_moveto_paints_nothing()
    {
        using Bitmap bitmap = Render("1 J 20 w 100 100 m 200 100 l 300 300 m S 400 400 m S");

        Assert.Equal(Black, bitmap.At(150, 100));
        Assert.Equal(White, bitmap.At(300, 300));
        Assert.Equal(White, bitmap.At(400, 400));
    }

    [Fact]
    public void A_closed_subpath_is_joined_where_it_closes_and_an_explicit_line_back_is_capped()
    {
        // re closes with h: a miter at (100, 100) paints its outer corner (95, 95). The same square drawn back to its start with l
        // has butt caps there instead (§8.5.3.2: a messy corner).
        using Bitmap closed = Render("10 w 100 100 100 100 re S");
        using Bitmap open = Render("10 w 100 100 m 200 100 l 200 200 l 100 200 l 100 100 l S");

        Assert.Equal(Black, closed.At(96, 96));
        Assert.Equal(White, open.At(96, 96));
        Assert.Equal(Black, open.At(96, 101));
        Assert.Equal(Black, open.At(196, 96));
    }

    [Fact]
    public void Dashes_of_a_closed_subpath_join_across_its_start_when_it_starts_and_ends_on()
    {
        // Perimeter 400, [30 10] 5: the last dash runs from 395 to 400 and continues as the first (0..25), so the corner (100, 100)
        // is a miter join of one dash rather than two butt caps; 25..35 is a gap.
        using Bitmap bitmap = Render("[30 10] 5 d 10 w 100 100 100 100 re S");

        Assert.Equal(Black, bitmap.At(96, 96));
        Assert.Equal(Black, bitmap.At(120, 100));
        Assert.Equal(White, bitmap.At(130, 100));
    }

    [Fact]
    public void A_zero_width_line_is_one_device_pixel_wide()
    {
        // §8.4.3.2: the thinnest line the device can render. The horizontal one falls on row 100, the vertical one on column 300.
        using Bitmap bitmap = Render("0 w 100 100.3 m 200 100.3 l S 300.6 150 m 300.6 250 l S");

        Assert.Equal(Black, bitmap.At(150, 100));
        Assert.Equal(White, bitmap.At(150, 99));
        Assert.Equal(White, bitmap.At(150, 101));
        Assert.Equal(Black, bitmap.At(300, 200));
        Assert.Equal(White, bitmap.At(299, 200));
        Assert.Equal(White, bitmap.At(301, 200));
    }

    [Fact]
    public void Stroke_adjustment_makes_a_one_unit_rule_on_a_pixel_boundary_one_crisp_pixel_row()
    {
        // A 1 wide rule centred on y = 100 covers half of rows 99 and 100; with SA true it is moved to cover one row whole (§10.7.5).
        using Bitmap plain = Render("1 w 100 100 m 200 100 l S");
        using Bitmap adjusted = Render("/SA gs 1 w 100 100 m 200 100 l S", "/ExtGState << /SA << /SA true >> >>");

        Assert.Equal(new Rgba(127, 127, 127, 255), plain.At(150, 99));
        Assert.Equal(new Rgba(127, 127, 127, 255), plain.At(150, 100));
        int[] rows = [.. Enumerable.Range(95, 10).Where(y => adjusted.At(150, y) != White)];
        Assert.Single(rows);
        Assert.Equal(Black, adjusted.At(150, rows[0]));
    }

    [Fact]
    public void Stroke_adjustment_rounds_the_width_to_whole_pixels()
    {
        // 2.4 wide becomes 2 pixels, 2.6 wide becomes 3: no more than half a pixel off (§10.7.5).
        using Bitmap narrow = Render("/SA gs 2.4 w 100 100.2 m 200 100.2 l S", "/ExtGState << /SA << /SA true >> >>");
        using Bitmap wide = Render("/SA gs 2.6 w 100 100.2 m 200 100.2 l S", "/ExtGState << /SA << /SA true >> >>");

        Assert.Equal(2, Enumerable.Range(90, 20).Count(y => narrow.At(150, y) == Black));
        Assert.Equal(0, Enumerable.Range(90, 20).Count(y => narrow.At(150, y) != Black && narrow.At(150, y) != White));
        Assert.Equal(3, Enumerable.Range(90, 20).Count(y => wide.At(150, y) == Black));
    }

    [Fact]
    public void A_non_uniform_transform_strokes_with_an_elliptical_pen()
    {
        // Under 4 0 0 1 the 2 wide pen is 8 pixels across horizontally and 2 vertically: the horizontal segment (y = 100) is 2 rows
        // thick, the vertical one (x = 50 × 4 = 200) 8 columns thick (§8.4.3.2).
        using Bitmap bitmap = Render("q 4 0 0 1 0 0 cm 2 w 25 100 m 50 100 l 50 200 l S Q");

        Assert.Equal(Black, bitmap.At(150, 99));
        Assert.Equal(Black, bitmap.At(150, 100));
        Assert.Equal(White, bitmap.At(150, 98));
        Assert.Equal(White, bitmap.At(150, 101));
        Assert.Equal(Black, bitmap.At(196, 150));
        Assert.Equal(Black, bitmap.At(203, 150));
        Assert.Equal(White, bitmap.At(195, 150));
        Assert.Equal(White, bitmap.At(204, 150));
    }

    [Fact]
    public void Overlapping_parts_of_one_stroke_paint_once_and_curves_are_stroked_smoothly()
    {
        // A self-crossing figure eight and a wide arc: no hole where the stroke overlaps itself, and the outline of the arc follows
        // the curve (a pixel on its centre line, between flattening vertices, is covered).
        using Bitmap bitmap = Render("0 0 1 RG 16 w 100 100 m 200 200 l 200 100 l 100 200 l h S 300 300 m 300 400 400 400 400 300 c S");

        Assert.Equal(new Rgba(0, 0, 255, 255), bitmap.At(150, 150));
        Assert.Equal(new Rgba(0, 0, 255, 255), bitmap.At(350, 375));
        Assert.Equal(White, bitmap.At(350, 350));
    }

    [Theory]
    [InlineData("2 w 100 50.5 m 200 50.5 l 150 50.5 m 250 50.5 l S", false, 175, 49, 120, 49)]
    [InlineData("2 w 100 50.5 m 200 50.5 l 150 50.5 m 250 50.5 l S", false, 175, 51, 120, 51)]
    [InlineData("3 w 50.75 100 m 50.75 200 l 50.75 150 m 50.75 250 l S", false, 49, 175, 49, 120)]
    [InlineData("3 w 50.75 100 m 50.75 200 l 50.75 150 m 50.75 250 l S", false, 52, 175, 52, 120)]
    [InlineData("2 J 2 w 100 50.5 m 200 50.5 l S", true, 103, 49, 101, 49)]
    [InlineData("2 J 2 w 50.25 100 m 50.25 200 l S", true, 49, 103, 49, 101)]
    public void Overlapping_pieces_of_one_stroke_do_not_darken_its_anti_aliased_edges(string content, bool dashed, int x, int y, int referenceX, int referenceY)
    {
        // A stroke paints one shape (ISO 32000-2 §8.5.3.1): where two pieces overlap (two subpaths along the same line, or the square
        // caps of neighbouring dashes 3 on, 1 off), an edge pixel half covered by both is still half covered, as it is where only one
        // piece reaches.
        content = (dashed ? "[3 1] 0 d " : string.Empty) + content;
        using Bitmap bitmap = Render(content);

        Rgba overlap = bitmap.At(x, y);
        Rgba reference = bitmap.At(referenceX, referenceY);
        Assert.NotEqual(White, reference);
        Assert.NotEqual(Black, reference);
        Assert.InRange(overlap.R, reference.R - 1, reference.R + 1);
    }

    [Theory]
    [InlineData("1000000000 w 1 J 1 j 0 0 m 1 1 l 2 0 l S", true)]
    [InlineData("[0.0001 0.0001] 0 d 2 w 0 300 m 100000 300 l S", true)]
    [InlineData("1 j 1 J 5 w 0 0 m 1000000000000000000000000000000 1 l -1000000000000000000000000000000 2 l S", true)]
    [InlineData("0 w 100000000000000000000 0 0 100000000000000000000 0 0 cm 0 0 m 1 1 l S", true)]
    [InlineData("10 w 0 0 0 0 0 0 cm 0 0 m 100 100 l S", false)]
    public void Extreme_widths_dash_patterns_coordinates_and_transforms_render_without_failing(string content, bool paints)
    {
        // A stroke dispenses at most 2^20 dashes, then draws the rest solid; coordinates and widths are bounded before scan conversion.
        using Bitmap bitmap = Render(content);

        Assert.Equal(paints, !IsBlank(bitmap));
    }

    [Theory]
    [InlineData("stroke-heavy", 72, "701DF8B1AE1A93277D319C74F14C8422015AD67E76321B6B23BDE9126E691E3B")]
    [InlineData("stroke-heavy", 300, "24EB249FB0359C6542E4AFE1BC5B0D0C9A08AD7B07F4C69534F4025D77292088")]
    [InlineData("coincident", 72, "4EB5E5F9F9B9321105ADC696E920A480315B5C018A8D95B5980DBCE4407DB229")]
    [InlineData("coincident", 300, "9482C29482CE238B0AABEC891320FB5B609CDB6FBB6CAC160305180935B20813")]
    public void Strokes_paint_the_same_pixels_however_their_pieces_are_sorted(string page, int dpi, string sha256)
    {
        // Issue 335 upstream: large strokes sort their edge pieces by radix, not by comparison, and resolve pieces that cross a sample line at
        // one position in every order before trusting it. The pixels are those the comparison sort gave (recorded before the change):
        // a stroke-heavy page of every cap, join, dash and stroke adjustment, and strokes whose pieces meet at the same positions
        // (butt caps ending at one x, overlapping vertical lines, overlapping round and square dashes).
        const string coincident = "1 0 0 -1 0 792 cm "
            + "3 w 100.3 50.4 m 300.3 50.4 l 100.3 51.1 m 250.3 51.1 l 100.3 52.3 m 200.3 52.3 l 20 20 m 400 300 l S "
            + "2 J 2.5 w 300.6 100 m 300.6 400 l 301.2 150 m 301.2 350 l 299.9 200 m 299.9 380 l S "
            + "[0 1.5] 0 d 1 J 3 w 20 400 m 500 420 l S [2 1] 0.5 d 2 J 2 w 30 500 m 530 520 l 30 501 m 530 521 l S";
        byte[] pdf = page == "stroke-heavy"
            ? ContentSamples.OnePage(ContentSamples.StrokeHeavy(64 * 1024), ContentSamples.StrokeHeavyResources)
            : ContentSamples.OnePage(Encoding.ASCII.GetBytes(coincident));
        using PdfDocument document = PdfDocument.Open(pdf);
        using var rasterizer = new SoftwareRasterizer();

        using Bitmap bitmap = rasterizer.Render(document.Pages[0], new RenderOptions().WithDpi(dpi));

        Assert.Equal(sha256, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bitmap.Pixels)));
    }

    [Fact]
    public void A_curve_far_larger_than_the_page_strokes_where_it_passes()
    {
        // A circle of radius 10^6 around (1000300, 400): its leftmost point is (300, 400), where it runs vertically (over 100 pixels
        // it bends by 100^2 / 2·10^6 = 0.005 pixels). The stroker halves its curves until the pieces near the page are small and
        // draws the rest as chords; the band 20 wide is where it would be anyway.
        using Bitmap bitmap = Render("20 w " + HugeCircle(1e6, 300, 400) + " S");

        Assert.Equal(Black, bitmap.At(291, 400));
        Assert.Equal(Black, bitmap.At(308, 330));
        Assert.Equal(Black, bitmap.At(300, 470));
        Assert.Equal(White, bitmap.At(288, 400));
        Assert.Equal(White, bitmap.At(312, 400));
        Assert.Equal(White, bitmap.At(500, 400));
    }

    [Fact]
    public void A_huge_pen_on_a_huge_curve_adds_no_more_edges_than_the_page_has()
    {
        // Issue 620 upstream (fuzz run on 1.1.0-rc.1, rasterize and rasterize-page timeouts): a pen 10^12 wide joins the thousand
        // flattened pieces of each curve with arcs of a thousand segments, eight million edges per circle, all but none of them far
        // off the page, about 20 seconds for the input. The band covers the page, so each circle is drawn as the page.
        var content = new StringBuilder("1 0 0 -1 0 792 cm 1 j 1000000000000 w ");
        for (int i = 0; i < HugeCircles; i++)
        {
            content.Append(HugeCircle(1e6, 300, 400)).Append(" S ");
        }

        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.ASCII.GetBytes(content.ToString())));
        using var rasterizer = new SoftwareRasterizer();
        using Bitmap bitmap = rasterizer.Render(document.Pages[0]);

        Assert.Equal(Black, bitmap.At(0, 0));
        Assert.Equal(Black, bitmap.At(300, 400));
        Assert.Equal(Black, bitmap.At(bitmap.Width - 1, bitmap.Height - 1));

        // The cost is counted, not timed: a clock on a runner busy with the parallel test collections says little about the
        // stroker. A circle costs the four edges of the page; with neither shortcut (CoverStrokedAreas, CullStrokeRuns)
        // it costs twenty thousand.
        Assert.InRange(rasterizer.EdgesScanned, 1, 4L * HugeCircles);
    }

    [Fact]
    public void Thousands_of_glyphs_stroked_with_a_pen_wider_than_the_bitmap_each_add_only_the_edges_of_the_bitmap()
    {
        // Issue 620 upstream (second fuzz run on 1.1.0-rc.1, rasterize timeout): text rendering mode 6 (fill, stroke, clip) with a pen 4050
        // units wide under a CTM that scales by 2500, so each glyph's stroke is millions of pixels wide and covers the 48-pixel bitmap.
        // Every glyph's outline still put hundreds of edges through the bitmap (the inner offsets of its flattened curves, turning
        // through each vertex), about a millisecond per glyph, eleven seconds for the input. A stroke that covers the whole bitmap is
        // now drawn as the bitmap.
        using var bitmap = new Bitmap(48, 48);
        long stroked = StrokedGlyphEdges(textRenderingMode: 6, bitmap);

        Assert.Equal(Black, bitmap.At(0, 0));
        Assert.Equal(Black, bitmap.At(47, 47));

        // The cost is counted, not timed: a clock on a runner busy with the parallel test collections says little about the
        // stroker, and this one failed there at 4.6 seconds against a bound of 4 for a paint that takes a tenth of one (issue
        // #839). Mode 4 (fill, clip) is the same text without its strokes, so the difference is what the strokes cost: the four
        // edges of the bitmap for each glyph, where the outline of each cost five hundred.
        using var unstrokedBitmap = new Bitmap(48, 48);
        long unstroked = StrokedGlyphEdges(textRenderingMode: 4, unstrokedBitmap);
        Assert.InRange(stroked - unstroked, 1, 4L * StrokedGlyphs);
    }

    [Theory]
    [InlineData("0 j 4000 w 300 400 m 310 400 l 310 410 l h S")]
    [InlineData("2 j 4000 w 300 400 m 400 400 l 300 400.5 l h S")]
    [InlineData("0 j 1 M 4000 w 300 400 m 400 400 l 300 420 l h S")]
    [InlineData("0 j 10 M 4000 w 300 400 m 400 400 l 300 420 l h S")]
    [InlineData("0 j 20 M 4000 w 300 400 m 400 400 l 300 420 l h S")]
    [InlineData("4000 w 300 400 m 310 410 l S")]
    [InlineData("1 J 4000 w 300 400 m 310 410 l S")]
    [InlineData("2 J 4000 w 300 400 m 310 410 l S")]
    [InlineData("1 J 900 w 300 400 m 310 410 l S")]
    [InlineData("1 J 1300 w 300 400 m 310 410 l S")]
    [InlineData("1 j 4000 w 300 400 m 300 300 400 300 400 400 c 400 500 300 500 300 400 c h S")]
    [InlineData("1 0 0 0.01 0 0 cm 1 J 4000 w 300 400 m 310 410 l S")]
    [InlineData("-1 0 0 1 612 0 cm 1 J 4000 w 300 400 m 310 410 l S")]
    [InlineData("[5 5] 0 d 1 J 4000 w 300 400 m 400 400 l S")]
    [InlineData("1 J 4000 w 300 400 m 310 410 l 1 1 m 2 2 l S 0 0 1 RG 5 w 100 100 m 200 200 l S")]
    [InlineData("1 0 0 -1 0 792 cm 2 J 1 j 3000 w 100 100 m 110 100 l 105 90 l h 500 500 m 520 510 l S")]
    public void A_stroke_that_covers_the_bitmap_paints_what_its_outline_paints(string content)
    {
        // A subpath whose stroke contains the whole bitmap is drawn as the bitmap (Stroker.CoversArea); where it does not (a butt
        // cap, a bevel at a sharp turn, a pen too thin across one axis) the outline is drawn as before. Either way, the pixels are
        // those of the outlined stroke.
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.ASCII.GetBytes(content)));
        DisplayList list = document.Pages[0].CreateDisplayList();
        using var rasterizer = new SoftwareRasterizer();
        using var bitmap = new Bitmap(96, 96);
        var device = new Matrix(0.15, 0, 0, -0.15, 0, 96);

        rasterizer.CoverStrokedAreas = false;
        rasterizer.Render(list, bitmap, device);
        byte[] outlined = bitmap.Pixels.ToArray();
        bitmap.Pixels.Clear();
        rasterizer.CoverStrokedAreas = true;
        rasterizer.Render(list, bitmap, device);

        Assert.True(outlined.AsSpan().SequenceEqual(bitmap.Pixels), "The covered stroke paints other pixels than its outline.");
    }

    [Fact]
    public void A_dashed_thinnest_line_a_speck_on_the_device_is_dashed_along_its_own_length()
    {
        // Issue 620 upstream (third fuzz run on 1.1.0-rc.1, rasterize-page timeout): a dashed line of width 0 under a CTM that shrinks it to a
        // speck. Stroke adjustment snapped its points half a pixel, tens of millions of user units here, and the dash pattern was
        // then measured along the snapped points: a million dashes per stroke. The pattern is measured along the path as drawn
        // (ISO 32000-2 §8.4.3.6), and the snapped points only place the outline (§10.7.5).
        var content = new StringBuilder("0 w [12 6] 0 d ");
        for (int i = 0; i < 100; i++)
        {
            content.Append(System.Globalization.CultureInfo.InvariantCulture, $"{100 + i} 100 m 200 {150 + i} l 150 300 l h S ");
        }

        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.ASCII.GetBytes(content.ToString())));
        DisplayList list = document.Pages[0].CreateDisplayList();
        using var rasterizer = new SoftwareRasterizer();
        using var bitmap = new Bitmap(48, 48);

        rasterizer.Render(list, bitmap, new Matrix(4e-8, 0, 0, -4e-8, 20.3, 20.6));

        // The specks land around device (20.3, 20.6) less a few millionths of a pixel, as a pixel-wide mark.
        Assert.NotEqual(0, bitmap.At(20, 20).A);
        Assert.Equal(0, bitmap.At(0, 0).A);
        Assert.Equal(0, bitmap.At(30, 30).A);

        // The cost is counted, not timed: a clock on a runner busy with the parallel test collections says little about
        // the stroker. Before the fix this took about 12 seconds here, a million dashes a stroke; after it, a few hundredths of a
        // second. Each triangle is under 500 units around, so the pattern (a period of 18) cuts it into at most 31 dashes, and a dash
        // costs a handful of edges: 13,163 in all here, against millions a stroke before.
        Assert.InRange(rasterizer.EdgesScanned, 1, 100L * 31 * 8);
    }

    [Fact]
    public void A_stroke_outlined_left_of_the_bitmap_keeps_at_most_one_piece_a_row_on_the_left_border()
    {
        // Issue 620 upstream (third fuzz run on 1.1.0-rc.1, rasterize timeouts): glyphs stroked under a CTM that stretches them a million
        // times put most of their outlines' edges left of the 48-pixel bitmap, where each became a vertical edge on its left border,
        // a piece in every row it spans: over a hundred thousand pieces in column 0, sorted and walked per pixel. Here 40,000 edges
        // left of a bitmap 4,000 rows tall, and 8,000 more apart from each other. Edges left of the bitmap that join end to start
        // now add up to one, and those still apart are summed per sample line.
        var content = new StringBuilder("1 0 0 -1 0 792 cm 1 j 3 w -40 0 m ");
        for (int i = 0; i < 20000; i++)
        {
            content.Append(i % 2 == 0 ? "-20 792 l " : "-40 0 l ");
        }

        content.Append("300 400 l S 0 J 1 w ");
        for (int i = 0; i < 4000; i++)
        {
            content.Append(System.Globalization.CultureInfo.InvariantCulture, $"-30 {i % 700} m -50 {(i % 700) + 90} l ");
        }

        content.Append("200 380 m 400 420 l S");
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.ASCII.GetBytes(content.ToString())));
        DisplayList list = document.Pages[0].CreateDisplayList();
        using var rasterizer = new SoftwareRasterizer();
        using var bitmap = new Bitmap(48, 4000);
        var device = new Matrix(0.0784, 0, 0, -5.05, 0, 4000);

        rasterizer.Render(list, bitmap, device);

        // Only the last piece of each stroke reaches the bitmap. The pixels are those the pieces in column 0 painted before the fix.
        Assert.Equal(0, bitmap.At(0, 0).A);
        Assert.Equal(0, bitmap.At(47, 3999).A);
        Assert.Equal(
            "6CD2E891AEF32EC5FE03E5DE3F0ACDB8C70B9AB0FD6F6DE2A6FE0EF2CA61456D",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bitmap.Pixels)));

        // The cost is counted, not timed: the edges reach the scan converter either way, so it is the pieces it keeps
        // for the sweep that are counted. Before the fix this took about 19 seconds here (with the chain and the border sums switched
        // off, 163,704,897 pieces); after it, about 50 milliseconds: the left border keeps one piece a row and the pieces that reach
        // the bitmap add a few hundred (4,324 here).
        Assert.InRange(rasterizer.PiecesScanned, 1, 2L * bitmap.Height);
    }

    [Theory]
    [InlineData("1 j 400000 w {0} S")]
    [InlineData("0 j 400000 w {0} S")]
    [InlineData("2 j 400000 w {0} S")]
    [InlineData("0 j 1 M 400000 w {0} S")]
    [InlineData("1 j 399000 w {0} S")]
    [InlineData("0 J 400000 w {1} S")]
    [InlineData("1 J 0 j 400000 w {1} S")]
    [InlineData("2 J 2 j 400000 w {1} S")]
    [InlineData("1 0 0 2 0 0 cm 1 j 399400 w {2} S")]
    [InlineData("0.8 0.3 -0.2 1.5 0 0 cm 0 j 400000 w {2} S")]
    public void A_wide_pen_strokes_a_curve_that_runs_past_the_bitmap_as_its_full_outline(string content)
    {
        // The outside edge of a ring two million units across, whose pen is wider than the bitmap, crosses the bitmap: the runs of
        // the flattened circle whose outline cannot reach the bitmap are stroked as their chords (Stroker.CullRuns, issue 620 upstream), and
        // the pixels are those of the full outline.
        const double center = 320 - 1199700;
        string circle = HugeCircle(1e6, center - 1e6, 320);
        string half = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{center - 1e6} 320 m {center - 1e6} {320 + 552284.7} {center - 552284.7} {320 + 1e6} {center} {320 + 1e6} c {center + 552284.7} {320 + 1e6} {center + 1e6} {320 + 552284.7} {center + 1e6} 320 c");
        string stretched = HugeCircle(1e6, center - 1e6, 160);
        AssertCulledRunsPaintTheOutline(string.Format(System.Globalization.CultureInfo.InvariantCulture, content, circle, half, stretched));
    }

    [Fact]
    public void A_wide_pen_strokes_random_curves_around_the_bitmap_as_their_full_outlines()
    {
        // Curves a few times the bitmap's size around it, with pens about as wide: the culled runs end at every distance from it.
#pragma warning disable CA5394 // a seeded Random draws the curves, so a failure repeats; not security
        var random = new Random(620);
        var content = new StringBuilder("1 0 0 -1 0 792 cm ");
        for (int i = 0; i < 40; i++)
        {
            content.Append(System.Globalization.CultureInfo.InvariantCulture, $"{random.Next(3)} j {random.Next(3)} J {700 + random.Next(3000)} w ");
            content.Append(System.Globalization.CultureInfo.InvariantCulture, $"{Coordinate(random)} {Coordinate(random)} m ");
            for (int j = 0; j < 3; j++)
            {
                for (int k = 0; k < 6; k++)
                {
                    content.Append(System.Globalization.CultureInfo.InvariantCulture, $"{Coordinate(random)} ");
                }

                content.Append("c ");
            }

            content.Append(i % 2 == 0 ? "h S " : "S ");
        }

        AssertCulledRunsPaintTheOutline(content.ToString());

        static int Coordinate(Random random) => random.Next(-4000, 4000);
#pragma warning restore CA5394
    }

    private static void AssertCulledRunsPaintTheOutline(string content)
    {
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.ASCII.GetBytes(content)));
        DisplayList list = document.Pages[0].CreateDisplayList();
        using var rasterizer = new SoftwareRasterizer();
        using var bitmap = new Bitmap(96, 96);
        var device = new Matrix(0.15, 0, 0, -0.15, 0, 96);

        rasterizer.CullStrokeRuns = false;
        rasterizer.Render(list, bitmap, device);
        byte[] outlined = bitmap.Pixels.ToArray();
        bitmap.Pixels.Clear();
        rasterizer.CullStrokeRuns = true;
        rasterizer.Render(list, bitmap, device);

        Assert.True(outlined.AsSpan().SequenceEqual(bitmap.Pixels), "The stroke with culled runs paints other pixels than its outline.");
    }

    /// <summary>A circle of radius <paramref name="r"/> whose leftmost point is (<paramref name="x"/>, <paramref name="y"/>), as four cubics.</summary>
    /// <summary>
    /// Renders <see cref="StrokedGlyphs"/> glyphs in a text rendering mode with a pen wider than the bitmap, and returns the number
    /// of edges the paints gave the scan converter.
    /// </summary>
    private static long StrokedGlyphEdges(int textRenderingMode, Bitmap bitmap)
    {
        var content = new StringBuilder(
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"2500 0 0 2500 0 0 cm 4050 w BT /F1 5 Tf {textRenderingMode} Tr -1 -1 Td "));
        for (int i = 0; i < StrokedGlyphs; i++)
        {
            content.Append("0 0 Td (O) Tj ");
        }

        content.Append("ET");
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.ASCII.GetBytes(content.ToString())));
        DisplayList list = document.Pages[0].CreateDisplayList();
        using var rasterizer = new SoftwareRasterizer();
        rasterizer.Render(list, bitmap, new Matrix(0, -0.0625, -0.0625, 0, 48, 48));
        return rasterizer.EdgesScanned;
    }

    private static string HugeCircle(double r, double x, double y)
    {
        double cx = x + r;
        double k = 0.5522847498 * r;
        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{x} {y} m {x} {y - k} {cx - k} {y - r} {cx} {y - r} c {cx + k} {y - r} {cx + r} {y - k} {cx + r} {y} c "
            + $"{cx + r} {y + k} {cx + k} {y + r} {cx} {y + r} c {cx - k} {y + r} {x} {y + k} {x} {y} c h");
    }

    private static bool IsBlank(Bitmap bitmap)
    {
        for (int y = 0; y < bitmap.Height; y++)
        {
            if (bitmap.GetRow(y).IndexOfAnyExcept((byte)0xFF) >= 0)
            {
                return false;
            }
        }

        return true;
    }

    private static Bitmap Render(string content, string resources = "")
    {
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.ASCII.GetBytes("1 0 0 -1 0 792 cm " + content), resources));
        using var rasterizer = new SoftwareRasterizer();
        return rasterizer.Render(document.Pages[0]);
    }
}
