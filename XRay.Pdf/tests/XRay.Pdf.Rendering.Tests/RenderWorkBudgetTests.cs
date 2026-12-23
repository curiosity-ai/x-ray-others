using System.Globalization;
using System.Text;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// The software rasterizer's work budgets: the points a render flattens its curves, round joins and caps into, and the
/// coverage cells it scan converts its shapes into. The tests lower the budgets on one rasterizer and count what the render did,
/// rather than spend millions of points or time it: the defaults are far above what any page of the corpora needs, and the golden
/// images and rendering snapshots show that nothing within them changes.
/// </summary>
public sealed class RenderWorkBudgetTests
{
    private const int Circles = 50;
    private static readonly Rgba White = new(255, 255, 255, 255);
    private static readonly Rgba Black = new(0, 0, 0, 255);

    [Fact]
    public void Past_the_point_budget_curves_flatten_into_few_segments_and_are_still_painted()
    {
        // Fifty concentric circles of four cubics each, each cubic flattened into about twenty segments at full precision. With a
        // budget of 500 points the circles past it flatten each cubic into at most 16, and are still drawn: the leftmost point of the
        // last, largest circle is a vertex of its coarse outline and lies on its stroke.
        byte[] file = ContentSamples.OnePage(Encoding.ASCII.GetBytes(ConcentricCircles()));
        long full = PointsOf(file, long.MaxValue / 4, out byte[] exact, out int fullDiagnostics);

        using PdfDocument document = PdfDocument.Open(file);
        using var rasterizer = new SoftwareRasterizer();
        rasterizer.SetWorkBudgets(500, long.MaxValue / 4, 0);
        using Bitmap bitmap = rasterizer.Render(document.Pages[0]);

        Assert.Equal(0, fullDiagnostics);
        Assert.InRange(rasterizer.PointsFlattened, 501, 500 + 1000 + (4 * Circles * RenderWork.DegradedSegments));
        Assert.True(rasterizer.PointsFlattened < full, $"{rasterizer.PointsFlattened} points past the budget, {full} without it");
        Assert.Single(document.Diagnostics, static diagnostic => diagnostic.Code == SoftwareRasterizer.FlatteningBudgetExceededCode);
        Assert.Equal(Black, bitmap.At(300 - LastRadius, 392));
        Assert.NotEqual(exact, bitmap.Pixels.ToArray());
    }

    [Fact]
    public void Within_the_point_budget_a_render_is_the_same_as_without_one()
    {
        byte[] file = ContentSamples.OnePage(Encoding.ASCII.GetBytes(ConcentricCircles()));
        long unbounded = PointsOf(file, long.MaxValue / 4, out byte[] expected, out _);
        long bounded = PointsOf(file, unbounded, out byte[] actual, out int diagnostics);

        Assert.Equal(unbounded, bounded);
        Assert.Equal(0, diagnostics);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Past_the_cell_budget_later_fills_are_left_out_with_one_diagnostic()
    {
        // Two triangles: the first sweeps several hundred cells, past a budget of 100, so the second is not scan converted.
        const string content = "0.5 g 10 10 m 300 10 l 10 300 l f 0 g 600 780 m 320 780 l 600 500 l f 0 g 600 10 m 600 100 l 500 10 l f";
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.ASCII.GetBytes(content)));
        using var unbounded = new SoftwareRasterizer();
        using (unbounded.Render(document.Pages[0]))
        {
        }

        using var rasterizer = new SoftwareRasterizer();
        rasterizer.SetWorkBudgets(long.MaxValue / 4, 100, 0);
        using Bitmap bitmap = rasterizer.Render(document.Pages[0]);

        Assert.NotEqual(White, bitmap.At(50, 742));
        Assert.Equal(White, bitmap.At(580, 32));
        Assert.Equal(White, bitmap.At(590, 772));
        Assert.InRange(rasterizer.CellsSwept, 101, unbounded.CellsSwept - 1);
        Assert.Single(document.Diagnostics, static diagnostic => diagnostic.Code == SoftwareRasterizer.CoverageBudgetExceededCode);
    }

    [Theory]
    [InlineData(long.MaxValue / 4, 3000)]
    [InlineData(400, long.MaxValue / 4)]
    public void A_render_past_a_budget_is_the_same_again_from_the_glyph_cache_and_from_a_new_rasterizer(long points, long cells)
    {
        // Glyphs at whole-pixel positions, so that the second render of each takes its mask from the cache. A hit charges the work
        // its miss did, so the budget runs out at the same glyph however the mask was found.
        var content = new StringBuilder();
        for (int i = 0; i < 120; i++)
        {
            content.Append(CultureInfo.InvariantCulture, $"BT /F1 40 Tf 1 0 0 1 {20 + (i % 12 * 48)} {40 + (i / 12 * 70)} Tm (O@) Tj ET ");
        }

        byte[] file = ContentSamples.OnePage(Encoding.ASCII.GetBytes(content.ToString()), "/Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >>");
        using PdfDocument document = PdfDocument.Open(file);
        using var rasterizer = new SoftwareRasterizer();
        rasterizer.SetWorkBudgets(points, cells, 0);
        using Bitmap first = rasterizer.Render(document.Pages[0]);
        using Bitmap second = rasterizer.Render(document.Pages[0]);
        using var fresh = new SoftwareRasterizer();
        fresh.SetWorkBudgets(points, cells, 0);
        using Bitmap third = fresh.Render(document.Pages[0]);

        Assert.Equal(first.Pixels.ToArray(), second.Pixels.ToArray());
        Assert.Equal(first.Pixels.ToArray(), third.Pixels.ToArray());
        Assert.Equal(rasterizer.PointsFlattened, fresh.PointsFlattened);
        Assert.Equal(rasterizer.CellsSwept, fresh.CellsSwept);
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code.StartsWith("Render", StringComparison.Ordinal));
    }

    private static int LastRadius => 100 + (4 * (Circles - 1));

    private static long PointsOf(byte[] file, long budget, out byte[] pixels, out int diagnostics)
    {
        using PdfDocument document = PdfDocument.Open(file);
        using var rasterizer = new SoftwareRasterizer();
        rasterizer.SetWorkBudgets(budget, long.MaxValue / 4, 0);
        using Bitmap bitmap = rasterizer.Render(document.Pages[0]);
        pixels = bitmap.Pixels.ToArray();
        diagnostics = document.Diagnostics.Count(static diagnostic => diagnostic.Code == SoftwareRasterizer.FlatteningBudgetExceededCode);
        return rasterizer.PointsFlattened;
    }

    /// <summary>Concentric circles stroked 2 units wide around (300, 400), radii 100 to <see cref="LastRadius"/>, each four cubics.</summary>
    private static string ConcentricCircles()
    {
        var content = new StringBuilder("2 w ");
        for (int i = 0; i < Circles; i++)
        {
            double r = 100 + (4 * i);
            double x = 300 - r;
            double k = 0.5522847498 * r;
            content.Append(CultureInfo.InvariantCulture, $"{x} 400 m {x} {400 - k} {300 - k} {400 - r} 300 {400 - r} c {300 + k} {400 - r} {300 + r} {400 - k} {300 + r} 400 c ")
                .Append(CultureInfo.InvariantCulture, $"{300 + r} {400 + k} {300 + k} {400 + r} 300 {400 + r} c {300 - k} {400 + r} {x} {400 + k} {x} 400 c h S ");
        }

        return content.ToString();
    }
}
