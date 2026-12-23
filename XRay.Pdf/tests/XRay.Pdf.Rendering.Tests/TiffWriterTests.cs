using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// The TIFF writer, read back by an independent test reader (and by libtiff's <c>tiffinfo -D</c> when it is on the PATH): every
/// compression and color, multipage linking, resolution tags, alpha, binarization and the limits. TIFF 6.0; ITU-T T.6.
/// </summary>
public sealed class TiffWriterTests
{
    public static TheoryData<TiffCompression, TiffColor> Lossless => new()
    {
        { TiffCompression.None, TiffColor.Rgb },
        { TiffCompression.None, TiffColor.Gray },
        { TiffCompression.None, TiffColor.Bitonal },
        { TiffCompression.Lzw, TiffColor.Rgb },
        { TiffCompression.Lzw, TiffColor.Gray },
        { TiffCompression.Lzw, TiffColor.Bitonal },
        { TiffCompression.Deflate, TiffColor.Rgb },
        { TiffCompression.Deflate, TiffColor.Gray },
        { TiffCompression.Deflate, TiffColor.Bitonal },
        { TiffCompression.PackBits, TiffColor.Rgb },
        { TiffCompression.PackBits, TiffColor.Gray },
        { TiffCompression.PackBits, TiffColor.Bitonal },
        { TiffCompression.CcittGroup4, TiffColor.Bitonal },
    };

    [Theory]
    [MemberData(nameof(Lossless))]
    public void A_rendered_page_reads_back_sample_for_sample(TiffCompression compression, TiffColor color)
    {
        using Bitmap bitmap = RenderPage(150);
        var options = new TiffOptions().WithCompression(compression).WithColor(color);

        byte[] file = Save(options, bitmap);
        TiffPage page = Assert.Single(TiffTestReader.Read(file));

        Assert.Equal((bitmap.Width, bitmap.Height), (page.Width, page.Height));
        Assert.Equal(color switch { TiffColor.Rgb => 2, TiffColor.Gray => 1, _ => 0 }, page.Photometric);
        Assert.Equal(color == TiffColor.Bitonal ? 1 : 8, page.BitsPerSample);
        Assert.Equal(Expected(bitmap, color, alpha: false, TiffOptions.DefaultThreshold), page.Samples);
        TiffTestReader.TiffInfo(file);
    }

    [Theory]
    [InlineData(TiffCompression.None, 1)]
    [InlineData(TiffCompression.Lzw, 5)]
    [InlineData(TiffCompression.Deflate, 8)]
    [InlineData(TiffCompression.PackBits, 32773)]
    public void Strips_hold_about_64_KB_of_rows_and_a_noisy_page_round_trips(TiffCompression compression, int code)
    {
        using Bitmap bitmap = Noise(700, 211, seed: 5);

        byte[] file = Save(new TiffOptions().WithCompression(compression), bitmap);
        TiffPage page = Assert.Single(TiffTestReader.Read(file));

        Assert.Equal(code, page.Compression);
        Assert.Equal((uint)(65536 / (700 * 3)), page.Tags[278][0]);
        Assert.Equal((211 + 30) / 31, page.Tags[273].Length);
        Assert.Equal(Expected(bitmap, TiffColor.Rgb, alpha: false, 128), page.Samples);
        TiffTestReader.TiffInfo(file);
    }

    [Fact]
    public void A_Group_4_page_is_one_strip_white_is_zero_with_T6Options()
    {
        using Bitmap bitmap = RenderPage(200);

        byte[] file = Save(new TiffOptions().WithCompression(TiffCompression.CcittGroup4).WithColor(TiffColor.Bitonal), bitmap);
        TiffPage page = Assert.Single(TiffTestReader.Read(file));

        Assert.Equal(4, page.Compression);
        Assert.Equal(0, page.Photometric);
        Assert.Single(page.Tags[273]);
        Assert.Equal((uint)bitmap.Height, page.Tags[278][0]);
        Assert.Equal(0u, page.Tags[293][0]);
        Assert.Contains(page.Samples, static b => b != 0);
        Assert.True(file.Length < bitmap.Width * bitmap.Height / 40, "Group 4 codes a text page in a fraction of its bits.");
    }

    [Theory]
    [InlineData(TiffColor.Rgb, 6, 3)]
    [InlineData(TiffColor.Gray, 1, 1)]
    public void A_JPEG_page_is_one_strip_of_baseline_JPEG_close_to_the_page(TiffColor color, int photometric, int samples)
    {
        using Bitmap bitmap = Noise(160, 96, seed: 9, smooth: true);

        byte[] file = Save(new TiffOptions().WithCompression(TiffCompression.Jpeg).WithColor(color), bitmap);
        TiffPage page = Assert.Single(TiffTestReader.Read(file));

        Assert.Equal(7, page.Compression);
        Assert.Equal(photometric, page.Photometric);
        Assert.Equal(samples, page.SamplesPerPixel);
        Assert.Single(page.Tags[273]);
        if (color == TiffColor.Rgb)
        {
            Assert.Equal([2u, 2u], page.Tags[530]);
            Assert.Equal([0u, 1u, 255u, 1u, 128u, 1u, 255u, 1u, 128u, 1u, 255u, 1u], page.Tags[532]);
        }

        byte[] expected = Expected(bitmap, color, alpha: false, 128);
        Assert.Equal(expected.Length, page.Samples.Length);
        Assert.True(Psnr(expected, page.Samples) > 30, "The JPEG page is close to the page.");
        TiffTestReader.TiffInfo(file);
    }

    [Theory]
    [InlineData(TiffColor.Rgb)]
    [InlineData(TiffColor.Gray)]
    public void Alpha_is_kept_as_an_unassociated_extra_sample(TiffColor color)
    {
        using Bitmap bitmap = Noise(64, 40, seed: 3, transparent: true);

        byte[] file = Save(new TiffOptions().WithColor(color).WithAlpha(true), bitmap);
        TiffPage page = Assert.Single(TiffTestReader.Read(file));

        Assert.Equal(color == TiffColor.Rgb ? 4 : 2, page.SamplesPerPixel);
        Assert.Equal([2u], page.Tags[338]);
        Assert.Equal(Expected(bitmap, color, alpha: true, 128), page.Samples);
        TiffTestReader.TiffInfo(file);
    }

    [Fact]
    public void Without_alpha_a_transparent_page_is_composited_over_white()
    {
        using var bitmap = new Bitmap(10, 2);

        TiffPage page = Assert.Single(TiffTestReader.Read(Save(new TiffOptions().WithCompression(TiffCompression.None), bitmap)));

        Assert.All(page.Samples, static b => Assert.Equal(255, b));
        Assert.False(page.Tags.ContainsKey(338));
    }

    [Fact]
    public void Pages_are_linked_in_order_with_their_page_numbers_and_the_last_ends_the_chain()
    {
        using Bitmap first = Noise(40, 30, seed: 1);
        using Bitmap second = Noise(17, 90, seed: 2);
        using Bitmap third = RenderPage(72);
        using var stream = new MemoryStream();
        stream.Write("prefix"u8);
        using (var writer = new TiffWriter(stream, new TiffOptions().WithCompression(TiffCompression.Deflate)))
        {
            writer.AddPage(first);
            writer.AddPage(second);
            writer.AddPage(third);
            Assert.Equal(3, writer.PageCount);
        }

        IReadOnlyList<TiffPage> pages = TiffTestReader.Read(stream.ToArray()[6..]);

        Assert.Equal([(40, 30), (17, 90), (third.Width, third.Height)], pages.Select(static p => (p.Width, p.Height)));
        Assert.Equal([[0u, 0u], [1u, 0u], [2u, 0u]], pages.Select(static p => p.Tags[297]));
        Assert.Equal(Expected(second, TiffColor.Rgb, alpha: false, 128), pages[1].Samples);
        TiffTestReader.TiffInfo(stream.ToArray()[6..]);
    }

    [Theory]
    [InlineData(300.0, 300u, 1u)]
    [InlineData(72.5, 72500u, 1000u)]
    public void Every_page_records_its_resolution_in_inches(double dpi, uint numerator, uint denominator)
    {
        using Bitmap bitmap = Noise(8, 8, seed: 1);

        TiffPage page = Assert.Single(TiffTestReader.Read(Save(new TiffOptions().WithDpi(dpi), bitmap)));

        Assert.Equal([numerator, denominator], page.Tags[282]);
        Assert.Equal([numerator, denominator], page.Tags[283]);
        Assert.Equal([2u], page.Tags[296]);
        Assert.Equal([1u], page.Tags[284]);
    }

    [Fact]
    public void Floyd_Steinberg_dithers_a_mid_gray_to_about_half_black_where_a_threshold_is_all_one_color()
    {
        using var bitmap = new Bitmap(200, 100);
        for (int y = 0; y < bitmap.Height; y++)
        {
            Span<byte> row = bitmap.GetRow(y);
            for (int i = 0; i < row.Length; i += 4)
            {
                row[i] = row[i + 1] = row[i + 2] = 140;
                row[i + 3] = 255;
            }
        }

        var bitonal = new TiffOptions().WithCompression(TiffCompression.None).WithColor(TiffColor.Bitonal);
        double thresholded = BlackShare(Assert.Single(TiffTestReader.Read(Save(bitonal, bitmap))).Samples);
        double dithered = BlackShare(Assert.Single(TiffTestReader.Read(Save(bitonal.WithBinarization(Binarization.FloydSteinberg), bitmap))).Samples);
        double darker = BlackShare(Assert.Single(TiffTestReader.Read(Save(bitonal.WithBinarization(Binarization.Threshold).WithThreshold(141), bitmap))).Samples);

        Assert.Equal(0, thresholded);
        Assert.InRange(dithered, 0.4, 0.5);
        Assert.Equal(1, darker);
    }

    [Fact]
    public void Options_a_TIFF_file_cannot_carry_and_streams_it_cannot_be_written_to_are_rejected()
    {
        using var stream = new MemoryStream();

        Assert.Throws<ArgumentException>(() => new TiffWriter(stream, new TiffOptions().WithCompression(TiffCompression.CcittGroup4)));
        Assert.Throws<ArgumentException>(() => new TiffWriter(stream, new TiffOptions().WithCompression(TiffCompression.Jpeg).WithColor(TiffColor.Bitonal)));
        Assert.Throws<ArgumentException>(() => new TiffWriter(stream, new TiffOptions().WithColor(TiffColor.Bitonal).WithAlpha(true)));
        Assert.Throws<ArgumentException>(() => new TiffWriter(stream, new TiffOptions().WithCompression(TiffCompression.Jpeg).WithAlpha(true)));
        using var unseekable = new OffsetStream(stream, 0, seekable: false);
        Assert.Throws<ArgumentException>(() => new TiffWriter(unseekable));
        Assert.Throws<ArgumentNullException>(() => new TiffWriter(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffOptions().WithDpi(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffOptions().WithCompression((TiffCompression)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Bitmap(0, 5));
        Assert.Equal(0, stream.Length);
    }

    [Fact]
    public void A_writer_needs_a_page_before_it_completes_and_takes_none_after()
    {
        using var stream = new MemoryStream();
        using Bitmap bitmap = Noise(4, 4, seed: 1);
        var writer = new TiffWriter(stream);

        Assert.Throws<InvalidOperationException>(writer.Complete);
        writer.AddPage(bitmap);
        writer.Complete();
        writer.Complete();
        Assert.Throws<InvalidOperationException>(() => writer.AddPage(bitmap));
        writer.Dispose();
        Assert.Throws<ObjectDisposedException>(() => writer.AddPage(bitmap));
    }

    [Fact]
    public void A_page_that_would_end_the_file_past_the_offset_limit_throws_before_anything_is_written()
    {
        using var stream = new MemoryStream();
        using Bitmap bitmap = Noise(100, 100, seed: 4);
        using var writer = new TiffWriter(stream, new TiffOptions().WithCompression(TiffCompression.None), limit: 40_000);
        writer.AddPage(bitmap);
        long length = stream.Length;

        Assert.Throws<InvalidOperationException>(() => writer.AddPage(bitmap));
        Assert.Equal(length, stream.Length);
        Assert.Single(TiffTestReader.Read(stream.ToArray()));
    }

    [Fact]
    public void Bitmap_SaveTiff_writes_one_page_also_to_a_stream_that_cannot_seek()
    {
        using Bitmap bitmap = Noise(33, 21, seed: 8);
        using var target = new MemoryStream();

        using (var unseekable = new OffsetStream(target, 0, seekable: false))
        {
            bitmap.SaveTiff(unseekable, new TiffOptions().WithColor(TiffColor.Gray));
        }

        TiffPage page = Assert.Single(TiffTestReader.Read(target.ToArray()));

        Assert.Equal(5, page.Compression);
        Assert.Equal(Expected(bitmap, TiffColor.Gray, alpha: false, 128), page.Samples);
    }

    [Fact]
    public void A_document_saves_every_page_rendered_at_the_TIFF_resolution_or_the_render_options_one()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("paths-fill-rules.pdf"));
        document.Pages.Add(document.Pages[0].MediaBox);
        using var atTiffDpi = new MemoryStream();
        using var atRenderDpi = new MemoryStream();

        document.SaveTiff(atTiffDpi, tiff: new TiffOptions().WithDpi(144).WithColor(TiffColor.Bitonal).WithCompression(TiffCompression.CcittGroup4));
        document.SaveTiff(atRenderDpi, new RenderOptions().WithDpi(36));
        IReadOnlyList<TiffPage> large = TiffTestReader.Read(atTiffDpi.ToArray());
        IReadOnlyList<TiffPage> small = TiffTestReader.Read(atRenderDpi.ToArray());

        PixelSize size = new RenderOptions().WithDpi(144).GetPixelSize(document.Pages[0]);
        Assert.Equal(2, large.Count);
        Assert.Equal((size.Width, size.Height), (large[0].Width, large[0].Height));
        Assert.Equal([144u, 1u], large[0].Tags[282]);
        Assert.Equal(2, small.Count);
        Assert.Equal([36u, 1u], small[1].Tags[282]);
        Assert.All(small[1].Samples, static b => Assert.Equal(255, b));
        TiffTestReader.TiffInfo(atTiffDpi.ToArray());
    }

    internal static Bitmap RenderPage(double dpi)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("paths-fill-rules.pdf"));
        using var rasterizer = new SoftwareRasterizer();
        return rasterizer.Render(document.Pages[0], new RenderOptions().WithDpi(dpi));
    }

    /// <summary>A bitmap of pseudo-random premultiplied pixels: noisy, or smooth gradients with noise, opaque unless <paramref name="transparent"/>.</summary>
    internal static Bitmap Noise(int width, int height, int seed, bool smooth = false, bool transparent = false)
    {
        var bitmap = new Bitmap(width, height);
        uint state = (uint)seed;
        for (int y = 0; y < height; y++)
        {
            Span<byte> row = bitmap.GetRow(y);
            for (int x = 0; x < width; x++)
            {
                state = (state * 1664525) + 1013904223;
                int a = transparent ? (int)(state >> 24) : 255;
                if (transparent && x % 7 == 0)
                {
                    a = x % 2 == 0 ? 0 : 255;
                }

                int r = smooth ? (x * 255 / width) : (int)((state >> 8) & 0xFF);
                int g = smooth ? (y * 255 / height) : (int)((state >> 16) & 0xFF);
                int b = smooth ? ((x + y) * 127 / (width + height)) + (int)((state >> 8) & 15) : (int)(state & 0xFF);
                row[(x * 4) + 0] = (byte)(b * a / 255);
                row[(x * 4) + 1] = (byte)(g * a / 255);
                row[(x * 4) + 2] = (byte)(r * a / 255);
                row[(x * 4) + 3] = (byte)a;
            }
        }

        return bitmap;
    }

    /// <summary>The samples a page should read back as, computed from the premultiplied pixels.</summary>
    internal static byte[] Expected(Bitmap bitmap, TiffColor color, bool alpha, byte threshold)
    {
        var samples = new List<byte>();
        for (int y = 0; y < bitmap.Height; y++)
        {
            ReadOnlySpan<byte> row = bitmap.GetRow(y);
            byte packed = 0;
            for (int x = 0; x < bitmap.Width; x++)
            {
                int b = row[x * 4];
                int g = row[(x * 4) + 1];
                int r = row[(x * 4) + 2];
                int a = row[(x * 4) + 3];
                (int R, int G, int B) over = (Math.Min(255, r + 255 - a), Math.Min(255, g + 255 - a), Math.Min(255, b + 255 - a));
                (int R, int G, int B) straight = a == 0 ? (0, 0, 0) : (Unmultiply(r, a), Unmultiply(g, a), Unmultiply(b, a));
                switch (color)
                {
                    case TiffColor.Rgb when alpha:
                        samples.AddRange([(byte)straight.R, (byte)straight.G, (byte)straight.B, (byte)a]);
                        break;
                    case TiffColor.Rgb:
                        samples.AddRange([(byte)over.R, (byte)over.G, (byte)over.B]);
                        break;
                    case TiffColor.Gray when alpha:
                        samples.AddRange([a == 0 ? (byte)0 : (byte)Unmultiply(Luminance(r, g, b), a), (byte)a]);
                        break;
                    case TiffColor.Gray:
                        samples.Add((byte)Luminance(over.R, over.G, over.B));
                        break;
                    default:
                        if (Luminance(over.R, over.G, over.B) < threshold)
                        {
                            packed |= (byte)(0x80 >> (x & 7));
                        }

                        if ((x & 7) == 7 || x == bitmap.Width - 1)
                        {
                            samples.Add(packed);
                            packed = 0;
                        }

                        break;
                }
            }
        }

        return [.. samples];
    }

    private static int Luminance(int r, int g, int b) => ((19595 * r) + (38470 * g) + (7471 * b) + 32768) >> 16;

    private static int Unmultiply(int c, int a) => Math.Min(255, ((2 * c * 255) + a) / (2 * a));

    private static double Psnr(byte[] expected, byte[] actual)
    {
        double error = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            double d = expected[i] - actual[i];
            error += d * d;
        }

        double mse = error / expected.Length;
        return mse == 0 ? double.PositiveInfinity : 10 * Math.Log10(255 * 255 / mse);
    }

    private static double BlackShare(byte[] packed) => packed.Sum(static b => (double)System.Numerics.BitOperations.PopCount(b)) / (200 * 100);

    private static byte[] Save(TiffOptions options, Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.SaveTiff(stream, options);
        return stream.ToArray();
    }

    /// <summary>A view of a stream from an offset, optionally refusing to seek, so the writer's origin and seek checks are exercised.</summary>
    private sealed class OffsetStream(Stream inner, long origin, bool seekable = true) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => seekable;

        public override bool CanWrite => true;

        public override long Length => inner.Length - origin;

        public override long Position
        {
            get => seekable ? inner.Position - origin : throw new NotSupportedException();
            set => inner.Position = seekable ? value + origin : throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(buffer);

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
