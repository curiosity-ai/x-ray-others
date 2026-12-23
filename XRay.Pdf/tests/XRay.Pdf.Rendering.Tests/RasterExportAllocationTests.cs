using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Raster export is a codec hot path: a TIFF page allocates nothing once the writer's pooled buffers are warm, whatever its format
/// (Deflate excepted: the BCL deflater is allocated once per strip), and BMP and GIF allocate per image, never per row. The
/// measuring half is <c>TiffWriteBenchmarks</c> and <c>CcittEncodeBenchmarks</c> in <c>bench/XRay.Pdf.Benchmarks</c>. TIFF 6.0;
/// ITU-T T.6; GIF89a.
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class RasterExportAllocationTests
{
    public static TheoryData<TiffCompression, TiffColor, Binarization> Formats => new()
    {
        { TiffCompression.None, TiffColor.Rgb, Binarization.Threshold },
        { TiffCompression.Lzw, TiffColor.Rgb, Binarization.Threshold },
        { TiffCompression.Lzw, TiffColor.Gray, Binarization.Threshold },
        { TiffCompression.PackBits, TiffColor.Bitonal, Binarization.FloydSteinberg },
        { TiffCompression.CcittGroup4, TiffColor.Bitonal, Binarization.Threshold },
        { TiffCompression.CcittGroup4, TiffColor.Bitonal, Binarization.FloydSteinberg },
    };

    [Theory]
    [MemberData(nameof(Formats))]
    public void Adding_a_page_to_a_warm_writer_allocates_nothing(TiffCompression compression, TiffColor color, Binarization binarization)
    {
        using Bitmap bitmap = TiffWriterTests.Noise(640, 300, seed: 7, smooth: true);
        using var writer = new TiffWriter(new DiscardStream(), new TiffOptions().WithCompression(compression).WithColor(color).WithBinarization(binarization));

        long allocated = Allocations.Measure(() => writer.AddPage(bitmap));

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Deflate_pages_allocate_per_strip_not_per_row()
    {
        long few = DeflateAllocation(rows: 20);
        long many = DeflateAllocation(rows: 2000);

        // 640 x 3 bytes a row: 34 rows a strip, so 2000 rows are 59 strips where 20 rows are one.
        Assert.InRange(many, 0, (few * 59) + 4096);
    }

    [Fact]
    public void BMP_and_GIF_allocate_per_image_not_per_row()
    {
        Assert.InRange(ImageAllocation(rows: 2000, gif: false), 0, ImageAllocation(rows: 8, gif: false) + 64);
        Assert.InRange(ImageAllocation(rows: 2000, gif: true), 0, ImageAllocation(rows: 8, gif: true) + 64);
    }

    private static long DeflateAllocation(int rows)
    {
        using Bitmap bitmap = TiffWriterTests.Noise(640, rows, seed: 7, smooth: true);
        using var writer = new TiffWriter(new DiscardStream(), new TiffOptions().WithCompression(TiffCompression.Deflate));
        return Allocations.Measure(() => writer.AddPage(bitmap));
    }

    private static long ImageAllocation(int rows, bool gif)
    {
        using Bitmap bitmap = TiffWriterTests.Noise(300, rows, seed: 7, smooth: true);
        using var stream = new DiscardStream();
        return Allocations.Measure(() =>
        {
            if (gif)
            {
                bitmap.SaveGif(stream);
            }
            else
            {
                bitmap.SaveBmp(stream);
            }
        });
    }

    /// <summary>A seekable stream that keeps nothing and never grows.</summary>
    private sealed class DiscardStream : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => true;

        public override bool CanWrite => true;

        public override long Length => 8;

        public override long Position { get; set; }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => Position = offset;

        public override void SetLength(long value)
        {
        }
    }
}
