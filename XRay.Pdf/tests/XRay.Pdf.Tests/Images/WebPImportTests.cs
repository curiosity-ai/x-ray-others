using System.Buffers.Binary;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Images;

/// <summary>
/// <see cref="PdfDocument.CreateImageFromWebP"/> and <see cref="PdfDocument.CreateImagesFromWebP"/> over the WebP files
/// of <c>Images/Import</c>, made by libwebp's <c>cwebp</c>, <c>img2webp</c> and <c>gif2webp</c> (<c>make_webp_images.py</c>): lossless
/// files must give their source pixels exactly, lossy files exactly what <c>dwebp</c> decodes them to.
/// </summary>
public sealed class WebPImportTests
{
    public static TheoryData<string, int, int> LosslessFiles => new()
    {
        { "webp-lossless-rgb.webp", 61, 37 },
        { "webp-lossless-rgba.webp", 61, 37 },
        { "webp-lossless-palette16.webp", 45, 21 },
        { "webp-lossless-2.webp", 45, 21 },
        { "webp-lossless-z9.webp", 160, 120 },
        { "webp-lossless-m0.webp", 160, 120 },
    };

    public static TheoryData<string> LossyFiles => new()
    {
        "webp-lossy.webp",
        "webp-lossy-rgb8.webp",
        "webp-lossy-simple-filter.webp",
        "webp-lossy-q5.webp",
        "webp-lossy-alpha.webp",
        "webp-lossy-alpha-raw.webp",
    };

    [Theory]
    [MemberData(nameof(LosslessFiles))]
    public void Lossless_files_decode_to_their_source_pixels(string file, int width, int height)
    {
        using PdfDocument document = PdfDocument.Create();

        PdfImage image = document.CreateImageFromWebP(ImportTesting.File(file));

        Assert.Equal((width, height), (image.Width, image.Height));
        Assert.Equal(8, image.BitsPerComponent);
        Assert.Equal(Source(file, width, height), ImportTesting.Rgba(image));
        Assert.Equal(file.Contains("rgba", StringComparison.Ordinal) ? PdfImageMaskKind.Soft : PdfImageMaskKind.None, image.MaskKind);
        Assert.Empty(document.Diagnostics);
    }

    [Theory]
    [MemberData(nameof(LossyFiles))]
    public void Lossy_files_decode_to_what_dwebp_decodes(string file)
    {
        (int width, int height, byte[] expected) = ImportTesting.Pam(file[..^5] + ".pam");
        using PdfDocument document = PdfDocument.Create();

        PdfImage image = document.CreateImageFromWebP(ImportTesting.File(file));

        Assert.Equal((width, height), (image.Width, image.Height));
        Assert.Equal(expected, ImportTesting.Rgba(image));
        Assert.Equal(file.Contains("alpha", StringComparison.Ordinal) ? PdfImageMaskKind.Soft : PdfImageMaskKind.None, image.MaskKind);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_lossy_file_is_near_its_source()
    {
        using PdfDocument document = PdfDocument.Create();

        PdfImage image = document.CreateImageFromWebP(ImportTesting.File("webp-lossy.webp"));

        ImportTesting.Near(ImportTesting.Smooth(61, 37), ImportTesting.Samples(image), 32);
    }

    [Fact]
    public void Every_frame_of_an_animation_is_composited_on_the_canvas()
    {
        using PdfDocument document = PdfDocument.Create();

        IReadOnlyList<PdfImage> frames = document.CreateImagesFromWebP(ImportTesting.File("webp-animated.webp"));

        Assert.Equal(4, frames.Count);
        for (int i = 0; i < frames.Count; i++)
        {
            Assert.Equal((64, 40), (frames[i].Width, frames[i].Height));
            Assert.Equal(Pattern(64, 40, Square(i)), ImportTesting.Rgba(frames[i]));
        }

        Assert.Same(frames[0].Stream, document.CreateImageFromWebP(ImportTesting.File("webp-animated.webp")).Stream);
        Assert.Equal(frames.Select(f => f.Stream), document.CreateImagesFromWebP(ImportTesting.File("webp-animated.webp")).Select(f => f.Stream));
    }

    [Fact]
    public void An_animation_stops_before_its_frames_pass_the_decoded_length_limit()
    {
        // As for GIF (fuzz run of the second 1.1.0-rc.1 candidate): each 64 x 40 frame takes 10240 bytes, so two fit.
        byte[] webp = ImportTesting.File("webp-animated.webp");
        using PdfDocument document = PdfDocument.Create(new PdfOptions().WithMaxDecodedLength(2 * 10240));

        IReadOnlyList<PdfImage> frames = document.CreateImagesFromWebP(webp);

        Assert.Equal(2, frames.Count);
        Assert.Equal(Pattern(64, 40, Square(1)), ImportTesting.Rgba(frames[1]));
        Diagnostic diagnostic = Assert.Single(document.Diagnostics);
        Assert.Equal((ImageDiagnostics.ImageImportRepaired.Name, DiagnosticSeverity.Warning), (diagnostic.Code, diagnostic.Severity));
        Assert.Equal(frames.Select(f => f.Stream), document.CreateImagesFromWebP(webp).Select(f => f.Stream));
    }

    [Fact]
    public void Gif2webp_frames_match_the_gif_frames()
    {
        using PdfDocument document = PdfDocument.Create();

        IReadOnlyList<PdfImage> gif = document.CreateImagesFromGif(ImportTesting.File("gif-animated.gif"));
        IReadOnlyList<PdfImage> webp = document.CreateImagesFromWebP(ImportTesting.File("webp-from-gif.webp"));

        Assert.Equal(5, gif.Count);
        Assert.Equal(gif.Count, webp.Count);
        for (int i = 0; i < gif.Count; i++)
        {
            Assert.Equal(Opaque(ImportTesting.Rgba(gif[i])), Opaque(ImportTesting.Rgba(webp[i])));
        }
    }

    [Fact]
    public void Create_images_reads_every_frame_and_image_sources_the_first()
    {
        byte[] webp = ImportTesting.File("webp-animated.webp");
        using PdfDocument document = PdfDocument.Create();

        Assert.Equal(4, document.CreateImages(webp).Count);
        Assert.Single(document.CreateImages(ImportTesting.File("webp-lossy.webp")));
        Assert.Equal(ImageFormat.WebP, PdfDocument.SniffImage(webp));
    }

    [Fact]
    public void An_embedded_profile_becomes_an_icc_based_space()
    {
        byte[] lossless = ImportTesting.File("webp-lossless-rgb.webp");
        byte[] profile = XRay.Pdf.Tests.Graphics.CanvasTests.RgbProfile();
        byte[] vp8x = new byte[10];
        vp8x[0] = 0x20;
        vp8x[4] = 60;
        vp8x[7] = 36;
        byte[] file = Riff(Chunk("VP8X", vp8x), Chunk("ICCP", profile), lossless[12..]);
        using PdfDocument document = PdfDocument.Create();

        PdfImage image = document.CreateImageFromWebP(file);

        Assert.IsType<XRay.Pdf.Graphics.PdfIccBasedColorSpace>(image.ColorSpace);
        Assert.Equal(Source("webp-lossless-rgb.webp", 61, 37), ImportTesting.Rgba(image));
    }

    [Fact]
    public void Truncated_lossy_data_decodes_as_zeros_and_is_reported()
    {
        byte[] lossy = ImportTesting.File("webp-lossy-simple-filter.webp");
        int chunk = BinaryPrimitives.ReadInt32LittleEndian(lossy.AsSpan(16)) - 1500;
        byte[] cut = Riff(Chunk("VP8 ", lossy.AsSpan(20, chunk).ToArray()));
        using PdfDocument document = PdfDocument.Create();

        PdfImage image = document.CreateImageFromWebP(cut);

        Assert.Equal(160, image.Width);
        Assert.Contains(document.Diagnostics, d => d.Code == ImageDiagnostics.ImageImportRepaired.Name);
    }

    [Fact]
    public void Malformed_files_are_refused()
    {
        byte[] lossless = ImportTesting.File("webp-lossless-rgb.webp");
        using PdfDocument document = PdfDocument.Create();

        Assert.Throws<ArgumentException>(() => document.CreateImageFromWebP("RIFF\0\0\0\0WEBP"u8));
        Assert.Throws<ArgumentException>(() => document.CreateImageFromWebP("GIF89a"u8));
        Assert.Throws<ArgumentException>(() => document.CreateImageFromWebP(lossless.AsSpan(0, lossless.Length / 2)));
        Assert.Throws<ArgumentException>(() => document.CreateImageFromWebP(Riff(Chunk("VP8L", lossless.AsSpan(20, lossless.Length / 2).ToArray()))));
        byte[] version = (byte[])lossless.Clone();
        version[24] |= 0x80;
        Assert.Throws<ArgumentException>(() => document.CreateImageFromWebP(version));
        Assert.Throws<ArgumentException>(() => PdfDocument.Create(new PdfOptions().WithMaxImagePixels(100)).CreateImageFromWebP(lossless));
    }

    [Fact]
    public void Files_from_the_sample_writer_decode()
    {
        uint[] argb = [.. Enumerable.Range(0, 37 * 23).Select(i => (uint)((i * 2654435761u) | 0x80000000u))];
        byte[] lossless = WebPSamples.Lossless(37, 23, argb);
        byte[] lossy = WebPSamples.Lossy(50, 40, XRay.Pdf.Images.Import.Vp8Tables.CoefficientUpdateProbabilities, (x, y) => (x + y) % 2 == 0);
        using PdfDocument document = PdfDocument.Create();

        byte[] rgba = ImportTesting.Rgba(document.CreateImageFromWebP(lossless));
        PdfImage image = document.CreateImageFromWebP(lossy);

        Assert.Equal(argb.SelectMany(p => new[] { (byte)(p >> 16), (byte)(p >> 8), (byte)p, (byte)(p >> 24) }), rgba);
        Assert.Equal((50, 40), (image.Width, image.Height));
        Assert.Empty(document.Diagnostics);
        if (Environment.GetEnvironmentVariable("XRAY_PDF_WEBP_DUMP") is { } dump)
        {
            File.WriteAllBytes(Path.Combine(dump, "sample-lossy.webp"), lossy);
            File.WriteAllBytes(Path.Combine(dump, "sample-lossy.rgba"), ImportTesting.Rgba(image));
        }
    }

    [Fact]
    public void Alpha_filters_predict_from_the_left_above_or_both()
    {
        byte[] raw = [10, 1, 1, 5, 2, 2];
        byte[] horizontal = (byte[])raw.Clone();
        XRay.Pdf.Images.Import.WebPReader.Unfilter(horizontal, 3, 2, 1);
        byte[] vertical = (byte[])raw.Clone();
        XRay.Pdf.Images.Import.WebPReader.Unfilter(vertical, 3, 2, 2);
        byte[] gradient = (byte[])raw.Clone();
        XRay.Pdf.Images.Import.WebPReader.Unfilter(gradient, 3, 2, 3);

        Assert.Equal([10, 11, 12, 15, 17, 19], horizontal);
        Assert.Equal([10, 11, 12, 15, 13, 14], vertical);
        Assert.Equal([10, 11, 12, 15, 18, 21], gradient);
    }

    internal static byte[] Riff(params byte[][] chunks)
    {
        byte[] body = [.. "WEBP"u8, .. chunks.SelectMany(c => c)];
        byte[] size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, body.Length);
        return [.. "RIFF"u8, .. size, .. body];
    }

    internal static byte[] Chunk(string type, byte[] payload)
    {
        byte[] size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, payload.Length);
        return [.. System.Text.Encoding.ASCII.GetBytes(type), .. size, .. payload, .. (payload.Length % 2 == 1 ? new byte[] { 0 } : [])];
    }

    private static byte[] Opaque(byte[] rgba)
    {
        // Transparent pixels carry no color: compare them as transparent black.
        for (int i = 0; i < rgba.Length; i += 4)
        {
            if (rgba[i + 3] == 0)
            {
                rgba.AsSpan(i, 3).Clear();
            }
        }

        return rgba;
    }

    private static byte[] Source(string file, int width, int height) => file switch
    {
        "webp-lossless-rgba.webp" => Pattern(width, height, (x, y) => { (int r, int g, int b) = ImportSamples.Rgb8(x, y); return (r, g, b, ImportSamples.Alpha8(x, y)); }),
        "webp-lossless-palette16.webp" => Pattern(width, height, (x, y) => { (int r, int g, int b) = ImportSamples.PaletteRgb(ImportSamples.Index(x, y, 16) * 17); return (r, g, b, 255); }),
        "webp-lossless-2.webp" => Pattern(width, height, (x, y) => ImportSamples.Black(x, y) ? (0, 0, 0, 255) : (255, 255, 255, 255)),
        _ => Pattern(width, height, (x, y) => { (int r, int g, int b) = ImportSamples.Rgb8(x, y); return (r, g, b, 255); }),
    };

    /// <summary>The animation's frame <paramref name="frame"/>, as <c>make_webp_images.py</c> draws it.</summary>
    private static Func<int, int, (int, int, int, int)> Square(int frame) => (x, y) =>
    {
        int left = 4 + (frame * 9);
        int top = 3 + (frame * 5);
        if (x >= left && x < left + 12 && y >= top && y < top + 10)
        {
            return (200, 40 * frame, 255 - (50 * frame), 255);
        }

        return (x + y) % 7 != 0 ? (90, 90, 90, 255) : (60, 60, 60, 255);
    };

    private static byte[] Pattern(int width, int height, Func<int, int, (int R, int G, int B, int A)> pixel)
    {
        byte[] rgba = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                (int r, int g, int b, int a) = pixel(x, y);
                int at = ((y * width) + x) * 4;
                rgba[at] = (byte)r;
                rgba[at + 1] = (byte)g;
                rgba[at + 2] = (byte)b;
                rgba[at + 3] = (byte)a;
            }
        }

        return rgba;
    }
}
