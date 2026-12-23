using System.Buffers;
using System.Buffers.Binary;

namespace XRay.Pdf.Rendering;

/// <summary>
/// Writes a <see cref="Bitmap"/> as a single-frame GIF89a file: 8-bit indexed color with a global color table from a median-cut
/// quantizer, and a transparent index when some pixel is less than half opaque. Meant for thumbnails.
/// </summary>
/// <remarks>
/// <para>
/// GIF89a (CompuServe, 1990): header, logical screen descriptor and global color table (§17 to §19), graphic control extension
/// for transparency (§23), image descriptor (§20) and LZW-coded table-based image data in sub-blocks of at most 255 bytes (§22,
/// Appendix F), trailer (§27).
/// </para>
/// <para>
/// Quantization: every pixel is counted in a histogram of 5 bits per channel; Heckbert's median cut ("Color image quantization for
/// frame buffer display", 1982) splits the box of histogram cells with the largest population times longest side at the
/// population median of that side, until there are 256 boxes (255 with a transparent index) or none can be split; each box's color
/// is the mean of its pixels. Pixels map to the box their cell is in, without dithering. Pixels with alpha below 128 are
/// transparent; the others keep their un-premultiplied color.
/// </para>
/// <para>Pooled histogram, map and row buffers; nothing is allocated per row.</para>
/// </remarks>
internal static class GifEncoder
{
    private const int Cells = 1 << 15;

    public static void Write(Bitmap bitmap, Stream stream)
    {
        if (bitmap.Width > ushort.MaxValue || bitmap.Height > ushort.MaxValue)
        {
            throw new ArgumentException("A GIF image's width and height must be at most 65535 pixels (GIF89a §18).", nameof(bitmap));
        }

        int[] counts = ArrayPool<int>.Shared.Rent(Cells);
        long[] sums = ArrayPool<long>.Shared.Rent(Cells * 3);
        short[] map = ArrayPool<short>.Shared.Rent(Cells);
        byte[] palette = ArrayPool<byte>.Shared.Rent(256 * 3);
        byte[] indexes = ArrayPool<byte>.Shared.Rent(bitmap.Width);
        using var data = new RasterBuffer(Math.Max(1024, bitmap.Width * bitmap.Height / 4));
        try
        {
            Array.Clear(counts, 0, Cells);
            Array.Clear(sums, 0, Cells * 3);
            bool transparent = Histogram(bitmap, counts, sums);
            int colors = MedianCut.Quantize(counts, sums, transparent ? 255 : 256, map, palette);
            int entries = colors + (transparent ? 1 : 0);
            int tableBits = 1;
            while (1 << tableBits < entries)
            {
                tableBits++;
            }

            int transparentIndex = colors;
            Span<byte> header = stackalloc byte[13];
            "GIF89a"u8.CopyTo(header);
            BinaryPrimitives.WriteUInt16LittleEndian(header[6..], (ushort)bitmap.Width);
            BinaryPrimitives.WriteUInt16LittleEndian(header[8..], (ushort)bitmap.Height);
            header[10] = (byte)(0x80 | (7 << 4) | (tableBits - 1));     // global table, 8-bit color resolution, its size
            header[11] = 0;                                              // background color index
            header[12] = 0;                                              // no aspect ratio
            stream.Write(header);
            Span<byte> table = palette.AsSpan(0, 3 << tableBits);
            table[(colors * 3)..].Clear();
            stream.Write(table);
            if (transparent)
            {
                stream.Write([0x21, 0xF9, 0x04, 0x01, 0x00, 0x00, (byte)transparentIndex, 0x00]);
            }

            Span<byte> descriptor = stackalloc byte[10];
            descriptor.Clear();
            descriptor[0] = 0x2C;
            BinaryPrimitives.WriteUInt16LittleEndian(descriptor[5..], (ushort)bitmap.Width);
            BinaryPrimitives.WriteUInt16LittleEndian(descriptor[7..], (ushort)bitmap.Height);
            stream.Write(descriptor);

            int codeSize = Math.Max(2, tableBits);
            stream.WriteByte((byte)codeSize);
            using var codes = new LzwEncoder(gif: true, codeSize);
            codes.Begin(data);
            Span<byte> row = indexes.AsSpan(0, bitmap.Width);
            for (int y = 0; y < bitmap.Height; y++)
            {
                ReadOnlySpan<byte> bgra = bitmap.GetRow(y);
                for (int x = 0, i = 0; x < row.Length; x++, i += 4)
                {
                    int a = bgra[i + 3];
                    row[x] = a < 128 ? (byte)transparentIndex : (byte)map[Cell(bgra, i, a)];
                }

                codes.Write(row);
            }

            codes.End();
            ReadOnlySpan<byte> coded = data.WrittenSpan;
            Span<byte> block = stackalloc byte[256];
            while (!coded.IsEmpty)
            {
                int length = Math.Min(255, coded.Length);
                block[0] = (byte)length;
                coded[..length].CopyTo(block[1..]);
                stream.Write(block[..(length + 1)]);
                coded = coded[length..];
            }

            stream.Write([0x00, 0x3B]);                                 // block terminator, trailer
        }
        finally
        {
            ArrayPool<int>.Shared.Return(counts);
            ArrayPool<long>.Shared.Return(sums);
            ArrayPool<short>.Shared.Return(map);
            ArrayPool<byte>.Shared.Return(palette);
            ArrayPool<byte>.Shared.Return(indexes);
        }
    }

    /// <summary>Counts the opaque-enough pixels per histogram cell and sums their colors; returns whether any pixel is transparent.</summary>
    private static bool Histogram(Bitmap bitmap, int[] counts, long[] sums)
    {
        bool transparent = false;
        for (int y = 0; y < bitmap.Height; y++)
        {
            ReadOnlySpan<byte> bgra = bitmap.GetRow(y);
            for (int i = 0; i < bgra.Length; i += 4)
            {
                int a = bgra[i + 3];
                if (a < 128)
                {
                    transparent = true;
                    continue;
                }

                (int r, int g, int b) = Color(bgra, i, a);
                int cell = ((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3);
                counts[cell]++;
                sums[cell * 3] += r;
                sums[(cell * 3) + 1] += g;
                sums[(cell * 3) + 2] += b;
            }
        }

        return transparent;
    }

    private static int Cell(ReadOnlySpan<byte> bgra, int i, int a)
    {
        (int r, int g, int b) = Color(bgra, i, a);
        return ((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3);
    }

    private static (int R, int G, int B) Color(ReadOnlySpan<byte> bgra, int i, int a) => a == 255
        ? (bgra[i + 2], bgra[i + 1], bgra[i])
        : (RasterRows.Straight(bgra[i + 2], a), RasterRows.Straight(bgra[i + 1], a), RasterRows.Straight(bgra[i], a));
}
