using XRay.Pdf.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Painting function-based, triangle-mesh and patch-mesh shadings is a rasterizer hot path (CLAUDE.md, "Code conventions"): once
/// warm, it allocates nothing per patch, triangle, scanline or pixel, whatever the resolution. The mesh layer, the sampled lattice,
/// the converted vertex colours and the patch grids live in buffers kept from one render to the next. <c>MeshRenderingBenchmarks</c> and
/// <c>PatchRenderingBenchmarks</c> show the same in their <c>Allocated</c> column.
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class MeshShadingAllocationTests
{
    [Theory]
    [InlineData(72)]
    [InlineData(300)]
    public void Painting_mesh_shadings_allocates_nothing_per_triangle_scanline_or_pixel(double dpi)
    {
        // sh of a function-based shading and of RGB and CMYK strips, fills in a lattice and a function-based pattern with a
        // Background, strokes in a mesh pattern: 48 paints, the lattice sampled afresh at each function-based paint.
        using PdfDocument document = PdfDocument.Open(MeshShadingSamples.Grid());
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        var recorder = new RecordingBackend();
        list.Replay(recorder);
        Assert.Equal(48, recorder.Shadings.Count);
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
    [InlineData(72)]
    [InlineData(300)]
    public void Painting_patch_meshes_allocates_nothing_per_patch_triangle_scanline_or_pixel(double dpi)
    {
        // sh of a Coons RGB mesh and a tensor-product CMYK mesh, fills in a Coons pattern with a Function and a Background, strokes
        // in a Coons pattern: 24 paints of 16 curved patches each, the grid sized afresh at each paint.
        using PdfDocument document = PdfDocument.Open(MeshShadingSamples.Patches());
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        var recorder = new RecordingBackend();
        list.Replay(recorder);
        Assert.Equal(24, recorder.Shadings.Count);
        var options = new RenderOptions().WithDpi(dpi);
        PixelSize size = options.GetPixelSize(page);
        Matrix device = options.GetDeviceTransform(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer();
        Action render = () => rasterizer.Render(list, bitmap, device);

        long allocated = Allocations.Measure(render, warmUpCalls: 3);

        Assert.Equal(0, allocated);
        Assert.True(rasterizer.PatchTriangleCount > 0);
        Assert.Contains(bitmap.Pixels.ToArray(), value => value is not (0 or 0xFF));
    }

    [Theory]
    [InlineData(72)]
    [InlineData(300)]
    public void Painting_patch_meshes_in_a_cmyk_group_allocates_nothing_per_patch_triangle_scanline_or_pixel(double dpi)
    {
        // A tensor-product patch mesh and a free-form strip in an isolated DeviceCMYK group: the grid's edges convert in one run and
        // the group's pixels convert back to RGB through the result table, all in buffers kept from the warm-up renders.
        using PdfDocument document = PdfDocument.Open(MeshShadingSamples.MeshesInCmykGroup());
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        var options = new RenderOptions().WithDpi(dpi);
        PixelSize size = options.GetPixelSize(page);
        Matrix device = options.GetDeviceTransform(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        using var rasterizer = new SoftwareRasterizer();
        Action render = () => rasterizer.Render(list, bitmap, device);

        long allocated = Allocations.Measure(render, warmUpCalls: 3);

        // At 300 dpi one plane of the group is above WorkingArrays.MaxPooledBytes, so it is allocated for each render: once, whatever is painted.
        Assert.InRange(allocated, 0, dpi > 72 ? 3L << 20 : 0);
        Assert.True(rasterizer.PatchTriangleCount > 0);
    }
}
