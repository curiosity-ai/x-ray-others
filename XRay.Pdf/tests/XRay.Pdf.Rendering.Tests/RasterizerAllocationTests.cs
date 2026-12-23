using XRay.Pdf.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// The rasterizer is a hot path (CLAUDE.md, "Code conventions"): replaying a display list into a bitmap allocates nothing per path,
/// cell or scanline once its pooled buffers are warm. <c>RasterizerBenchmarks</c> shows the same in its <c>Allocated</c> column.
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class RasterizerAllocationTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Replaying_a_display_list_into_a_bitmap_allocates_nothing_at_any_size(double scale)
    {
        // 64 KB of paths: fills of every rule, curves, transforms; at 1x and 4x the scale (16 times the scanlines and cells).
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(ContentSamples.PathHeavy(64 * 1024)));
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        RenderOptions options = new RenderOptions().WithScale(scale);
        PixelSize size = options.GetPixelSize(page);
        Matrix device = options.GetDeviceTransform(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer();
        Action render = () => rasterizer.Render(list, bitmap, device);

        long allocated = Allocations.Measure(render, warmUpCalls: 5);

        Assert.Equal(0, allocated);
        Assert.Contains(bitmap.Pixels.ToArray(), value => value != 0);
    }

    [Theory]
    [InlineData("paths", 1)]
    [InlineData("paths", 4)]
    [InlineData("images", 1)]
    [InlineData("images", 4)]
    [InlineData("text", 1)]
    [InlineData("text", 4)]
    public void Rendering_without_anti_aliasing_allocates_nothing_once_warm(string content, double scale)
    {
        using PdfDocument document = PdfDocument.Open(content switch
        {
            "paths" => ContentSamples.OnePage(ContentSamples.PathHeavy(64 * 1024)),
            "images" => ContentSamples.ImageHeavy(),
            _ => TextSamples.Page(ContentSamples.TextHeavy(2000)),
        });
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        RenderOptions options = new RenderOptions().WithScale(scale);
        PixelSize size = options.GetPixelSize(page);
        Matrix device = options.GetDeviceTransform(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer();
        Action render = () => rasterizer.Render(list, bitmap, device, AntiAliasing.None);

        long allocated = Allocations.Measure(render, warmUpCalls: 3);

        Assert.Equal(0, allocated);
        Assert.Contains(bitmap.Pixels.ToArray(), value => value != 0);
    }

    [Theory]
    [InlineData(72)]
    [InlineData(300)]
    public void Drawing_images_allocates_nothing_per_image_row_or_pixel(double dpi)
    {
        // Every resampling path (nearest, bilinear, box, rotated) and every conversion path (bytes, component values, indices),
        // each image converted afresh per render: at 300 DPI, 17 times the pixels of 72 DPI.
        using PdfDocument document = PdfDocument.Open(ContentSamples.ImageHeavy());
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        var recorder = new RecordingBackend();
        list.Replay(recorder);
        Assert.Equal(10, recorder.Images.Count);
        var options = new RenderOptions().WithDpi(dpi);
        PixelSize size = options.GetPixelSize(page);
        Matrix device = options.GetDeviceTransform(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer();
        Action render = () => rasterizer.Render(list, bitmap, device);

        long allocated = Allocations.Measure(render, warmUpCalls: 3);

        Assert.Equal(0, allocated);
        Assert.Contains(bitmap.Pixels.ToArray(), value => value is not (0 or 0xFF));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Clipping_to_text_allocates_nothing_per_glyph_once_warm(double scale)
    {
        // More than 2,000 glyphs in the clipping modes 4 to 7, each text object's clip (an anti-aliased mask) painted through.
        using PdfDocument document = PdfDocument.Open(TextSamples.Page(TextSamples.TextClipHeavy(2000)));
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        RenderOptions options = new RenderOptions().WithScale(scale);
        PixelSize size = options.GetPixelSize(page);
        Matrix device = options.GetDeviceTransform(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer();
        Action render = () => rasterizer.Render(list, bitmap, device);

        long allocated = Allocations.Measure(render, warmUpCalls: 3);

        Assert.Equal(0, allocated);
        Assert.Contains(bitmap.Pixels.ToArray(), value => value != 0);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Drawing_glyphs_allocates_nothing_per_glyph_once_warm(double scale)
    {
        // More than 2,000 glyphs filled, stroked and both, from outlines with lines and quadratic curves.
        using PdfDocument document = PdfDocument.Open(TextSamples.Page(ContentSamples.TextHeavy(2000)));
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        RenderOptions options = new RenderOptions().WithScale(scale);
        PixelSize size = options.GetPixelSize(page);
        Matrix device = options.GetDeviceTransform(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer();
        Action render = () => rasterizer.Render(list, bitmap, device);

        long allocated = Allocations.Measure(render, warmUpCalls: 3);

        Assert.Equal(0, allocated);
        Assert.Contains(bitmap.Pixels.ToArray(), value => value != 0);
    }

    [Theory]
    [InlineData(GlyphPositioning.Exact, SoftwareRasterizer.DefaultGlyphCacheBudget)]
    [InlineData(GlyphPositioning.Quantized, SoftwareRasterizer.DefaultGlyphCacheBudget)]
    [InlineData(GlyphPositioning.Exact, 16 * 1024)]
    [InlineData(GlyphPositioning.Exact, 0)]
    public void Drawing_glyphs_through_the_glyph_cache_allocates_nothing_once_warm(GlyphPositioning positioning, long budget)
    {
        // Issue 370 upstream: hits paint from the cache's arena; with a budget far below the page's glyphs every render evicts and refills,
        // which reuses the arena and the table once they have grown; with none, every glyph is scan converted into the scratch runs.
        using PdfDocument document = PdfDocument.Open(TextSamples.Page(ContentSamples.TextHeavy(2000)));
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        RenderOptions options = new RenderOptions().WithScale(1.37);
        PixelSize size = options.GetPixelSize(page);
        Matrix device = options.GetDeviceTransform(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer { GlyphPositioning = positioning, GlyphCacheBudget = budget };
        Action render = () => rasterizer.Render(list, bitmap, device);

        long allocated = Allocations.Measure(render, warmUpCalls: 3);

        Assert.Equal(0, allocated);
        Assert.Contains(bitmap.Pixels.ToArray(), value => value != 0);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Drawing_type3_glyphs_allocates_nothing_per_glyph_once_warm(double scale)
    {
        // More than 2,000 Type 3 glyphs: d1 shapes and inline image masks in the text's colours, d0 glyphs filled and stroked in
        // their own, and d1 glyphs painting a clipped form.
        using PdfDocument document = PdfDocument.Open(Type3Samples.Type3Heavy(2000));
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        RenderOptions options = new RenderOptions().WithScale(scale);
        PixelSize size = options.GetPixelSize(page);
        Matrix device = options.GetDeviceTransform(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer();
        Action render = () => rasterizer.Render(list, bitmap, device);

        long allocated = Allocations.Measure(render, warmUpCalls: 3);

        Assert.Equal(0, allocated);
        Assert.Contains(bitmap.Pixels.ToArray(), value => value != 0);
    }

    [Theory]
    [InlineData(72)]
    [InlineData(300)]
    public void Drawing_masked_images_and_stencil_masks_allocates_nothing_per_mask_row_or_pixel(double dpi)
    {
        // Every mask path (ISO 32000-2 §8.9.6, §11.6.5): stencil masks enlarged, reduced, interpolated, rotated and inline; explicit
        // masks of another size and of the image's; a 16-bit soft mask with Decode at another size; Matte on DeviceRGB and Indexed
        // images; colour key masking. Each image and mask is converted afresh per render.
        using PdfDocument document = PdfDocument.Open(MaskSamples.MaskHeavy());
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        var recorder = new RecordingBackend();
        list.Replay(recorder);
        Assert.Equal(6, recorder.Images.Count);
        Assert.Equal(5, recorder.ImageMasks.Count);
        Assert.Empty(document.Diagnostics);
        var options = new RenderOptions().WithDpi(dpi);
        PixelSize size = options.GetPixelSize(page);
        Matrix device = options.GetDeviceTransform(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer();
        Action render = () => rasterizer.Render(list, bitmap, device);

        long allocated = Allocations.Measure(render, warmUpCalls: 3);

        Assert.Equal(0, allocated);
        Assert.Contains(bitmap.Pixels.ToArray(), value => value is not (0 or 0xFF));
    }

    [Fact]
    public void Replaying_the_corpus_fill_rules_page_allocates_nothing()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("paths-fill-rules.pdf"));
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        var options = new RenderOptions().WithDpi(300);
        PixelSize size = options.GetPixelSize(page);
        Matrix device = options.GetDeviceTransform(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer();
        Action render = () => rasterizer.Render(list, bitmap, device);

        long allocated = Allocations.Measure(render);

        Assert.Equal(0, allocated);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Stroking_allocates_nothing_per_segment_once_warm(double scale)
    {
        // 64 KB of strokes: every cap, join and miter limit, dashes with phases and zero-length dashes, curves, closed subpaths,
        // zero-width and stroke-adjusted lines and a non-uniform transform (ISO 32000-2 §8.5.3.2).
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(ContentSamples.StrokeHeavy(64 * 1024), ContentSamples.StrokeHeavyResources));
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        RenderOptions options = new RenderOptions().WithScale(scale);
        PixelSize size = options.GetPixelSize(page);
        Matrix device = options.GetDeviceTransform(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer();
        Action render = () => rasterizer.Render(list, bitmap, device);

        long allocated = Allocations.Measure(render, warmUpCalls: 5);

        Assert.Equal(0, allocated);
        Assert.Contains(bitmap.Pixels.ToArray(), value => value != 0);
    }

    [Fact]
    public void Replaying_the_corpus_strokes_page_allocates_nothing()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("paths-strokes.pdf"));
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        var options = new RenderOptions().WithDpi(300);
        PixelSize size = options.GetPixelSize(page);
        Matrix device = options.GetDeviceTransform(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer();
        Action render = () => rasterizer.Render(list, bitmap, device);

        long allocated = Allocations.Measure(render);

        Assert.Equal(0, allocated);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Rendering_tiles_from_a_cached_display_list_allocates_nothing(double scale)
    {
        // Sixteen 256-pixel tiles spread over the page in a 4 x 4 grid, each culling the list against its own region.
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(ContentSamples.PathHeavy(64 * 1024)));
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        var options = new RenderOptions().WithScale(scale);
        Matrix device = options.GetDeviceTransform(page);
        PixelSize size = options.GetPixelSize(page);
        using var tile = new Bitmap(256, 256);
        using var rasterizer = new SoftwareRasterizer();
        int painted = 0;
        Action render = () =>
        {
            painted = 0;
            for (int index = 0; index < 16; index++)
            {
                tile.Pixels.Clear();
                int x = (index % 4) * (size.Width - 256) / 3;
                int y = (index / 4) * (size.Height - 256) / 3;
                rasterizer.Render(list, tile, device * Matrix.CreateTranslation(-x, -y));
                painted += tile.Pixels.IndexOfAnyExcept((byte)0) >= 0 ? 1 : 0;
            }
        };

        long allocated = Allocations.Measure(render, warmUpCalls: 3);

        Assert.Equal(0, allocated);
        Assert.True(painted > 0);
    }
}
