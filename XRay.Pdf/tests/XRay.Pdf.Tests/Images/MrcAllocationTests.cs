using XRay.Pdf.Images;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Images;

/// <summary>
/// Mixed raster content segmentation is a codec-grade hot path: nothing is allocated per row or pixel, however large the scan
/// (CLAUDE.md, "Code conventions"). <c>MrcSegmentBenchmarks</c> in <c>bench/XRay.Pdf.Benchmarks</c> is the measuring half.
/// ISO 32000-2 §8.9.6.3.
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class MrcAllocationTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Segmenting_a_page_allocates_nothing(int components)
    {
        const int width = 1275;
        const int height = 1650;
        byte[] scan = ScanSamples.Scan(width, height, components).Samples;
        byte[] mask = new byte[MrcSegmenter.MaskStride(width) * height];
        byte[] background = new byte[850 * 1100 * components];
        byte[] foreground = new byte[850 * 1100 * components];
        long text = 0;
        Action segment = () => text = MrcSegmenter.Segment(scan, width, height, components, 30, 1, 850, 1100, mask, background, foreground);

        long allocated = Allocations.Measure(segment, warmUpCalls: 3);

        Assert.NotEqual(0, text);
        Assert.Equal(0, allocated);
    }
}
