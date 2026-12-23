using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Area redaction on <c>redact-mixed.pdf</c>, rendered by the software rasterizer and compared with a reviewed snapshot.
/// The Redact annotation has no interior color, so nothing is drawn over the band: whatever shows inside it was left in the file.
/// The band is white; the text, the images (with a soft mask, JPEG and inline), the rectangle and the form keep everything right of
/// it. ISO 32000-2 §12.5.6.23 (Table 195), §8.9.4, §8.9.5, §11.6.5.2.
/// </summary>
public sealed class RedactionRenderingTests
{
    // The bundled Standard 14 programs, not the platform's fonts, so the snapshot is the same on every operating system.
    private static readonly PdfEngine Engine = new(new PdfOptions().UseStandard14Fonts().UseSystemFontResolver(null));

    [Fact]
    public async Task The_redacted_page_matches_its_reviewed_snapshot()
    {
        using PdfDocument document = await Engine.OpenAsync(Corpus.Bytes("redact-mixed.pdf"), TestContext.Current.CancellationToken);
        PdfRedactionResult result = document.Redact();

        Assert.Equal(3, result.ImagesChanged);
        Assert.DoesNotContain(result.Diagnostics, static diagnostic => diagnostic.Kind == Diagnostics.RedactionDiagnostics.RedactionImageRemovedWhole);
        using var output = new MemoryStream();
        await document.SaveAsync(output, result.CreateSaveOptions(), TestContext.Current.CancellationToken);
        using PdfDocument reopened = await Engine.OpenAsync(output.ToArray(), TestContext.Current.CancellationToken);
        Assert.Equal(3, reopened.Pages[0].ExtractImages().Count);
        using var rasterizer = new SoftwareRasterizer();
        using Bitmap bitmap = rasterizer.Render(reopened.Pages[0]);
        Assert.Empty(reopened.Diagnostics);
        using MemoryStream png = PngSnapshots.Encode(bitmap);
        await Verify(png, "png");
    }

    [Fact]
    public async Task The_page_that_shares_the_form_renders_as_before()
    {
        using PdfDocument original = await Engine.OpenAsync(Corpus.Bytes("redact-mixed.pdf"), TestContext.Current.CancellationToken);
        using PdfDocument document = await Engine.OpenAsync(Corpus.Bytes("redact-mixed.pdf"), TestContext.Current.CancellationToken);
        PdfRedactionResult result = document.Redact();
        using var output = new MemoryStream();
        await document.SaveAsync(output, result.CreateSaveOptions(), TestContext.Current.CancellationToken);
        using PdfDocument reopened = await Engine.OpenAsync(output.ToArray(), TestContext.Current.CancellationToken);

        using var rasterizer = new SoftwareRasterizer();
        using Bitmap before = rasterizer.Render(original.Pages[1]);
        using Bitmap after = rasterizer.Render(reopened.Pages[1]);
        using MemoryStream expected = PngSnapshots.Encode(before);
        using MemoryStream actual = PngSnapshots.Encode(after);
        Assert.Equal(PngSnapshots.Decode(expected).Data, PngSnapshots.Decode(actual).Data);
    }
}
