using System.Text;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Replacing and removing images, rendered by the software rasterizer after the edit and compared with reviewed snapshots:
/// the inline image of <c>inline-image.pdf</c> replaced by a 4x2 image fitted into its square, the soft-masked image of
/// <c>image-smask.pdf</c> replaced by the same image covering its square, and the first of two paints of a shared form replaced
/// (the second keeps the original) with a second placement removed. ISO 32000-2 §8.9.4, §8.9.5, §8.9.7 and §8.10.1.
/// </summary>
public sealed class ImageReplaceRenderingTests
{
    [Theory]
    [InlineData("inline-image")]
    [InlineData("image-smask")]
    [InlineData("shared-form")]
    public async Task Replaced_and_removed_images_match_their_reviewed_snapshots(string sample)
    {
        using PdfDocument document = await PdfDocument.OpenAsync(sample == "shared-form" ? SharedForm() : Corpus.Bytes(sample + ".pdf"), TestContext.Current.CancellationToken);
        PdfPage page = document.Pages[0];
        PdfImage replacement = Stripes(document);
        IReadOnlyList<ExtractedImage> images = page.ExtractImages();
        switch (sample)
        {
            case "inline-image":
                page.ReplaceImage(images[0], replacement, PdfImageFit.Fit);
                break;
            case "image-smask":
                page.ReplaceImage(images[0], replacement, PdfImageFit.Fill);
                break;
            default:
                Assert.Equal(3, images.Count);
                page.ReplaceImage(images[0], replacement, PdfImageFit.Fit);
                page.RemoveImage(page.ExtractImages()[2]);
                break;
        }

        using var output = new MemoryStream();
        await document.SaveAsync(output, new PdfSaveOptions().WithIncrementalUpdate(false).WithRemoveUnreachableObjects(true), TestContext.Current.CancellationToken);
        using PdfDocument reopened = await PdfDocument.OpenAsync(output.ToArray(), TestContext.Current.CancellationToken);
        using var rasterizer = new SoftwareRasterizer();
        using Bitmap bitmap = rasterizer.Render(reopened.Pages[0]);
        await Verify(PngSnapshots.Encode(bitmap), "png").UseParameters(sample);
    }

    /// <summary>A 4x2 DeviceRGB image: red, green, blue and black over yellow, cyan, magenta and white.</summary>
    private static PdfImage Stripes(PdfDocument document) => document.CreateImage(
        [255, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 0, 0, 255, 255, 255, 0, 255, 255, 255, 255],
        new PdfImageLayout(4, 2, PdfDeviceRgbColorSpace.Instance),
        PdfImageCompression.Flate);

    /// <summary>A page that paints a form twice (at x 72 and x 300), and an image directly at x 72, y 400; the form paints a 2x2 checkerboard into 150 x 100.</summary>
    private static byte[] SharedForm() => ContentSamples.OnePage(
        Encoding.ASCII.GetBytes("q 1 0 0 1 72 600 cm /Fm0 Do Q q 1 0 0 1 300 600 cm /Fm0 Do Q q 150 0 0 100 72 400 cm /Im0 Do Q"),
        "/XObject << /Fm0 6 0 R /Im0 5 0 R >>",
        ContentSamples.Stream("\u0000ÿÿ\u0000", "/Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceGray /BitsPerComponent 8"),
        ContentSamples.Stream("0.8 g 0 0 150 100 re f q 150 0 0 100 0 0 cm /Im0 Do Q", "/Type /XObject /Subtype /Form /BBox [0 0 150 100] /Resources << /XObject << /Im0 5 0 R >> >>"));
}
