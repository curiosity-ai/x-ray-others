using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Rendering pages into their thumbnail images: the size fits <see cref="ThumbnailWritingOptions.MaxSize"/> for portrait,
/// landscape, rotated and scaled pages; gray; Flate and DCT; failed pages skipped; parallel renders with serial writes; a snapshot
/// of the pixels; a save round trip. ISO 32000-2 §12.3.4, §7.7.3.3 (Table 31) and §14.11.2.
/// </summary>
public sealed class ThumbnailCreationTests
{
    private static readonly CosName Thumb = new("Thumb");

    [Fact]
    public void The_longest_side_is_MaxSize_for_portrait_landscape_rotated_and_user_unit_pages()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("page-rotation.pdf"));
        PdfPage portrait = document.Pages.Add(new PdfRectangle(0, 0, 612, 792));

        Assert.Equal(5, document.CreateThumbnails(cancellationToken: TestContext.Current.CancellationToken));

        // 200 x 100 pages turned 90, 180 and 270 degrees, a 160 x 80 crop box at UserUnit 2, and a Letter page.
        (int, int)[] expected = [(64, 128), (128, 64), (64, 128), (128, 64), (99, 128)];
        for (int i = 0; i < expected.Length; i++)
        {
            PdfImage thumbnail = Thumbnail(document.Pages[i]);
            Assert.Equal(expected[i], (thumbnail.Width, thumbnail.Height));
            Assert.Equal(PdfColorSpaceFamily.DeviceRgb, thumbnail.ColorSpace!.Family);
            Assert.Equal("DCTDecode", Assert.IsType<CosName>(thumbnail.Dictionary[new CosName("Filter")]).Value);
        }

        portrait.CreateThumbnail(new ThumbnailWritingOptions().WithMaxSize(8));
        Assert.Equal((7, 8), (Thumbnail(portrait).Width, Thumbnail(portrait).Height));
    }

    [Fact]
    public void Grayscale_and_Flate_thumbnails_keep_the_pages_colors_and_DCT_honors_its_quality()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("page-rotation.pdf"));
        PdfPage page = document.Pages[1];

        page.CreateThumbnail(new ThumbnailWritingOptions().WithCompression(PdfImageCompression.Flate));
        using (Bitmap rgb = Thumbnail(page).ToBitmap()!)
        {
            Assert.Equal("FlateDecode", Assert.IsType<CosName>(Thumbnail(page).Dictionary[new CosName("Filter")]).Value);

            // Page 2 is turned 180 degrees: its red square is at the top right, the green one at the bottom left.
            Assert.Equal(new Rgba(255, 0, 0, 255), rgb.At(rgb.Width - 2, 1));
            Assert.Equal(new Rgba(0, 255, 0, 255), rgb.At(1, rgb.Height - 2));
            Assert.Equal(new Rgba(255, 255, 255, 255), rgb.At(rgb.Width / 2, rgb.Height / 2));
        }

        page.CreateThumbnail(new ThumbnailWritingOptions().WithCompression(PdfImageCompression.Flate).WithGrayscale(true));
        PdfImage gray = Thumbnail(page);
        Assert.Equal(PdfColorSpaceFamily.DeviceGray, gray.ColorSpace!.Family);
        using (Bitmap bitmap = gray.ToBitmap()!)
        {
            // BT.601: red is 76, green 150.
            Assert.Equal(new Rgba(76, 76, 76, 255), bitmap.At(bitmap.Width - 2, 1));
            Assert.Equal(new Rgba(150, 150, 150, 255), bitmap.At(1, bitmap.Height - 2));
        }

        page.CreateThumbnail(new ThumbnailWritingOptions().WithQuality(10));
        int small = Thumbnail(page).Stream!.EncodedData.Length;
        page.CreateThumbnail(new ThumbnailWritingOptions().WithQuality(95));
        PdfImage fine = Thumbnail(page);
        Assert.True(fine.Stream!.EncodedData.Length > small);
        using Bitmap dct = fine.ToBitmap()!;
        Rgba red = dct.At(dct.Width - 4, 4);
        Assert.True(red.R > 230 && red.G < 30 && red.B < 30, $"{red}");
    }

    [Fact]
    public void Options_outside_their_ranges_are_refused()
    {
        var options = new ThumbnailWritingOptions();
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WithMaxSize(7));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WithMaxSize(1025));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WithQuality(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WithQuality(101));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WithCompression((PdfImageCompression)7));
        Assert.Equal((128, false, PdfImageCompression.Dct, 75), (options.MaxSize, options.Grayscale, options.Compression, options.Quality));
        Assert.Same(options, options.WithMaxSize(8).WithMaxSize(1024).WithGrayscale(true).WithQuality(1));
    }

    [Fact]
    public void A_page_that_fails_to_render_is_skipped_and_not_counted()
    {
        // Page 2's crop box has no area, so it has no thumbnail; the others are written.
        byte[] file = ContentSamples.File(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /CropBox [50 50 50 50] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 200] >>",
        ]);
        using PdfDocument document = PdfDocument.Open(file);
        Assert.Equal(0d, document.Pages[1].CropBox.Width * document.Pages[1].CropBox.Height);

        Assert.Equal(2, document.CreateThumbnails(cancellationToken: TestContext.Current.CancellationToken));
        Assert.True(document.Pages[0].Dictionary.ContainsKey(Thumb));
        Assert.False(document.Pages[1].Dictionary.ContainsKey(Thumb));
        Assert.True(document.Pages[2].Dictionary.ContainsKey(Thumb));
        Assert.Throws<ArgumentException>(() => document.Pages[1].CreateThumbnail());

        // A canceled run renders nothing, writes nothing and keeps the thumbnails the pages had.
        using PdfDocument other = PdfDocument.Open(Corpus.Path("page-rotation.pdf"));
        Assert.Equal(0, other.CreateThumbnails(cancellationToken: new CancellationToken(canceled: true)));
        Assert.All(other.Pages, page => Assert.False(page.Dictionary.ContainsKey(Thumb)));
    }

    [Fact]
    public void Pages_render_in_parallel_and_are_written_in_page_order_over_the_range()
    {
        using PdfDocument document = PdfDocument.Create();
        for (int i = 0; i < 70; i++)
        {
            PdfPage page = document.Pages.Add(new PdfRectangle(0, 0, 200 + i, 100));
            using PdfCanvas canvas = page.CreateCanvas();
            canvas.SetFillColor(PdfColor.FromRgb(i / 70f, 0, 1 - (i / 70f)));
            canvas.Rectangle(0, 0, 200 + i, 100);
            canvas.Fill();
        }

        document.Pages.RemoveAt(0); // the empty page a new document starts with

        Assert.Equal(68, document.CreateThumbnails(new ThumbnailWritingOptions().WithCompression(PdfImageCompression.Flate), 1..^1, TestContext.Current.CancellationToken));
        Assert.False(document.Pages[0].Dictionary.ContainsKey(Thumb));
        Assert.False(document.Pages[69].Dictionary.ContainsKey(Thumb));

        // Each page has its own thumbnail of its own colour, and the writes were added one after another in page order.
        var previous = default(CosReference);
        for (int i = 1; i < 69; i++)
        {
            var reference = Assert.IsType<CosReference>(document.Pages[i].Dictionary[Thumb]);
            Assert.True(previous is null || reference.ObjectNumber > previous.ObjectNumber);
            previous = reference;
            using Bitmap bitmap = document.GetImage(reference)!.ToBitmap()!;
            Rgba pixel = bitmap.At(bitmap.Width / 2, bitmap.Height / 2);
            Assert.InRange(pixel.R, (int)Math.Round(i / 70.0 * 255) - 1, (int)Math.Round(i / 70.0 * 255) + 1);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => document.CreateThumbnails(pages: 60..80, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_rotated_pages_thumbnail_decodes_to_its_reviewed_snapshot()
    {
        using PdfDocument document = await PdfDocument.OpenAsync(Corpus.Path("page-rotation.pdf"), TestContext.Current.CancellationToken);
        document.Pages[0].CreateThumbnail(new ThumbnailWritingOptions().WithCompression(PdfImageCompression.Flate));

        using Bitmap bitmap = Thumbnail(document.Pages[0]).ToBitmap()!;
        using MemoryStream png = PngSnapshots.Encode(bitmap);
        await Verify(png, "png");
    }

    [Theory]
    [InlineData(PdfImageCompression.Dct, false)]
    [InlineData(PdfImageCompression.Flate, true)]
    public void Thumbnails_survive_a_save_and_decode_to_the_written_size(PdfImageCompression compression, bool grayscale)
    {
        using var saved = new MemoryStream();
        using (PdfDocument document = PdfDocument.Open(Corpus.Path("page-rotation.pdf")))
        {
            Assert.Equal(4, document.CreateThumbnails(new ThumbnailWritingOptions().WithCompression(compression).WithGrayscale(grayscale).WithMaxSize(96), cancellationToken: TestContext.Current.CancellationToken));
            document.Save(saved);
        }

        using PdfDocument reopened = PdfDocument.Open(saved.ToArray());
        (int, int)[] expected = [(48, 96), (96, 48), (48, 96), (96, 48)];
        for (int i = 0; i < 4; i++)
        {
            PdfImage thumbnail = Thumbnail(reopened.Pages[i]);
            Assert.Equal(expected[i], (thumbnail.Width, thumbnail.Height));
            using DecodedImage decoded = thumbnail.Decode()!;
            Assert.Equal(expected[i], (decoded.Geometry.Width, decoded.Geometry.Height));
            Assert.Equal(grayscale ? 1 : 3, decoded.Geometry.Components);
        }

        Assert.Empty(reopened.Diagnostics);
    }

    private static PdfImage Thumbnail(PdfPage page) => page.Document.GetImage(page.Dictionary[Thumb])!;
}
