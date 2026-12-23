using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Images;

/// <summary>
/// Mixed raster content compression of scanned pages: a full-page scan becomes a JPEG background, a JPEG foreground
/// and a Group 4 text mask that follows the text to within a pixel; the file shrinks; what cannot or should not be split is kept with
/// a reason. ISO 32000-2 §8.9.6.2, §8.9.6.3, §8.10.1, §7.4.6 and §7.4.8.
/// </summary>
public sealed class MrcCompressionTests
{
    // A 4 x 3 inch page scanned at 150 dpi.
    private const int Width = 600;
    private const int Height = 450;
    private static readonly PdfRectangle PageBox = new(0, 0, 288, 216);

    public static TheoryData<int> Components => new() { 1, 3 };

    [Theory]
    [MemberData(nameof(Components))]
    public void A_synthetic_scan_becomes_three_layers_and_is_smaller(int components)
    {
        using PdfDocument document = ScanDocument(components, out PdfImage scan);
        byte[] before = Save(document);

        Assert.Equal(1, document.Pages[1].CompressScannedImages());

        byte[] after = Save(document);
        Assert.True(after.Length * 3 < before.Length, $"{after.Length} bytes after, {before.Length} before.");
        using PdfDocument reopened = PdfDocument.Open(after);
        IReadOnlyList<ExtractedImage> images = reopened.Pages[1].ExtractImages();
        Assert.Equal(2, images.Count);
        PdfImage background = images[0].Image;
        PdfImage foreground = images[1].Image;
        Assert.Equal(PdfImageMaskKind.None, background.MaskKind);
        Assert.Equal(FilterNames.DctDecode, background.Dictionary[FilterNames.Filter]);
        Assert.Equal((400, 300), (background.Width, background.Height));
        Assert.Equal(components, background.ColorSpace!.ComponentCount);
        Assert.Equal(FilterNames.DctDecode, foreground.Dictionary[FilterNames.Filter]);
        Assert.Equal(PdfImageMaskKind.Explicit, foreground.MaskKind);
        PdfImage mask = foreground.Mask!;
        Assert.True(mask.IsImageMask);
        Assert.Equal(FilterNames.CcittFaxDecode, mask.Dictionary[FilterNames.Filter]);
        Assert.Equal((Width, Height), (mask.Width, mask.Height));
        Assert.Equal(images[0].Ctm, images[1].Ctm);
        Assert.Equal(Width, scan.Width);
    }

    [Fact]
    public void The_text_mask_follows_the_text_to_within_a_pixel()
    {
        using PdfDocument document = ScanDocument(3, out _);
        document.Pages[1].CompressScannedImages();

        PdfImage mask = document.Pages[1].ExtractImages()[1].Image.Mask!;
        using DecodedImage decoded = mask.Decode()!;
        bool[] truth = ScanSamples.TextBitmap(Width, Height);
        int textPixels = truth.Count(static pixel => pixel);
        int wrong = 0;
        for (int y = 0; y < Height; y++)
        {
            ReadOnlySpan<byte> row = decoded.GetRow(y);
            for (int x = 0; x < Width; x++)
            {
                // §8.9.6.2: with the default Decode [0 1], a 0 sample is painted (text).
                bool bit = (row[x >> 3] & (0x80 >> (x & 7))) != 0;
                bool text = bit == decoded.SamplesInverted;
                if (text == truth[(y * Width) + x])
                {
                    continue;
                }

                wrong++;
                Assert.True(HasNeighbor(truth, x, y, text), $"The mask is wrong at ({x}, {y}), more than a pixel from any edge of the text.");
            }
        }

        Assert.True(wrong < textPixels / 50, $"{wrong} pixels of {textPixels} text pixels are off.");
    }

    [Fact]
    public void An_image_shown_on_two_pages_is_replaced_once_for_both_and_the_content_is_not_edited()
    {
        using PdfDocument document = ScanDocument(3, out PdfImage scan);
        PdfPage second = document.Pages.Add(PageBox);
        using (PdfCanvas canvas = second.CreateCanvas())
        {
            canvas.DrawImage(scan, 0, 0, PageBox.Width, PageBox.Height);
        }

        byte[] content = document.DecodeStream((CosStream)document.Resolve(document.Pages[1].Dictionary[KnownNames.Contents])).ToArray();

        Assert.Equal(1, document.Pages[1].CompressScannedImages());

        Assert.Equal(content, document.DecodeStream((CosStream)document.Resolve(document.Pages[1].Dictionary[KnownNames.Contents])).ToArray());
        PdfImage first = document.Pages[1].ExtractImages()[1].Image;
        PdfImage other = document.Pages[2].ExtractImages()[1].Image;
        Assert.Same(first.Stream, other.Stream);
        Assert.Equal(0, second.CompressScannedImages());
    }

    [Fact]
    public void An_image_with_a_soft_mask_is_kept_with_an_information_diagnostic()
    {
        using PdfDocument document = PdfDocument.Create();
        (byte[] samples, _) = ScanSamples.Scan(Width, Height, 3);
        PdfImage image = document.CreateImage(samples, new byte[Width * Height], new PdfImageLayout(Width, Height, PdfDeviceRgbColorSpace.Instance), PdfImageCompression.Flate);
        Paint(document, image);

        Assert.Equal(0, document.Pages[1].CompressScannedImages());

        Assert.Same(image.Stream, document.Pages[1].ExtractImages()[0].Image.Stream);
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == ImageDiagnostics.MrcCompressionSkipped.Name
            && diagnostic.Severity == DiagnosticSeverity.Information && diagnostic.Message.Contains("mask", StringComparison.Ordinal));
    }

    [Fact]
    public void An_image_covering_less_than_80_percent_of_the_crop_box_is_not_a_candidate()
    {
        using PdfDocument document = PdfDocument.Create();
        (byte[] samples, _) = ScanSamples.Scan(Width, Height, 3);
        PdfImage image = document.CreateImage(samples, new PdfImageLayout(Width, Height, PdfDeviceRgbColorSpace.Instance), PdfImageCompression.Flate);
        PdfPage page = document.Pages.Add(PageBox);
        using (PdfCanvas canvas = page.CreateCanvas())
        {
            canvas.DrawImage(image, 0, 0, PageBox.Width * 0.85, PageBox.Height * 0.85);
        }

        Assert.Equal(0, page.CompressScannedImages());

        Assert.DoesNotContain(document.Diagnostics, static diagnostic => diagnostic.Code == ImageDiagnostics.MrcCompressionSkipped.Name);
    }

    [Fact]
    public void A_bitonal_or_indexed_image_is_kept()
    {
        using PdfDocument document = PdfDocument.Create();
        byte[] bits = new byte[(Width + 7) / 8 * Height];
        PdfImage bitonal = document.CreateImage(bits, new PdfImageLayout(Width, Height, PdfDeviceGrayColorSpace.Instance, 1), PdfImageCompression.Flate);
        PdfIndexedColorSpace palette = document.CreateIndexedColorSpace(PdfDeviceRgbColorSpace.Instance, [255, 255, 255, 0, 0, 0]);
        PdfImage indexed = document.CreateImage(new byte[Width * Height], new PdfImageLayout(Width, Height, palette), PdfImageCompression.Flate);
        Paint(document, bitonal);
        Paint(document, indexed);

        Assert.Equal(0, document.Pages[1].CompressScannedImages());
        Assert.Equal(0, document.Pages[2].CompressScannedImages());

        Assert.Equal(2, document.Diagnostics.Count(static diagnostic => diagnostic.Code == ImageDiagnostics.MrcCompressionSkipped.Name));
    }

    [Fact]
    public void A_page_without_text_is_kept()
    {
        using PdfDocument document = PdfDocument.Create();
        byte[] samples = new byte[Width * Height * 3];
        Array.Fill(samples, (byte)230);
        Paint(document, document.CreateImage(samples, new PdfImageLayout(Width, Height, PdfDeviceRgbColorSpace.Instance), PdfImageCompression.Flate));

        Assert.Equal(0, document.Pages[1].CompressScannedImages());

        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == ImageDiagnostics.MrcCompressionSkipped.Name
            && diagnostic.Message.Contains("no text", StringComparison.Ordinal));
    }

    [Fact]
    public void Layers_that_would_not_be_smaller_leave_the_image_as_it_is()
    {
        using PdfDocument document = PdfDocument.Create();
        (byte[] samples, _) = ScanSamples.Scan(Width, Height, 3, noise: 0);
        PdfImage image = document.CreateImage(samples, new PdfImageLayout(Width, Height, PdfDeviceRgbColorSpace.Instance), PdfImageCompression.Flate);
        Paint(document, image);
        var options = new PdfMrcOptions().WithBackgroundResolution(150).WithBackgroundJpegQuality(100);

        Assert.Equal(0, document.Pages[1].CompressScannedImages(options));

        Assert.Same(image.Stream, document.Pages[1].ExtractImages()[0].Image.Stream);
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == ImageDiagnostics.MrcCompressionSkipped.Name
            && diagnostic.Message.Contains("would not be smaller", StringComparison.Ordinal));
    }

    [Fact]
    public void An_image_that_fails_to_decode_leaves_the_page_unchanged()
    {
        using PdfDocument document = PdfDocument.Create();
        (byte[] samples, _) = ScanSamples.Scan(Width, Height, 3);
        PdfImage image = document.CreateImage(samples, new PdfImageLayout(Width, Height, PdfDeviceRgbColorSpace.Instance), PdfImageCompression.Flate);
        image.Stream!.EncodedData = "not deflate data at all"u8.ToArray();
        Paint(document, image);

        Assert.Equal(0, document.Pages[1].CompressScannedImages());

        Assert.Same(image.Stream, document.Pages[1].ExtractImages()[0].Image.Stream);
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == ImageDiagnostics.MrcCompressionSkipped.Name);
    }

    [Fact]
    public void A_scan_above_the_mask_resolution_is_reduced_first()
    {
        using PdfDocument document = ScanDocument(1, out _);

        Assert.Equal(1, document.Pages[1].CompressScannedImages(new PdfMrcOptions().WithMaskResolution(100).WithBackgroundResolution(50)));

        IReadOnlyList<ExtractedImage> images = document.Pages[1].ExtractImages();
        Assert.Equal((200, 150), (images[0].Image.Width, images[0].Image.Height));
        Assert.Equal((400, 300), (images[1].Image.Mask!.Width, images[1].Image.Mask!.Height));
    }

    [Theory]
    [InlineData(1, 1, 1, 1, 1)]
    [InlineData(7, 3, 3, 2, 1)]
    [InlineData(33, 17, 1, 5, 9)]
    [InlineData(250, 9, 3, 250, 1)]
    public void The_segmenter_takes_any_size_and_any_samples(int width, int height, int components, int layerWidth, int layerHeight)
    {
        byte[] samples = new byte[width * height * components];
        uint state = (uint)((width * 31) + height);
        for (int i = 0; i < samples.Length; i++)
        {
            state = (state * 1664525) + 1013904223;
            samples[i] = (byte)(state >> 24);
        }

        byte[] mask = new byte[MrcSegmenter.MaskStride(width) * height];
        byte[] background = new byte[layerWidth * layerHeight * components];
        byte[] foreground = new byte[layerWidth * layerHeight * components];

        long text = MrcSegmenter.Segment(samples, width, height, components, 16, 1, layerWidth, layerHeight, mask, background, foreground);

        long cleared = 0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                cleared += (mask[(y * MrcSegmenter.MaskStride(width)) + (x >> 3)] & (0x80 >> (x & 7))) == 0 ? 1 : 0;
            }
        }

        Assert.Equal(text, cleared);
        Assert.Throws<ArgumentException>(() => MrcSegmenter.Segment(samples, width, height, components, 16, 1, width + 1, layerHeight, mask, background, foreground));
    }

    [Fact]
    public void The_options_check_their_values_and_chain()
    {
        var options = new PdfMrcOptions();

        Assert.Equal((300, 100, 50), (options.MaskResolution, options.BackgroundResolution, options.BackgroundJpegQuality));
        Assert.Same(options, options.WithMaskResolution(400).WithBackgroundResolution(75).WithBackgroundJpegQuality(30));
        Assert.Equal((400, 75, 30), (options.MaskResolution, options.BackgroundResolution, options.BackgroundJpegQuality));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WithMaskResolution(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WithBackgroundResolution(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WithBackgroundJpegQuality(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WithBackgroundJpegQuality(101));
    }

    private static PdfDocument ScanDocument(int components, out PdfImage image)
    {
        PdfDocument document = PdfDocument.Create();
        (byte[] samples, _) = ScanSamples.Scan(Width, Height, components);
        PdfColorSpace space = components == 1 ? PdfDeviceGrayColorSpace.Instance : PdfDeviceRgbColorSpace.Instance;
        image = document.CreateImage(samples, new PdfImageLayout(Width, Height, space), PdfImageCompression.Flate);
        Paint(document, image);
        return document;
    }

    /// <summary>Adds a 4 x 3 inch page that the image covers.</summary>
    private static void Paint(PdfDocument document, PdfImage image)
    {
        PdfPage page = document.Pages.Add(PageBox);
        using PdfCanvas canvas = page.CreateCanvas();
        canvas.DrawImage(image, 0, 0, PageBox.Width, PageBox.Height);
    }

    private static byte[] Save(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream, new PdfSaveOptions().WithRemoveUnreachableObjects(true));
        return stream.ToArray();
    }

    private static bool HasNeighbor(bool[] truth, int x, int y, bool value)
    {
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int nx = x + dx;
                int ny = y + dy;
                if (nx >= 0 && ny >= 0 && nx < Width && ny < Height && truth[(ny * Width) + nx] == value)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
