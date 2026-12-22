using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using XRay.PS.Imaging.JpegXr;
using XRay.PS.Internal;
using XRay.PS.Skia;
using XRay.PS.Xps;

namespace XRay.PS.Tests;

/// <summary>JPEG XR pictures. <c>JpegXrPictures.zip</c> holds small ones of our own making, written with the
/// encoder of jxrlib 1.2, one for each mode and pixel format, and <c>index.tsv</c> with the SHA-256 of the
/// samples its decoder gives for each (32 bit little endian values, by line, pixel and channel).</summary>
/// <remarks>Two things there were not taken from jxrlib as it is. Its decoder looks for the edges of hard tiles
/// (<c>_v9</c>) at the rows of the tiles where it means the columns, which was corrected for these. And
/// the names with <c>_v0</c> and <c>_v9</c> are the same bits under another codec version, so they
/// check the filters and are not pretty.</remarks>
public class JpegXrTests
{
    private static readonly Dictionary<string, byte[]> s_files = ReadPictures();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Dictionary<string, byte[]> ReadPictures()
    {
        using var stream = typeof(JpegXrTests).Assembly.GetManifestResourceStream("JpegXrPictures.zip")!;
        using var zip = new ZipArchive(stream);
        var files = new Dictionary<string, byte[]>();
        foreach (var entry in zip.Entries)
        {
            using var content = entry.Open();
            using var copy = new MemoryStream();
            content.CopyTo(copy);
            files[entry.FullName] = copy.ToArray();
        }
        return files;
    }

    private static byte[] Picture(string name) => s_files[name + ".jxr"];

    public static TheoryData<string, bool, int, int, string> Index()
    {
        var data = new TheoryData<string, bool, int, int, string>();
        foreach (string line in Encoding.ASCII.GetString(s_files["index.tsv"]).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var part = line.Split('\t');
            data.Add(part[0], part[1] == "1", int.Parse(part[2]), int.Parse(part[3]), part[4]);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Index))]
    public void Samples_equal_those_of_the_reference_decoder(string name, bool alpha, int width, int height, string hash)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int lines = 0;
        int[] pixels = [];
        JpegXrDecoder.DecodeLines(Picture(name), alpha, (y, channels) =>
        {
            Assert.Equal(lines++, y);
            if (pixels.Length == 0)
                pixels = new int[width * channels.Length];
            for (int c = 0; c < channels.Length; c++)
            {
                for (int x = 0; x < width; x++)
                    pixels[x * channels.Length + c] = channels[c][x];
            }
            sha.AppendData(MemoryMarshal.AsBytes(pixels.AsSpan()));
        });
        Assert.Equal(height, lines);
        Assert.Equal(hash, Convert.ToHexStringLower(sha.GetHashAndReset()));
    }

    public static TheoryData<string> Formats() => [.. s_files.Keys.Where(name => name.StartsWith("format_", StringComparison.Ordinal) || name.StartsWith("planar", StringComparison.Ordinal)).Select(name => name[..^4]).Order()];

    // The pictures of the formats show the same colors: whole numbers hold sRGB values, fixed point and
    // floating point ones linear values.
    [Theory]
    [MemberData(nameof(Formats))]
    public void Every_pixel_format_shows_the_same_picture(string name)
    {
        var picture = JpegXrDecoder.Decode(Picture(name));
        Assert.Equal((16, 16), (picture.Width, picture.Height));
        byte[] gray = s_files["scene.gray"];
        byte[] expected = name.EndsWith("gray", StringComparison.Ordinal) ? [.. gray.SelectMany(v => new[] { v, v, v })] : s_files["scene.rgb"];
        // What the fewer bits of the format cost: five bits, the mantissa of RGBE, 8 bits of ink or of alpha.
        int tolerance = name.EndsWith("packed", StringComparison.Ordinal) ? 5 : name.Contains("_3d_", StringComparison.Ordinal) || name.Contains("_10_", StringComparison.Ordinal) ? 2 : 1;
        AssertNear(expected, picture.Rgb, tolerance);
        if (name.EndsWith('a'))
            AssertNear(s_files["scene.alpha"], picture.Alpha!, 1);
        else
            Assert.Null(picture.Alpha);
    }

    private static void AssertNear(byte[] expected, byte[] actual, int tolerance)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
            Assert.True(Math.Abs(expected[i] - actual[i]) <= tolerance, $"at {i}: expected {expected[i]}, got {actual[i]}");
    }

    [Theory]
    [InlineData("bw0")]
    [InlineData("bw1")]
    public void Black_and_white_pictures_know_which_is_which(string name)
    {
        var picture = JpegXrDecoder.Decode(Picture(name));
        Assert.Equal(s_files["scene.bw"].SelectMany(v => new[] { v, v, v }), picture.Rgb);
    }

    private static byte[] WithTag(byte[] file, int tag, uint value)
    {
        var copy = (byte[])file.Clone();
        int directory = BitConverter.ToInt32(copy, 4);
        for (int entry = directory + 2; entry < directory + 2 + 12 * BitConverter.ToUInt16(copy, directory); entry += 12)
        {
            if (BitConverter.ToUInt16(copy, entry) == tag)
                BitConverter.GetBytes(value).CopyTo(copy, entry + 8);
        }
        return copy;
    }

    // Where the upper left pixel of the coded picture and the one right of it go.
    [Theory]
    [InlineData(0, 0, 0, 1, 0)]
    [InlineData(1, 0, 34, 1, 34)]
    [InlineData(2, 39, 0, 38, 0)]
    [InlineData(3, 39, 34, 38, 34)]
    [InlineData(4, 34, 0, 34, 1)]
    [InlineData(5, 34, 39, 34, 38)]
    [InlineData(6, 0, 0, 0, 1)]
    [InlineData(7, 0, 39, 0, 38)]
    public void Orientation_turns_and_mirrors(int orientation, int x0, int y0, int x1, int y1)
    {
        byte[] file = Picture("lossless3");
        var straight = JpegXrDecoder.Decode(file);
        var turned = JpegXrDecoder.Decode(WithTag(file, 0xBC02, (uint)orientation));
        Assert.Equal(orientation < 4 ? (40, 35) : (35, 40), (turned.Width, turned.Height));
        Assert.Equal(straight.Rgb[..3], turned.Rgb[(3 * (y0 * turned.Width + x0))..][..3]);
        Assert.Equal(straight.Rgb[3..6], turned.Rgb[(3 * (y1 * turned.Width + x1))..][..3]);
    }

    private static byte[] AsPng(JpegXrPicture picture, int perMeter)
    {
        var rows = new MemoryStream();
        for (int y = 0; y < picture.Height; y++)
        {
            rows.WriteByte(0);
            for (int i = y * picture.Width; i < (y + 1) * picture.Width; i++)
            {
                rows.Write(picture.Rgb, 3 * i, 3);
                rows.WriteByte(picture.Alpha is null ? (byte)255 : picture.Alpha[i]);
            }
        }
        byte[] size = [.. XpsTests.BigEndianBytes((uint)picture.Width), .. XpsTests.BigEndianBytes((uint)picture.Height), 8, 6, 0, 0, 0];
        byte[] resolution = [.. XpsTests.BigEndianBytes((uint)perMeter), .. XpsTests.BigEndianBytes((uint)perMeter), 1];
        return XpsTests.Png(size, ("pHYs", resolution), ("IDAT", XpsTests.ZlibCompress(rows.ToArray())));
    }

    // A page with a JPEG XR picture is the page with the same picture as PNG, at any resolution, whatever the
    // part is called, and with the brush showing all of it, a part of it, or many of it.
    [Theory]
    [InlineData("format_0f_rgba", "a.wdp", "0,0,8,8", "10,10,40,40", "None")]
    [InlineData("format_0f_rgba", "a.jxr", "2,2,4,4", "10,10,40,40", "None")]
    [InlineData("chroma3_overlap1", "a.hdp", "0,0,20,17.5", "10,10,20,20", "Tile")]
    [InlineData("planar_rgba", "a.bin", "0,0,8,8", "10,10,20,20", "FlipXY")]
    public void An_image_brush_shows_it_like_a_png(string name, string part, string viewbox, string viewport, string tile)
    {
        // 7559 pixels a meter are 192 dpi.
        byte[] file = WithTag(WithTag(WithResolution(Picture(name)), 0xBC82, BitConverter.SingleToUInt32Bits(192f)), 0xBC83, BitConverter.SingleToUInt32Bits(192f));
        var picture = JpegXrDecoder.Decode(file);
        Assert.Equal((192.0, 192.0), (picture.XDpi, picture.YDpi));
        byte[] Page(string source, byte[] image) => XpsTests.Package(
            $"<FixedPage xmlns=\"http://schemas.microsoft.com/xps/2005/06\" Width=\"60\" Height=\"60\"><Path Data=\"M 5,5 L 55,5 L 55,55 L 5,55 Z\"><Path.Fill><ImageBrush ImageSource=\"/{source}\" ViewboxUnits=\"Absolute\" ViewportUnits=\"Absolute\" Viewbox=\"{viewbox}\" Viewport=\"{viewport}\" TileMode=\"{tile}\" /></Path.Fill></Path></FixedPage>",
            (source, image));
        var options = new ImageSaveOptions(ImageFormat.Png, 96) { RasterWriter = new SkiaRasterWriter() };
        byte[] actual = XpsDocument.FromBytes(Page(part, file), Token).ToImages(options, null, Token)[0];
        byte[] expected = XpsDocument.FromBytes(Page("a.png", AsPng(picture, 7559)), Token).ToImages(options, null, Token)[0];
        byte[] empty = XpsDocument.FromBytes(XpsTests.Package("<FixedPage xmlns=\"http://schemas.microsoft.com/xps/2005/06\" Width=\"60\" Height=\"60\" />"), Token).ToImages(options, null, Token)[0];
        Assert.NotEqual(empty, actual);
        Assert.Equal(expected, actual);
    }

    // Most of the pictures say no resolution: adds the two tags, in a new directory at the end.
    private static byte[] WithResolution(byte[] file)
    {
        int directory = BitConverter.ToInt32(file, 4);
        int count = BitConverter.ToUInt16(file, directory);
        byte[] entries = file[(directory + 2)..(directory + 2 + 12 * count)];
        byte[] Entry(ushort tag) => [.. BitConverter.GetBytes(tag), 11, 0, 1, 0, 0, 0, 0, 0, 0, 0];
        byte[] result = [.. file, .. BitConverter.GetBytes((ushort)(count + 2)), .. entries, .. Entry(0xBC82), .. Entry(0xBC83), 0, 0, 0, 0];
        BitConverter.GetBytes(file.Length).CopyTo(result, 4);
        return result;
    }

    [Fact]
    public void Damaged_pictures_fail_cleanly()
    {
        var random = new Random(11);
        int decoded = 0;
        foreach (string name in new[] { "tiles1", "alpha1", "quantizers7_chroma3", "chroma2_overlap2_v0", "window0", "planar_rgba", "format_19_rgba", "format_23_cmyk", "bands1", "trim0" })
        {
            byte[] file = Picture(name);
            // A codestream without its end cannot be whole; the bits past the last coefficient do not count.
            for (int length = 0; length < file.Length - 64; length += 1 + file.Length / 60)
                Assert.ThrowsAny<HostErrorException>(() => JpegXrDecoder.Decode(file[..length]));
            for (int i = 0; i < 300; i++)
            {
                var copy = (byte[])file.Clone();
                // Half of them near the start, where the headers are.
                int reach = i % 2 == 0 ? Math.Min(300, copy.Length) : copy.Length;
                for (int k = 0; k <= i % 4; k++)
                    copy[random.Next(reach)] = (byte)random.Next(256);
                try
                {
                    var picture = JpegXrDecoder.Decode(copy);
                    Assert.Equal(3L * picture.Width * picture.Height, picture.Rgb.Length);
                    decoded++;
                }
                catch (HostErrorException)
                {
                }
            }
        }
        Assert.True(decoded > 0);
    }

    // Megabytes for a picture have to be paid for with bytes in the file.
    [Fact]
    public void A_picture_far_larger_than_its_data_is_refused_before_it_is_allocated()
    {
        byte[] file = (byte[])Picture("chroma3_overlap0").Clone();
        int start = file.AsSpan().IndexOf("WMPHOTO\0"u8);
        // The short header with its two sizes of 16 bits.
        Assert.Equal(0x80, file[start + 10] & 0x80);
        file.AsSpan(start + 12, 4).Fill(0xFF);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.ThrowsAny<HostErrorException>(() => JpegXrDecoder.Decode(file));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1_000_000);
    }

    [Fact]
    public void Decoding_can_be_cancelled()
    {
        using var source = new CancellationTokenSource();
        int lines = 0;
        using (Guard.Begin(source.Token, long.MaxValue))
        {
            Assert.ThrowsAny<OperationCanceledException>(() => JpegXrDecoder.DecodeLines(Picture("window0"), false, (_, _) =>
            {
                lines++;
                source.Cancel();
            }));
        }
        // It stops at the next row of macroblocks.
        Assert.InRange(lines, 1, 16);
    }

    // sc# colors are linear (ECMA-388, 15.1.2 and 15.2.2): 0.5 is 188 of 255.
    [Theory]
    [InlineData("sc#0.5,0.2,0.05", 188, 124, 63)]
    [InlineData("sc#1,0.5,0.2,0.05", 188, 124, 63)]
    [InlineData("sc#0.002,1,0", 7, 255, 0)]
    [InlineData("sc#1.0,-0.5,1.5,0.5", 0, 255, 188)]
    [InlineData("sc#0.5,0.5,0.2,0.05", 221, 189, 159)]
    public void ScRgb_colors_are_linear(string color, int r, int g, int b)
    {
        var (red, green, blue) = XpsRenderer.ParseColor(color);
        Assert.Equal((r, g, b), ((int)Math.Round(red * 255), (int)Math.Round(green * 255), (int)Math.Round(blue * 255)));
    }
}
