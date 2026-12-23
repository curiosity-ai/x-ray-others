using XRay.Pdf.Graphics;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// A shape with more edges than its area has pixels is summed per pixel instead of listed, and covers what the list covers.
/// ISO 32000-2 §10.7.4.
/// </summary>
public sealed class DenseShapeTests
{
    private const int Size = 64;

    [Theory]
    [InlineData(FillRule.NonZero)]
    [InlineData(FillRule.EvenOdd)]
    public void A_shape_of_many_edges_covers_what_its_listed_cells_cover(FillRule rule)
    {
        // In an area this large the cells never outnumber the pixels, so they stay listed.
        double[] expected = Cover(2048, rule, out var expectedBounds);
        double[] actual = Cover(Size, rule, out var bounds);

        Assert.Contains(expected, coverage => coverage is > 0 and < 255);
        Assert.Equal(expected, actual);
        Assert.Equal(expectedBounds, bounds);
    }

    [Fact]
    public void Edges_that_cancel_each_other_have_no_bounds()
    {
        using var shape = new ScanlineRasterizer();
        shape.Reset(Size, Size);
        for (int i = 0; i < 20_000; i++)
        {
            shape.AddLine(10, 1, 10, 61);
            shape.AddLine(10, 61, 10, 1);
        }

        Assert.False(shape.TryGetBounds(out _, out _, out _, out _));
        var sink = new Sink(new double[Size * Size]);
        shape.Paint(FillRule.NonZero, ref sink);
        Assert.All(sink.Coverage, coverage => Assert.Equal(0, coverage));
    }

    private static double[] Cover(int area, FillRule rule, out (int, int, int, int) bounds)
    {
        using var shape = new ScanlineRasterizer();
        shape.Reset(area, area);
        var random = new Random(3);
        (double X, double Y) first = (30, 30);
        (double X, double Y) last = first;
        for (int i = 0; i < 20_000; i++)
        {
            // Eighths, whose sums are exact in any order.
            (double X, double Y) next = (last.X, random.Next(16, 480) / 8.0);
            shape.AddLine(last.X, last.Y, next.X, next.Y);
            last = next;
            next = (random.Next(16, 480) / 8.0, last.Y);
            shape.AddLine(last.X, last.Y, next.X, next.Y);
            last = next;
        }

        shape.AddLine(last.X, last.Y, last.X, first.Y);
        shape.AddLine(last.X, first.Y, first.X, first.Y);
        Assert.True(shape.TryGetBounds(out int left, out int top, out int right, out int bottom));
        bounds = (left, top, right, bottom);
        var sink = new Sink(new double[Size * Size]);
        shape.Paint(rule, ref sink);
        return sink.Coverage;
    }

    private readonly struct Sink(double[] coverage) : ICoverageSink
    {
        public double[] Coverage { get; } = coverage;

        public void Span(int row, int x, int count, int coverage)
        {
            for (int i = x; i < Math.Min(x + count, Size) && row < Size; i++)
            {
                Coverage[(row * Size) + i] += coverage;
            }
        }
    }
}
