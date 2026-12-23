using System.Buffers.Binary;
using StbImageSharp;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// BMP and GIF export, read back by an independent decoder (StbImageSharp): BMP exactly, 24-bit when opaque and 32-bit with straight
/// alpha otherwise; GIF exactly when the bitmap has few colors, close otherwise, with binary transparency. Microsoft GDI bitmap
/// formats; GIF89a.
/// </summary>
public sealed class BmpGifWriterTests
{
    [Fact]
    public void An_opaque_bitmap_is_a_24_bit_bottom_up_BMP_that_decodes_to_its_pixels()
    {
        using Bitmap bitmap = TiffWriterTests.RenderPage(96);

        byte[] file = Save(bitmap.SaveBmp);
        ImageResult image = ImageResult.FromMemory(file, ColorComponents.RedGreenBlueAlpha);

        Assert.Equal("BM"u8.ToArray(), file[..2]);
        Assert.Equal(40, BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(14)));
        Assert.Equal(24, BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(28)));
        Assert.Equal(file.Length, BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(2)));
        Assert.Equal(Straight(bitmap), image.Data);
    }

    [Fact]
    public void A_transparent_bitmap_is_a_32_bit_BMP_with_straight_alpha()
    {
        using Bitmap bitmap = TiffWriterTests.Noise(37, 19, seed: 6, transparent: true);

        byte[] file = Save(bitmap.SaveBmp);
        ImageResult image = ImageResult.FromMemory(file, ColorComponents.RedGreenBlueAlpha);

        Assert.Equal(108, BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(14)));
        Assert.Equal(32, BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(28)));
        Assert.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(30)));
        Assert.Equal(Straight(bitmap), image.Data);
    }

    [Fact]
    public void A_bitmap_of_at_most_256_colors_is_a_GIF_that_decodes_to_its_pixels()
    {
        // 256 colors, one per histogram cell, scattered so the LZW table fills and clears many times.
        using var bitmap = new Bitmap(300, 200);
        uint state = 11;
        for (int y = 0; y < bitmap.Height; y++)
        {
            Span<byte> row = bitmap.GetRow(y);
            for (int x = 0; x < bitmap.Width; x++)
            {
                state = (state * 1664525) + 1013904223;
                int color = (int)(state >> 24);
                row[x * 4] = (byte)((color & 7) * 32);
                row[(x * 4) + 1] = (byte)(((color >> 3) & 7) * 32);
                row[(x * 4) + 2] = (byte)((color >> 6) * 64);
                row[(x * 4) + 3] = 255;
            }
        }

        byte[] file = Save(bitmap.SaveGif);
        ImageResult image = ImageResult.FromMemory(file, ColorComponents.RedGreenBlueAlpha);

        Assert.Equal("GIF89a"u8.ToArray(), file[..6]);
        Assert.Equal(0x3B, file[^1]);
        Assert.Equal(Straight(bitmap), image.Data);
    }

    [Fact]
    public void A_rendered_page_is_a_GIF_close_to_the_page()
    {
        using Bitmap bitmap = TiffWriterTests.Noise(120, 80, seed: 2, smooth: true);

        ImageResult image = ImageResult.FromMemory(Save(bitmap.SaveGif), ColorComponents.RedGreenBlueAlpha);
        byte[] expected = Straight(bitmap);

        double error = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            error += Math.Abs(expected[i] - image.Data[i]);
        }

        Assert.Equal((120, 80), (image.Width, image.Height));
        Assert.InRange(error / expected.Length, 0, 6);
    }

    [Fact]
    public void Pixels_less_than_half_opaque_are_the_GIF_transparent_index()
    {
        using Bitmap bitmap = TiffWriterTests.Noise(50, 30, seed: 4, transparent: true);

        byte[] file = Save(bitmap.SaveGif);
        ImageResult image = ImageResult.FromMemory(file, ColorComponents.RedGreenBlueAlpha);

        Assert.Contains(new byte[] { 0x21, 0xF9, 0x04, 0x01 }, Windows(file, 4));
        for (int y = 0; y < bitmap.Height; y++)
        {
            ReadOnlySpan<byte> row = bitmap.GetRow(y);
            for (int x = 0; x < bitmap.Width; x++)
            {
                byte alpha = image.Data[(((y * bitmap.Width) + x) * 4) + 3];
                Assert.Equal(row[(x * 4) + 3] < 128 ? 0 : 255, alpha);
            }
        }
    }

    [Fact]
    public void A_GIF_side_longer_than_65535_pixels_is_rejected()
    {
        using var bitmap = new Bitmap(65536, 1);

        Assert.Throws<ArgumentException>(() => bitmap.SaveGif(Stream.Null));
    }

    private static byte[] Save(Action<Stream> save)
    {
        using var stream = new MemoryStream();
        save(stream);
        return stream.ToArray();
    }

    private static IEnumerable<byte[]> Windows(byte[] file, int length)
    {
        for (int i = 0; i + length <= file.Length; i++)
        {
            yield return file[i..(i + length)];
        }
    }

    /// <summary>The bitmap's pixels as straight RGBA, fully transparent pixels as 0, 0, 0, 0.</summary>
    private static byte[] Straight(Bitmap bitmap)
    {
        byte[] rgba = new byte[bitmap.Width * bitmap.Height * 4];
        for (int y = 0; y < bitmap.Height; y++)
        {
            ReadOnlySpan<byte> row = bitmap.GetRow(y);
            for (int x = 0; x < bitmap.Width; x++)
            {
                int a = row[(x * 4) + 3];
                int o = ((y * bitmap.Width) + x) * 4;
                if (a == 0)
                {
                    continue;
                }

                rgba[o] = (byte)Math.Min(255, ((2 * row[(x * 4) + 2] * 255) + a) / (2 * a));
                rgba[o + 1] = (byte)Math.Min(255, ((2 * row[(x * 4) + 1] * 255) + a) / (2 * a));
                rgba[o + 2] = (byte)Math.Min(255, ((2 * row[x * 4] * 255) + a) / (2 * a));
                rgba[o + 3] = (byte)a;
            }
        }

        return rgba;
    }
}
