using XRay.Pdf.Diagnostics;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Content;
using static XRay.Pdf.Tests.Images.ImageEditSamples;

namespace XRay.Pdf.Tests.Images;

/// <summary>
/// Replacing images in existing content: every resource entry of an image XObject retargeted, one placement replaced
/// under each <see cref="PdfImageFit"/>, an inline image turned into a <c>Do</c>, a placement in a shared form replaced in a copy, a
/// replacement from another document, a stale placement, and stacked duplicates. ISO 32000-2 §7.8.3, §8.9.4, §8.9.5, §8.9.7 and §8.10.1.
/// </summary>
public sealed class ImageReplaceTests
{
    [Fact]
    public void Replacing_an_image_document_wide_retargets_every_resource_entry_that_names_it()
    {
        // The page names the image twice (Im0, Im1) and paints a form whose own resources name it once more.
        using PdfDocument document = Open(
            "q 100 0 0 50 0 0 cm /Im0 Do Q q 100 0 0 50 0 100 cm /Im1 Do Q /Fm0 Do",
            "/XObject << /Im0 5 0 R /Im1 5 0 R /Fm0 6 0 R >>",
            Form());
        PdfPage page = document.Pages[0];
        PdfImage old = page.ExtractImages()[0].Image;
        PdfImage replacement = Square(document);

        Assert.Equal(3, document.ReplaceImage(old, replacement));

        IReadOnlyList<ExtractedImage> images = page.ExtractImages();
        Assert.Equal(3, images.Count);
        Assert.All(images, image => Assert.True(Same(image.Image, replacement)));

        // The old stream is untouched, so its view still reads it (ADR 0004).
        Assert.Equal((3, 1), (old.Width, old.Height));
        Assert.Equal(0, document.ReplaceImage(old, replacement));
    }

    [Theory]
    [InlineData(PdfImageFit.Stretch, 200, 100, 72, 600)]
    [InlineData(PdfImageFit.Fit, 100, 100, 122, 600)]
    [InlineData(PdfImageFit.Fill, 200, 200, 72, 550)]
    public void A_placement_is_replaced_under_its_CTM_as_the_fit_says(PdfImageFit fit, double width, double height, double x, double y)
    {
        using PdfDocument document = Open("q 200 0 0 100 72 600 cm /Im0 Do Q");
        PdfPage page = document.Pages[0];
        PdfImage replacement = Square(document);

        page.ReplaceImage(page.ExtractImages()[0], replacement, fit);

        ExtractedImage image = Assert.Single(page.ExtractImages());
        Assert.True(Same(image.Image, replacement));
        Assert.Equal([width, 0, 0, height, x, y], Entries(image.Ctm));
        string content = PageContent(document);
        Assert.Equal(fit == PdfImageFit.Fill, System.Text.RegularExpressions.Regex.IsMatch(content, @"0 0 1 1 re\s+W\s+n"));

        // The old image keeps its entry; the replacement has a new one.
        Assert.Contains("/Im1 Do", content, StringComparison.Ordinal);
        Assert.NotNull(XObject(document, page.Resources!, "Im0"));
    }

    [Fact]
    public void An_inline_image_is_replaced_by_a_Do_of_the_replacement()
    {
        using PdfDocument document = PdfDocument.Open(TestSupport.Corpus.Bytes("inline-image.pdf"));
        PdfPage page = document.Pages[0];
        ExtractedImage inline = Assert.Single(page.ExtractImages());
        Assert.True(inline.Flags.HasFlag(ExtractedImageFlags.Inline));
        PdfImage replacement = Square(document);

        page.ReplaceImage(inline, replacement);

        ExtractedImage image = Assert.Single(page.ExtractImages());
        Assert.False(image.Flags.HasFlag(ExtractedImageFlags.Inline));
        Assert.True(Same(image.Image, replacement));
        Assert.Equal(Entries(inline.Ctm), Entries(image.Ctm));
        string content = PageContent(document);
        Assert.DoesNotContain("BI", content, StringComparison.Ordinal);
        Assert.Contains("Do", content, StringComparison.Ordinal);
    }

    [Fact]
    public void A_placement_in_a_shared_form_is_replaced_in_a_copy_of_the_form()
    {
        // The form is painted twice on the page: replacing its first placement leaves the second, through the original form, as it was.
        using PdfDocument document = Open("/Fm0 Do q 1 0 0 1 300 0 cm /Fm0 Do Q", "/XObject << /Fm0 6 0 R >>", Form());
        PdfPage page = document.Pages[0];
        IReadOnlyList<ExtractedImage> before = page.ExtractImages();
        Assert.Equal(2, before.Count);
        var form = (CosStream)XObject(document, page.Resources!, "Fm0")!;
        byte[] formData = document.DecodeStream(form).ToArray();
        PdfImage replacement = Square(document);

        page.ReplaceImage(before[0], replacement);

        IReadOnlyList<ExtractedImage> after = page.ExtractImages();
        Assert.Equal(2, after.Count);
        Assert.True(Same(after[0].Image, replacement));
        Assert.True(Same(after[1].Image, before[1].Image));
        Assert.Equal(Entries(before[0].Ctm), Entries(after[0].Ctm));
        Assert.Equal(formData, document.DecodeStream(form).ToArray());
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == ContentDiagnostics.ContentFormCopied.Name);
        Assert.Matches(@"/Fm1 Do\s+q 1 0 0 1 300 0 cm /Fm0 Do Q", PageContent(document));
    }

    [Fact]
    public void A_replacement_from_another_document_is_copied_in_first()
    {
        using PdfDocument other = PdfDocument.Create();
        PdfImage foreign = Square(other);
        using PdfDocument document = Open("q 100 0 0 100 0 0 cm /Im0 Do Q");
        PdfPage page = document.Pages[0];

        page.ReplaceImage(page.ExtractImages()[0], foreign);

        PdfImage image = Assert.Single(page.ExtractImages()).Image;
        Assert.Same(document, image.Document);
        Assert.False(Same(image, foreign));
        Assert.Equal((2, 2), (image.Width, image.Height));
        using DecodedImage decoded = image.Decode()!;
        Assert.Equal(4, decoded.Geometry.Width * decoded.Geometry.Height);
    }

    [Fact]
    public void A_placement_the_content_no_longer_paints_throws()
    {
        using PdfDocument document = Open("q 100 0 0 100 0 0 cm /Im0 Do Q");
        PdfPage page = document.Pages[0];
        ExtractedImage placement = page.ExtractImages()[0];
        page.RemoveImage(placement);

        Assert.Throws<InvalidOperationException>(() => page.ReplaceImage(placement, Square(document)));
        Assert.Throws<InvalidOperationException>(() => page.RemoveImage(placement));
    }

    [Fact]
    public void A_placement_from_another_document_or_an_empty_one_is_refused()
    {
        using PdfDocument document = Open("q 100 0 0 100 0 0 cm /Im0 Do Q");
        using PdfDocument other = Open("q 100 0 0 100 0 0 cm /Im0 Do Q");
        PdfImage replacement = Square(document);

        Assert.Throws<ArgumentException>(() => document.Pages[0].ReplaceImage(other.Pages[0].ExtractImages()[0], replacement));
        Assert.Throws<ArgumentException>(() => document.Pages[0].ReplaceImage(default, replacement));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Pages[0].ReplaceImage(document.Pages[0].ExtractImages()[0], replacement, (PdfImageFit)9));
    }

    [Fact]
    public void Stacked_duplicates_are_told_apart_by_their_order()
    {
        // The same image painted twice under the same CTM, a rectangle between them.
        using PdfDocument document = Open("q 100 0 0 100 0 0 cm /Im0 Do Q 0 0 5 5 re f q 100 0 0 100 0 0 cm /Im0 Do Q");
        PdfPage page = document.Pages[0];
        IReadOnlyList<ExtractedImage> before = page.ExtractImages();
        Assert.Equal(2, before.Count);
        Assert.NotEqual(before[0], before[1]);
        PdfImage replacement = Square(document);

        page.ReplaceImage(before[1], replacement);

        IReadOnlyList<ExtractedImage> after = page.ExtractImages();
        Assert.True(Same(after[0].Image, before[0].Image));
        Assert.True(Same(after[1].Image, replacement));
        Assert.Matches(@"/Im0 Do Q 0 0 5 5 re f q 100 0 0 100 0 0 cm\s+/Im1 Do", PageContent(document));
    }

    [Fact]
    public void A_replaced_image_reads_back_after_a_save_and_the_old_stream_is_gone()
    {
        using PdfDocument document = Open("q 100 0 0 100 0 0 cm /Im0 Do Q");
        PdfPage page = document.Pages[0];
        PdfImage replacement = Square(document);
        Assert.Equal(1, document.ReplaceImage(page.ExtractImages()[0].Image, replacement));

        byte[] saved = Save(document);

        using PdfDocument reopened = PdfDocument.Open(saved);
        PdfImage image = Assert.Single(reopened.Pages[0].ExtractImages()).Image;
        Assert.Equal((2, 2), (image.Width, image.Height));
        Assert.DoesNotContain(RedactionSamples.ReachableStreams(saved), data => data.Contains("QZX", StringComparison.Ordinal));
    }

    [Fact]
    public void A_replacement_with_a_soft_mask_keeps_it()
    {
        using PdfDocument document = Open("q 100 0 0 100 0 0 cm /Im0 Do Q");
        PdfPage page = document.Pages[0];
        PdfImage replacement = document.CreateImage([10, 20, 30, 40], [0, 128, 255, 64], new PdfImageLayout(2, 2, PdfDeviceGrayColorSpace.Instance), PdfImageCompression.Flate);

        page.ReplaceImage(page.ExtractImages()[0], replacement);

        PdfImage image = Assert.Single(page.ExtractImages()).Image;
        Assert.Equal(PdfImageMaskKind.Soft, image.MaskKind);
    }
}
