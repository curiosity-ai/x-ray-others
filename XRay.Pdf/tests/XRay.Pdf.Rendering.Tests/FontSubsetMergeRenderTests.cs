using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Issue 731 upstream: a file saved with font subsets merged renders every page pixel for pixel as the original through the software
/// rasterizer. ISO 32000-2 §9.9.2 (the merged subset holds every glyph each page shows, by CID or code, with its outline and width),
/// §9.6.5 (a merged simple font selects the same glyph for every code).
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class FontSubsetMergeRenderTests
{
    [Theory]
    [InlineData("duplicate-font-subsets.pdf")]
    [InlineData("duplicate-simple-font-subsets.pdf")]
    public void Merged_font_subsets_render_every_page_as_before(string file)
    {
        byte[] original = File.ReadAllBytes(Corpus.Path(file));
        byte[] merged;
        using (PdfDocument document = PdfDocument.Open(original))
        using (var stream = new MemoryStream())
        {
            document.Save(stream, new PdfSaveOptions().WithMergeFontSubsets(true));
            merged = stream.ToArray();
        }

        using PdfDocument before = PdfDocument.Open(original);
        using PdfDocument after = PdfDocument.Open(merged);
        Assert.Equal(before.Pages.Count, after.Pages.Count);
        for (int index = 0; index < before.Pages.Count; index++)
        {
            Assert.True(Render(before.Pages[index]).AsSpan().SequenceEqual(Render(after.Pages[index])), $"Page {index + 1} renders differently.");
        }
    }

    /// <summary>The page's pixels at 72 dpi on white.</summary>
    private static byte[] Render(PdfPage page)
    {
        RenderOptions options = new RenderOptions().WithScale(1);
        PixelSize size = options.GetPixelSize(page);
        using var bitmap = new Bitmap(size.Width, size.Height);
        bitmap.Pixels.Fill(byte.MaxValue);
        using var rasterizer = new SoftwareRasterizer();
        rasterizer.Render(page.CreateDisplayList(), bitmap, options.GetDeviceTransform(page));
        return bitmap.Pixels.ToArray();
    }
}
