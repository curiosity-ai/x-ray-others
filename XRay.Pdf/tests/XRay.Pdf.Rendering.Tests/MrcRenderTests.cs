using XRay.Pdf.Images;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Issue 695 upstream: a scanned page split into mixed raster content layers renders within a pixel tolerance of the scan through the
/// software rasterizer, and the file is several times smaller. ISO 32000-2 §8.9.6.3 (the foreground painted through an explicit
/// mask of another resolution) and §8.10.1 (the form that paints the layers over the scan's unit square).
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class MrcRenderTests
{
    [Theory]
    [InlineData(1.0)]
    [InlineData(2.0)]
    public void The_compressed_corpus_scan_renders_like_the_original_and_is_smaller(double scale)
    {
        byte[] original = File.ReadAllBytes(Corpus.Path("scan-color-text.pdf"));
        byte[] compressed;
        using (PdfDocument document = PdfDocument.Open(original))
        using (var stream = new MemoryStream())
        {
            Assert.Equal(1, document.Pages[0].CompressScannedImages());
            document.Save(stream, new PdfSaveOptions().WithRemoveUnreachableObjects(true));
            compressed = stream.ToArray();
        }

        Assert.True(compressed.Length * 3 < original.Length, $"{compressed.Length} bytes after, {original.Length} before.");
        using PdfDocument before = PdfDocument.Open(original);
        using PdfDocument after = PdfDocument.Open(compressed);
        Assert.Equal(2, after.Pages[0].ExtractImages().Count);

        using Bitmap expected = Render(before, scale);
        using Bitmap actual = Render(after, scale);

        (double psnr, double over32) = Compare(expected, actual);
        Assert.True(psnr >= 28, $"PSNR {psnr:F1} dB");
        Assert.True(over32 < 0.03, $"{over32:P2} of the samples differ by more than 32");
    }

    private static Bitmap Render(PdfDocument document, double scale)
    {
        PdfPage page = document.Pages[0];
        RenderOptions options = new RenderOptions().WithScale(scale);
        PixelSize size = options.GetPixelSize(page);
        var bitmap = new Bitmap(size.Width, size.Height);
        bitmap.Pixels.Fill(byte.MaxValue);
        using var rasterizer = new SoftwareRasterizer();
        rasterizer.Render(page.CreateDisplayList(), bitmap, options.GetDeviceTransform(page));
        return bitmap;
    }

    private static (double Psnr, double Over32) Compare(Bitmap a, Bitmap b)
    {
        ReadOnlySpan<byte> x = a.Pixels;
        ReadOnlySpan<byte> y = b.Pixels;
        double squared = 0;
        int over = 0;
        for (int i = 0; i < x.Length; i += 4)
        {
            for (int c = 0; c < 3; c++)
            {
                int difference = Math.Abs(x[i + c] - y[i + c]);
                squared += difference * difference;
                over += difference > 32 ? 1 : 0;
            }
        }

        double samples = x.Length / 4 * 3.0;
        double mse = squared / samples;
        return (mse == 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / mse), over / samples);
    }
}
