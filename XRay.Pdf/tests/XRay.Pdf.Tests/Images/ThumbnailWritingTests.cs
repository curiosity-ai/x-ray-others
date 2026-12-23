using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Graphics;

namespace XRay.Pdf.Tests.Images;

/// <summary>
/// Writing a page's thumbnail image: the colour spaces §12.3.4 allows and refuses, the ignored Table 87 entries
/// stripped, replacing and removing, an image of another document copied in, and sanitizing removing what was written.
/// ISO 32000-2 §12.3.4, §7.7.3.3 (Table 31) and §8.9.5.
/// </summary>
public sealed class ThumbnailWritingTests
{
    private static readonly CosName Thumb = new("Thumb");

    [Fact]
    public void DeviceRGB_DeviceGray_and_Indexed_images_are_accepted_and_written_as_the_pages_Thumb()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        PdfImage rgb = document.CreateImage([255, 0, 0, 0, 255, 0], new PdfImageLayout(2, 1, PdfDeviceRgbColorSpace.Instance), PdfImageCompression.Flate);
        PdfImage gray = document.CreateImage([0, 128, 255], new PdfImageLayout(3, 1, PdfDeviceGrayColorSpace.Instance), PdfImageCompression.Flate);
        PdfIndexedColorSpace palette = document.CreateIndexedColorSpace(PdfDeviceRgbColorSpace.Instance, [0, 0, 0, 255, 255, 255]);
        PdfImage indexed = document.CreateImage([0, 1], new PdfImageLayout(2, 1, palette), PdfImageCompression.Flate);
        PdfIndexedColorSpace grayPalette = document.CreateIndexedColorSpace(PdfDeviceGrayColorSpace.Instance, [0, 255]);
        PdfImage indexedGray = document.CreateImage([1, 0], new PdfImageLayout(2, 1, grayPalette), PdfImageCompression.Flate);

        foreach (PdfImage image in new[] { rgb, gray, indexed, indexedGray })
        {
            page.SetThumbnail(image);

            // An image already minimal is referred to as it is.
            Assert.Equal(image.Reference, page.Dictionary[Thumb]);
            PdfImage thumbnail = document.GetImage(page.Dictionary[Thumb])!;
            Assert.Equal((image.Width, image.Height), (thumbnail.Width, thumbnail.Height));
        }
    }

    [Fact]
    public void ICCBased_CMYK_and_image_masks_are_refused_naming_the_clause_and_change_nothing()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        PdfImage icc = document.CreateImage([1, 2, 3], new PdfImageLayout(1, 1, document.CreateIccBasedColorSpace(CanvasTests.RgbProfile())), PdfImageCompression.Flate);
        PdfImage cmyk = document.CreateImage([1, 2, 3, 4], new PdfImageLayout(1, 1, PdfDeviceCmykColorSpace.Instance), PdfImageCompression.Flate);
        PdfIndexedColorSpace cmykPalette = document.CreateIndexedColorSpace(PdfDeviceCmykColorSpace.Instance, [0, 0, 0, 255]);
        PdfImage indexedCmyk = document.CreateImage([0], new PdfImageLayout(1, 1, cmykPalette), PdfImageCompression.Flate);
        CosReference maskReference = document.AddObject(new CosStream(
            new CosDictionary
            {
                [new CosName("Type")] = new CosName("XObject"),
                [new CosName("Subtype")] = new CosName("Image"),
                [new CosName("Width")] = new CosInteger(8),
                [new CosName("Height")] = new CosInteger(1),
                [new CosName("ImageMask")] = CosBoolean.True,
            },
            new byte[] { 0xAA }));
        PdfImage mask = document.GetImage(maskReference)!;

        foreach (PdfImage image in new[] { icc, cmyk, indexedCmyk, mask })
        {
            ArgumentException exception = Assert.Throws<ArgumentException>(() => page.SetThumbnail(image));
            Assert.Contains("§12.3.4", exception.Message, StringComparison.Ordinal);
            Assert.False(page.Dictionary.ContainsKey(Thumb));
        }

        Assert.Throws<ArgumentNullException>(() => page.SetThumbnail(null!));
    }

    [Fact]
    public void Entries_the_clause_says_are_ignored_are_stripped_from_a_new_stream_and_the_image_keeps_them()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        PdfImage image = document.CreateImage([10, 20, 30, 40], [255, 0, 255, 0], new PdfImageLayout(4, 1, PdfDeviceGrayColorSpace.Instance), PdfImageCompression.Flate);
        CosDictionary original = image.Dictionary;
        original[new CosName("Intent")] = new CosName("Perceptual");
        original[new CosName("Interpolate")] = CosBoolean.True;
        original[new CosName("Alternates")] = new CosArray();
        original[new CosName("Decode")] = new CosArray { new CosInteger(1), new CosInteger(0) };
        Assert.True(original.ContainsKey(new CosName("SMask")));

        page.SetThumbnail(image);

        var reference = Assert.IsType<CosReference>(page.Dictionary[Thumb]);
        Assert.NotEqual(image.Reference, reference);
        var thumbnail = Assert.IsType<CosStream>(document.Resolve(reference));
        Assert.Equal(
            ["BitsPerComponent", "ColorSpace", "Decode", "DecodeParms", "Filter", "Height", "Subtype", "Type", "Width"],
            thumbnail.Dictionary.Keys.Select(key => key.Value).Order(StringComparer.Ordinal));
        Assert.True(thumbnail.EncodedData.Span.SequenceEqual(image.Stream!.EncodedData.Span));

        // The decode array is a copy, not the image's own array.
        Assert.NotSame(original[new CosName("Decode")], thumbnail.Dictionary[new CosName("Decode")]);

        // The image keeps every entry for the places that draw it.
        Assert.True(original.ContainsKey(new CosName("SMask")));
        Assert.True(original.ContainsKey(new CosName("Intent")));

        PdfImage written = document.GetImage(reference)!;
        Assert.Equal([10, 20, 30, 40], written.Decode()!.Samples.ToArray().Take(4));
    }

    [Fact]
    public void A_thumbnail_is_replaced_and_removed_and_the_old_stream_is_left_unreferenced()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        PdfImage first = document.CreateImage([0], new PdfImageLayout(1, 1, PdfDeviceGrayColorSpace.Instance), PdfImageCompression.Flate);
        PdfImage second = document.CreateImage([255], new PdfImageLayout(1, 1, PdfDeviceGrayColorSpace.Instance), PdfImageCompression.Flate);

        Assert.False(page.RemoveThumbnail());
        page.SetThumbnail(first);
        page.SetThumbnail(second);
        Assert.Equal(second.Reference, page.Dictionary[Thumb]);

        Assert.True(page.RemoveThumbnail());
        Assert.False(page.Dictionary.ContainsKey(Thumb));
        Assert.False(page.RemoveThumbnail());

        using var saved = new MemoryStream();
        document.Save(saved);
        using PdfDocument reopened = PdfDocument.Open(saved.ToArray());
        Assert.False(reopened.Pages[0].Dictionary.ContainsKey(Thumb));
    }

    [Fact]
    public void An_image_of_another_document_is_copied_in_with_only_the_significant_entries()
    {
        using PdfDocument source = PdfDocument.Create();
        PdfIndexedColorSpace palette = source.CreateIndexedColorSpace(PdfDeviceRgbColorSpace.Instance, [255, 0, 0, 0, 0, 255]);
        PdfImage image = source.CreateImage([0, 1, 1, 0], new PdfImageLayout(2, 2, palette), PdfImageCompression.Flate);
        image.Dictionary[new CosName("Interpolate")] = CosBoolean.True;

        using PdfDocument target = PdfDocument.Create();
        PdfPage page = target.Pages[0];
        page.SetThumbnail(image);

        var reference = Assert.IsType<CosReference>(page.Dictionary[Thumb]);
        PdfImage copy = target.GetImage(reference)!;
        Assert.Same(target, copy.Document);
        Assert.False(copy.Dictionary.ContainsKey(new CosName("Interpolate")));
        PdfIndexedColorSpace space = Assert.IsType<PdfIndexedColorSpace>(copy.ColorSpace);
        Assert.Equal(PdfColorSpaceFamily.DeviceRgb, space.Base.Family);
        Assert.Equal((2, 2), (copy.Width, copy.Height));
        Assert.Equal([0, 1, 1, 0], copy.Decode()!.Samples.ToArray().Take(4));

        using var saved = new MemoryStream();
        target.Save(saved);
        using PdfDocument reopened = PdfDocument.Open(saved.ToArray());
        PdfImage read = reopened.GetImage(reopened.Pages[0].Dictionary[Thumb])!;
        Assert.Equal((2, 2), (read.Width, read.Height));
        Assert.IsType<PdfIndexedColorSpace>(read.ColorSpace);
    }

    [Fact]
    public void Sanitizing_removes_a_thumbnail_written_by_SetThumbnail_unless_asked_to_keep_it()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        PdfImage image = document.CreateImage([0], new PdfImageLayout(1, 1, PdfDeviceGrayColorSpace.Instance), PdfImageCompression.Flate);

        page.SetThumbnail(image);
        document.Sanitize(new PdfSanitizeOptions().WithRemoveThumbnails(false));
        Assert.True(page.Dictionary.ContainsKey(Thumb));

        document.Sanitize();
        Assert.False(page.Dictionary.ContainsKey(Thumb));
    }
}
