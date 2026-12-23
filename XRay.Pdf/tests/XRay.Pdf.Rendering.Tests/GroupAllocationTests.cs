using XRay.Pdf.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Transparency groups go through rasterizer hot paths (CLAUDE.md, "Code conventions"): once warm, group layers, their initial
/// backdrops, alpha and shape planes and the conversion of a CMYK or gray group's result come from pooled buffers kept between
/// renders, so painting groups (nested eight deep included) allocates nothing per group, scanline or pixel.
/// <c>GroupRenderingBenchmarks</c> shows the same in its <c>Allocated</c> column.
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class GroupAllocationTests
{
    [Theory]
    [InlineData(72)]
    [InlineData(300)]
    public void Painting_groups_allocates_nothing_once_warm(double dpi)
    {
        using PdfDocument document = PdfDocument.Open(GroupSamples.Grid());
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        var recorder = new RecordingBackend();
        list.Replay(recorder);

        // Seven single groups, eight nested, two fill-and-stroke groups, a knockout group holding two, one under a clip, and one
        // holding a knockout group; and the page group, kept because cells blend (§11.4.7).
        Assert.Equal(24, recorder.Operations.Count(line => line.StartsWith("group", StringComparison.Ordinal)));
        var options = new RenderOptions().WithDpi(dpi);
        PixelSize size = options.GetPixelSize(page);
        Matrix device = options.GetDeviceTransform(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer();
        Action render = () => rasterizer.Render(list, bitmap, device);

        long allocated = Allocations.Measure(render, warmUpCalls: 3);

        Assert.Equal(0, allocated);
    }

    [Theory]
    [InlineData(72)]
    [InlineData(300)]
    public void Text_knockout_groups_and_alpha_is_shape_allocate_nothing_once_warm(double dpi)
    {
        // Twelve text objects of overlapping translucent glyphs (§9.3.8), every other one with its alpha as shape (§11.6.4.4), on a
        // page whose Screen paint keeps the page group (§11.4.7).
        var content = new System.Text.StringBuilder("/Screen gs 0.9 g 0 0 612 792 re f /Normal gs ");
        for (int line = 0; line < 12; line++)
        {
            content.Append(line % 2 == 0 ? "/Half gs " : "/Shape gs ")
                .Append(System.Globalization.CultureInfo.InvariantCulture, $"BT /F1 40 Tf -12 Tc 40 {740 - (line * 60)} Td (KNOCKOUT TEXT 0123456789) Tj ET ");
        }

        const string states = "/ExtGState << /Half << /ca 0.5 /AIS false >> /Shape << /ca 0.5 /AIS true >> /Screen << /BM /Screen >> /Normal << /BM /Normal >> >>";
        using PdfDocument document = PdfDocument.Open(TextSamples.Page(System.Text.Encoding.ASCII.GetBytes(content.ToString()), states));
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        var recorder = new RecordingBackend();
        list.Replay(recorder);
        Assert.Equal(1, recorder.Operations.Count(line => line.StartsWith("group Page", StringComparison.Ordinal)));
        Assert.Equal(12, recorder.Operations.Count(line => line.StartsWith("group Text", StringComparison.Ordinal)));
        Assert.Equal(6, recorder.Operations.Count(line => line == "alpha is shape"));
        var options = new RenderOptions().WithDpi(dpi);
        PixelSize size = options.GetPixelSize(page);
        Matrix device = options.GetDeviceTransform(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer();
        Action render = () => rasterizer.Render(list, bitmap, device);

        long allocated = Allocations.Measure(render, warmUpCalls: 3);

        Assert.Equal(0, allocated);
    }

    [Theory]
    [InlineData(72)]
    [InlineData(300)]
    public void Blending_groups_in_a_cmyk_page_allocates_nothing_once_warm(double dpi)
    {
        using PdfDocument document = PdfDocument.Open(GroupSamples.BlendModesInCmykPage());
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        var options = new RenderOptions().WithDpi(dpi);
        PixelSize size = options.GetPixelSize(page);
        Matrix device = options.GetDeviceTransform(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer();
        Action render = () => rasterizer.Render(list, bitmap, device);

        long allocated = Allocations.Measure(render, warmUpCalls: 3);

        Assert.Equal(0, allocated);
    }
}
