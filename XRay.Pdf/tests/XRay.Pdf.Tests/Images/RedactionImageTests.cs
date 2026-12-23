using XRay.Pdf.Annotations;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Content;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Images;

/// <summary>
/// Applying redaction to images: an image wholly inside an area is removed; one an area covers in part keeps its other
/// samples, and its covered samples, and those of its soft mask or explicit mask, are set to the fill (ISO 32000-2 §8.9.4, §8.9.5,
/// §8.9.6, §11.6.5.2, §12.5.6.23).
/// </summary>
public sealed class RedactionImageTests
{
    private const string Image = "/Type /XObject /Subtype /Image ";

    private static readonly PdfRedactionOptions NoFill = new PdfRedactionOptions().WithFillColor(null);

    [Fact]
    public void An_image_wholly_inside_an_area_is_removed()
    {
        using PdfDocument document = OpenWithImage("q 100 0 0 50 100 100 cm /Im0 Do Q", Gray("ABCD", 2, 2));
        PdfPage page = document.Pages[0];

        PdfRedactionResult result = page.Redact([RedactionSamples.Area(90, 90, 210, 160)]);

        Assert.Equal(1, result.ImagesChanged);
        Assert.Empty(page.ExtractImages());
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void A_partly_covered_image_keeps_its_other_samples_and_blanks_the_covered_ones()
    {
        using PdfDocument document = OpenWithImage("q 100 0 0 50 100 100 cm /Im0 Do Q", Gray("ABCDEFGH", 4, 2));
        PdfPage page = document.Pages[0];

        PdfRedactionResult result = page.Redact([RedactionSamples.Area(90, 90, 150, 160)]);

        Assert.Equal(1, result.ImagesChanged);
        Assert.Empty(result.Diagnostics);
        ExtractedImage placed = Assert.Single(page.ExtractImages());
        Assert.Equal(new byte[] { 0, 0, (byte)'C', (byte)'D', 0, 0, (byte)'G', (byte)'H' }, Samples(placed.Image));
        Assert.Equal(new CosName("Rd1"), placed.Name);
        Assert.Contains("/Rd1 Do", RedactionSamples.Content(document, page), StringComparison.Ordinal);
    }

    [Fact]
    public void A_sample_the_area_covers_in_part_is_blanked_and_one_it_only_touches_is_kept()
    {
        using PdfDocument document = OpenWithImage("q 100 0 0 50 100 100 cm /Im0 Do Q", Gray("ABCD", 4, 1));
        PdfPage page = document.Pages[0];

        // Column 1 spans 125 to 150: the area covers part of it, and only touches column 2 at 150.
        page.Redact([RedactionSamples.Area(130, 90, 150, 160)]);

        Assert.Equal(new byte[] { (byte)'A', 0, (byte)'C', (byte)'D' }, Samples(Assert.Single(page.ExtractImages()).Image));
    }

    [Fact]
    public void A_rotated_image_is_blanked_in_its_own_sample_space()
    {
        // 90 degrees: the unit square's bottom row (y 0 to 0.5) lands at page x 150 to 200.
        using PdfDocument document = OpenWithImage("q 0 100 -100 0 200 100 cm /Im0 Do Q", Gray("ABCD", 2, 2));
        PdfPage page = document.Pages[0];

        page.Redact([RedactionSamples.Area(150, 90, 210, 210)]);

        Assert.Equal(new byte[] { (byte)'A', (byte)'B', 0, 0 }, Samples(Assert.Single(page.ExtractImages()).Image));
    }

    [Fact]
    public void A_skewed_image_blanks_every_sample_an_area_meets()
    {
        // The unit square becomes a parallelogram leaning right by 100: the area over its top-right corner meets one sample.
        using PdfDocument document = OpenWithImage("q 100 0 100 100 100 100 cm /Im0 Do Q", Gray("ABCD", 2, 2));
        PdfPage page = document.Pages[0];

        page.Redact([RedactionSamples.Area(280, 180, 320, 220)]);

        Assert.Equal(new byte[] { (byte)'A', 0, (byte)'C', (byte)'D' }, Samples(Assert.Single(page.ExtractImages()).Image));
    }

    [Fact]
    public void Without_a_fill_the_covered_samples_become_white()
    {
        using PdfDocument document = OpenWithImage("q 100 0 0 50 100 100 cm /Im0 Do Q", Rgb("ABCDEF", 2, 1));
        PdfPage page = document.Pages[0];

        page.Redact([RedactionSamples.Area(90, 90, 150, 160)], NoFill);

        Assert.Equal(new byte[] { 255, 255, 255, (byte)'D', (byte)'E', (byte)'F' }, Samples(Assert.Single(page.ExtractImages()).Image));
    }

    [Fact]
    public void The_fill_is_converted_to_the_image_color_space_through_its_Decode_array()
    {
        using PdfDocument document = OpenWithImage(
            "q 100 0 0 50 100 100 cm /Im0 Do Q",
            ContentSamples.Stream("ABCDEFGH", Image + "/Width 2 /Height 1 /ColorSpace /DeviceCMYK /BitsPerComponent 8 /Decode [1 0 1 0 1 0 1 0]"));
        PdfPage page = document.Pages[0];

        page.Redact([RedactionSamples.Area(90, 90, 150, 160)], new PdfRedactionOptions().WithFillColor(new PdfDeviceColor(1, 0, 0)));

        // Red is C 0, M 1, Y 1, K 0; the inverted Decode array stores 255 - value.
        Assert.Equal(new byte[] { 255, 0, 0, 255, (byte)'E', (byte)'F', (byte)'G', (byte)'H' }, Samples(Assert.Single(page.ExtractImages()).Image));
    }

    [Fact]
    public void An_indexed_image_takes_the_nearest_table_entry()
    {
        using PdfDocument document = OpenWithImage(
            "q 100 0 0 50 100 100 cm /Im0 Do Q",
            ContentSamples.Stream("\u0000\u0000", Image + "/Width 2 /Height 1 /BitsPerComponent 8 /ColorSpace [/Indexed /DeviceRGB 2 <FF0000 101010 FFFFFF>]"));
        PdfPage page = document.Pages[0];

        page.Redact([RedactionSamples.Area(90, 90, 150, 160)]);

        Assert.Equal(new byte[] { 1, 0 }, Samples(Assert.Single(page.ExtractImages()).Image));
    }

    [Fact]
    public void One_bit_samples_are_blanked_in_place()
    {
        // 16 samples of 1 bit, all 1 (white); the left half becomes 0 (black).
        using PdfDocument document = OpenWithImage("q 160 0 0 10 100 100 cm /Im0 Do Q", ContentSamples.Stream("ÿÿ", Image + "/Width 16 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 1"));
        PdfPage page = document.Pages[0];

        page.Redact([RedactionSamples.Area(90, 90, 180, 120)]);

        Assert.Equal(new byte[] { 0x00, 0xFF }, Samples(Assert.Single(page.ExtractImages()).Image));
    }

    [Fact]
    public void A_soft_mask_is_blanked_with_its_image()
    {
        using PdfDocument document = OpenWithImage(
            "q 100 0 0 50 100 100 cm /Im0 Do Q",
            ContentSamples.Stream("ABCDEF", Image + "/Width 2 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /SMask 7 0 R"),
            ContentSamples.Stream("@\u0080", Image + "/Width 2 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8"));
        PdfPage page = document.Pages[0];

        page.Redact([RedactionSamples.Area(90, 90, 150, 160)]);
        PdfImage image = Assert.Single(page.ExtractImages()).Image;

        Assert.Equal(new byte[] { 0, 0, 0, (byte)'D', (byte)'E', (byte)'F' }, Samples(image));
        Assert.Equal(PdfImageMaskKind.Soft, image.MaskKind);
        Assert.Equal(new byte[] { 255, 0x80 }, Samples(image.Mask!));
        Assert.NotEqual(7, ((CosReference)image.Dictionary[ImageNames.SMask]).ObjectNumber);
    }

    [Fact]
    public void Without_a_fill_a_soft_mask_makes_the_covered_samples_transparent()
    {
        using PdfDocument document = OpenWithImage(
            "q 100 0 0 50 100 100 cm /Im0 Do Q",
            ContentSamples.Stream("AB", Image + "/Width 2 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /SMask 7 0 R"),
            ContentSamples.Stream("@\u0080", Image + "/Width 2 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8"));
        PdfPage page = document.Pages[0];

        page.Redact([RedactionSamples.Area(90, 90, 150, 160)], NoFill);

        Assert.Equal(new byte[] { 0, 0x80 }, Samples(Assert.Single(page.ExtractImages()).Image.Mask!));
    }

    [Fact]
    public void An_explicit_mask_of_another_size_is_blanked_over_the_same_part_of_the_unit_square()
    {
        // The mask is 8 x 1: its left half (0x0F has its four left samples painted) maps onto the image's left sample.
        using PdfDocument document = OpenWithImage(
            "q 100 0 0 50 100 100 cm /Im0 Do Q",
            ContentSamples.Stream("AB", Image + "/Width 2 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Mask 7 0 R"),
            ContentSamples.Stream("\u000F", Image + "/Width 8 /Height 1 /ImageMask true /BitsPerComponent 1"));
        PdfPage page = document.Pages[0];

        page.Redact([RedactionSamples.Area(90, 90, 150, 160)], NoFill);
        PdfImage image = Assert.Single(page.ExtractImages()).Image;

        Assert.Equal(PdfImageMaskKind.Explicit, image.MaskKind);
        Assert.Equal(new byte[] { 255, (byte)'B' }, Samples(image));
        Assert.Equal(new byte[] { 0xFF }, Samples(image.Mask!));
    }

    [Fact]
    public void A_stencil_mask_has_its_covered_samples_masked_out()
    {
        using PdfDocument document = OpenWithImage(
            "q 80 0 0 10 100 100 cm /Im0 Do Q",
            ContentSamples.Stream("\u0000", Image + "/Width 8 /Height 1 /ImageMask true /BitsPerComponent 1"));
        PdfPage page = document.Pages[0];

        page.Redact([RedactionSamples.Area(90, 90, 140, 120)]);

        Assert.Equal(new byte[] { 0xF0 }, Samples(Assert.Single(page.ExtractImages()).Image));
    }

    [Fact]
    public void An_inline_image_is_blanked_in_place()
    {
        using PdfDocument document = RedactionSamples.Open("q 100 0 0 50 100 100 cm BI /W 2 /H 1 /CS /G /BPC 8 ID AB EI Q 1 0 0 1 0 0 cm");
        PdfPage page = document.Pages[0];

        PdfRedactionResult result = page.Redact([RedactionSamples.Area(90, 90, 150, 160)]);

        Assert.Equal(1, result.ImagesChanged);
        ExtractedImage placed = Assert.Single(page.ExtractImages());
        Assert.True(placed.Image.IsInline);
        Assert.Equal(new byte[] { 0, (byte)'B' }, Samples(placed.Image));
        string content = RedactionSamples.Content(document, page);
        Assert.Contains("/F [/AHx /Fl]", content, StringComparison.Ordinal);
        Assert.Contains("EI\n Q 1 0 0 1 0 0 cm", content, StringComparison.Ordinal);
    }

    /// <summary>
    /// An inline DCT image whose dictionary gives another height than its frame header (the <c>redact</c> fuzz findings of run
    /// 48393781921): its samples are decoded at the data's size, so the rewritten image says that size, and the blanked rows stay
    /// under the area instead of being stretched over the dictionary's height.
    /// </summary>
    [Fact]
    public void An_inline_image_whose_data_has_another_size_than_its_dictionary_is_written_at_the_data_size()
    {
        string jpeg;
        using (PdfDocument source = PdfDocument.Create())
        {
            byte[] gray = new byte[4 * 4];
            gray.AsSpan().Fill(200);
            PdfImage created = source.CreateImage(gray, new PdfImageLayout(4, 4, PdfDeviceGrayColorSpace.Instance), PdfImageCompression.Dct);
            jpeg = Convert.ToHexString(((CosStream)source.Resolve(created.Reference!)).EncodedData.Span);
        }

        using PdfDocument document = RedactionSamples.Open($"q 100 0 0 100 100 100 cm BI /W 4 /H 8 /CS /G /BPC 8 /F [/AHx /DCT] ID {jpeg}> EI Q");
        PdfPage page = document.Pages[0];

        // The top half of the image: rows 0 and 1 of the four the data holds.
        PdfRedactionResult result = page.Redact([RedactionSamples.Area(90, 150, 210, 210)]);

        Assert.Equal(1, result.ImagesChanged);
        PdfImage image = Assert.Single(page.ExtractImages()).Image;
        Assert.Equal((4, 4), (image.Width, image.Height));
        byte[] samples = Samples(image);
        Assert.Equal(16, samples.Length);
        for (int index = 0; index < samples.Length; index++)
        {
            Assert.True(index < 8 ? samples[index] == 0 : samples[index] > 150, $"Sample {index} is {samples[index]}.");
        }
    }

    [Fact]
    public void A_DCT_image_is_encoded_again_with_DCT()
    {
        using PdfDocument document = RedactionSamples.Open("q 160 0 0 160 100 100 cm /Im0 Do Q", "/XObject << >>");
        byte[] gray = new byte[16 * 16];
        gray.AsSpan().Fill(200);
        PdfImage jpeg = document.CreateImage(gray, new PdfImageLayout(16, 16, PdfDeviceGrayColorSpace.Instance), PdfImageCompression.Dct);
        ((CosDictionary)document.Resolve(document.Pages[0].Resources![new CosName("XObject")]))[new CosName("Im0")] = jpeg.Reference!;
        PdfPage page = document.Pages[0];

        page.Redact([RedactionSamples.Area(90, 90, 180, 270)]);
        PdfImage image = Assert.Single(page.ExtractImages()).Image;

        Assert.Equal(FilterNames.DctDecode, image.Dictionary[ImageNames.Filter]);
        byte[] samples = Samples(image);
        for (int row = 0; row < 16; row++)
        {
            for (int column = 0; column < 16; column++)
            {
                // DCT is lossy and rings at the new edge: the covered half is dark, the other half keeps its gray.
                byte sample = samples[(row * 16) + column];
                Assert.True(column < 8 ? sample < 48 : sample > 152, $"Sample ({column}, {row}) is {sample}.");
            }
        }
    }

    [Fact]
    public void An_image_in_a_form_is_blanked_in_the_form_copy()
    {
        using PdfDocument document = OpenWithImage(
            "/Fm0 Do",
            Gray("ABCD", 4, 1),
            ContentSamples.Stream("q 100 0 0 50 100 100 cm /Im0 Do Q", "/Type /XObject /Subtype /Form /BBox [0 0 612 792] /Resources << /XObject << /Im0 6 0 R >> >>"),
            resources: "/XObject << /Im0 6 0 R /Fm0 7 0 R >>");
        PdfPage page = document.Pages[0];

        page.Redact([RedactionSamples.Area(90, 90, 150, 160)]);

        Assert.Equal(new byte[] { 0, 0, (byte)'C', (byte)'D' }, Samples(Assert.Single(page.ExtractImages()).Image));
        Assert.Equal("ABCD", System.Text.Encoding.Latin1.GetString(document.DecodeStream((CosStream)document.Resolve(new CosReference(6, 0))).Span));
    }

    [Fact]
    public void An_image_that_cannot_be_decoded_is_removed_whole_with_a_warning()
    {
        using PdfDocument document = OpenWithImage(
            "q 100 0 0 50 100 100 cm /Im0 Do Q",
            ContentSamples.Stream("ABCD", Image + "/Width 2 /Height 2 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /NoSuchDecode"));
        PdfPage page = document.Pages[0];

        PdfRedactionResult result = page.Redact([RedactionSamples.Area(90, 90, 150, 160)]);

        Assert.Equal(1, result.ImagesChanged);
        Assert.Empty(page.ExtractImages());
        Diagnostic warning = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Kind == RedactionDiagnostics.RedactionImageRemovedWhole);
        Assert.Contains("cannot be decoded", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Under_RemoveImage_a_partly_covered_image_is_removed()
    {
        using PdfDocument document = OpenWithImage("q 100 0 0 50 100 100 cm /Im0 Do Q", Gray("ABCD", 2, 2));
        PdfPage page = document.Pages[0];

        PdfRedactionResult result = page.Redact([RedactionSamples.Area(90, 90, 150, 160)], new PdfRedactionOptions().WithImageMode(PdfRedactionImageMode.RemoveImage));

        Assert.Equal(1, result.ImagesChanged);
        Assert.Empty(page.ExtractImages());
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void The_original_samples_are_gone_from_the_saved_file_and_the_others_survive()
    {
        using PdfDocument document = OpenWithImage("q 120 0 0 10 100 100 cm /Im0 Do Q", Gray("SecretPixels", 12, 1));
        PdfPage page = document.Pages[0];

        PdfRedactionResult result = page.Redact([RedactionSamples.Area(90, 90, 160, 120)]);
        byte[] saved = RedactionSamples.Save(document, result);

        RedactionSamples.AssertGone(saved, "Secret");
        Assert.Contains(RedactionSamples.ReachableStreams(saved), stream => stream.Contains("\0\0\0\0\0\0Pixels", StringComparison.Ordinal));
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal("\0\0\0\0\0\0Pixels"u8.ToArray(), Samples(Assert.Single(reopened.Pages[0].ExtractImages()).Image));
    }

    [Fact]
    public void A_redact_annotation_over_part_of_an_image_blanks_it()
    {
        using PdfDocument document = OpenWithImage("q 100 0 0 50 100 100 cm /Im0 Do Q", Gray("ABCD", 4, 1));
        PdfPage page = document.Pages[0];
        page.AddRedactAnnotation(new PdfRectangle(90, 90, 150, 160));

        PdfRedactionResult result = document.Redact();

        Assert.Equal(1, result.ImagesChanged);
        Assert.Equal(new byte[] { 0, 0, (byte)'C', (byte)'D' }, Samples(Assert.Single(page.ExtractImages()).Image));
    }

    [Fact]
    public void Each_annotation_blanks_its_samples_with_its_own_interior_color()
    {
        using PdfDocument document = OpenWithImage("q 100 0 0 50 100 100 cm /Im0 Do Q", Rgb("ABCDEFGHIJKL", 4, 1));
        PdfPage page = document.Pages[0];
        page.AddRedactAnnotation(new PdfRectangle(90, 90, 120, 160), new PdfRedactionOptions().WithFillColor(new PdfDeviceColor(1, 0, 0)));
        page.AddRedactAnnotation(new PdfRectangle(180, 90, 210, 160), new PdfRedactionOptions().WithFillColor(null));

        document.Redact();

        Assert.Equal(
            new byte[] { 255, 0, 0, (byte)'D', (byte)'E', (byte)'F', (byte)'G', (byte)'H', (byte)'I', 255, 255, 255 },
            Samples(Assert.Single(page.ExtractImages()).Image));
    }

    private static PdfDocument OpenWithImage(string content, string image, string? other = null, string resources = "/XObject << /Im0 6 0 R >>") =>
        other is null ? RedactionSamples.Open(content, resources, image) : RedactionSamples.Open(content, resources, image, other);

    private static string Gray(string data, int width, int height) =>
        ContentSamples.Stream(data, Image + $"/Width {width} /Height {height} /ColorSpace /DeviceGray /BitsPerComponent 8");

    private static string Rgb(string data, int width, int height) =>
        ContentSamples.Stream(data, Image + $"/Width {width} /Height {height} /ColorSpace /DeviceRGB /BitsPerComponent 8");

    private static byte[] Samples(PdfImage image)
    {
        using DecodedImage decoded = image.Decode()!;
        return decoded.Samples.ToArray();
    }
}
