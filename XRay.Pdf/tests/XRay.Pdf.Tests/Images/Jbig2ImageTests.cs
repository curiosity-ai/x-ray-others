using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Images;

/// <summary>
/// JBIG2 images through <see cref="PdfImage.Decode"/> and <see cref="PdfDocument.DecodeStream(CosStream)"/>: the default filter,
/// JBIG2Globals resolved through the document, PDF polarity for gray images and image masks. ISO 32000-2 §7.4.7, §8.9.5.2, §8.9.6.2.
/// </summary>
public sealed class Jbig2ImageTests
{
    [Theory]
    [InlineData("jbig2-generic.pdf", false)]
    [InlineData("jbig2-generic-mmr.pdf", true)]
    public void A_corpus_JBIG2_image_decodes_to_the_bitmap_it_was_generated_from(string file, bool stencil)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(file));
        PdfImage image = document.Pages[0].GetImage("Im0")!;
        byte[] expected = Jbig2Encoder.PackPdf(CcittEncoder.SampleBitmap(150, 48), 150);

        using DecodedImage decoded = image.Decode()!;
        byte[] bytes = document.DecodeStream(image.Stream!).ToArray();

        Assert.Equal((150, 48, 1, 1, false), (decoded.Geometry.Width, decoded.Geometry.Height, decoded.Geometry.Components, decoded.Geometry.BitsPerComponent, decoded.SamplesInverted));
        Assert.Equal(expected, decoded.Samples.ToArray());
        Assert.Equal(expected, bytes);
        Assert.Equal(stencil, image.IsImageMask);
        Assert.False(image.CreateDecodeMap(decoded).IsInverted);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void The_Annex_H_pages_decode_through_one_shared_JBIG2Globals_stream()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("jbig2-annex-h.pdf"));
        PdfPage page = document.Pages[0];
        string[] expected = [Jbig2Samples.AnnexHPageSha256, Jbig2Samples.AnnexHPageSha256, Jbig2Samples.AnnexHPage3Sha256];

        for (int i = 0; i < 3; i++)
        {
            PdfImage image = page.GetImage("Im" + i)!;
            using DecodedImage decoded = image.Decode()!;
            byte[] bytes = document.DecodeStream(image.Stream!).ToArray();

            Assert.Equal(expected[i], Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(decoded.Samples)));
            Assert.Equal(expected[i], Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
        }

        Assert.Empty(document.Diagnostics);
    }
}
