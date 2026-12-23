using System.Buffers.Binary;
using System.IO.Compression;

namespace XRay.Pdf.Internal;

/// <summary>
/// A PNG file. Without transparency or interlacing its compressed data is what a PDF stores, so it is copied;
/// otherwise it is decoded.
/// </summary>
internal sealed class PngImage
{
    public int Width { get; private init; }
    public int Height { get; private init; }
    public int BitDepth { get; private init; }
    public int ColorType { get; private init; }
    public bool Interlaced { get; private init; }
    public byte[]? Palette { get; private set; }
    public byte[]? Transparency { get; private set; }
    public byte[] Data { get; private set; } = [];

    /// <summary>Samples per pixel as stored.</summary>
    public int Channels => ColorType switch { 2 => 3, 4 => 2, 6 => 4, _ => 1 };

    public bool CanCopy => !Interlaced && ColorType is 0 or 2 or 3;

    public static bool IsPng(ReadOnlySpan<byte> data) => data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

    public static PngImage Read(ReadOnlySpan<byte> file, long maxPixels)
    {
        PngImage? image = null;
        using var data = new MemoryStream();
        for (int at = 8; at + 12 <= file.Length;)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(file[at..]);
            var type = file.Slice(at + 4, 4);
            // A file cut short keeps the rows it has.
            var chunk = file.Slice(at + 8, (int)Math.Min(length, (uint)(file.Length - at - 8)));

            if (type.SequenceEqual("IHDR"u8) && image is null && chunk.Length >= 13) image = ReadHeader(chunk, maxPixels);
            else if (type.SequenceEqual("PLTE"u8) && image is not null) image.Palette = chunk[..(Math.Min(chunk.Length, 768) / 3 * 3)].ToArray();
            else if (type.SequenceEqual("tRNS"u8) && image is not null) image.Transparency = chunk.ToArray();
            else if (type.SequenceEqual("IDAT"u8)) data.Write(chunk);
            else if (type.SequenceEqual("IEND"u8)) break;

            if (length > int.MaxValue - at - 12) break;
            at += 12 + (int)length;
        }

        if (image is null || data.Length == 0 || (image.ColorType == 3 && image.Palette is not { Length: > 0 }))
            throw new PdfWriterException("The PNG image is damaged.");
        image.Data = data.ToArray();
        return image;
    }

    /// <summary>The pixels, without their filters and interlacing, rows padded to a byte.</summary>
    public byte[] Decode(CancellationToken cancellationToken)
    {
        int bits = Channels * BitDepth, stride = RowBytes(Width, bits);
        var pixels = new byte[checked((long)stride * Height)];
        using var inflate = new ZLibStream(new MemoryStream(Data), CompressionMode.Decompress);
        try
        {
            if (!Interlaced)
            {
                ReadRows(inflate, Width, Height, bits, (row, y) => row.CopyTo(pixels.AsSpan((int)((long)y * stride))), cancellationToken);
                return pixels;
            }

            ReadOnlySpan<(int X, int Y, int StepX, int StepY)> passes = [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];
            foreach (var pass in passes)
            {
                int width = (Width - pass.X + pass.StepX - 1) / pass.StepX, height = (Height - pass.Y + pass.StepY - 1) / pass.StepY;
                if (width <= 0 || height <= 0) continue;
                bool complete = ReadRows(inflate, width, height, bits, (row, y) =>
                {
                    var target = pixels.AsSpan((pass.Y + y * pass.StepY) * stride, stride);
                    for (int x = 0; x < width; x++) CopyPixel(row, x, target, pass.X + x * pass.StepX, bits);
                }, cancellationToken);
                if (!complete) break;
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            // Damaged compressed data: the rows read so far are kept, as viewers do.
        }

        return pixels;
    }

    private delegate void RowReader(ReadOnlySpan<byte> row, int y);

    private static bool ReadRows(Stream data, int width, int height, int bits, RowReader read, CancellationToken cancellationToken)
    {
        int rowBytes = RowBytes(width, bits), step = Math.Max(1, bits / 8);
        byte[] row = new byte[rowBytes], previous = new byte[rowBytes];
        for (int y = 0; y < height; y++)
        {
            if (y % 256 == 0) cancellationToken.ThrowIfCancellationRequested();
            int filter = data.ReadByte();
            if (filter < 0 || data.ReadAtLeast(row, rowBytes, throwOnEndOfStream: false) < rowBytes) return false;
            Unfilter(filter, row, previous, step);
            read(row, y);
            (row, previous) = (previous, row);
        }

        return true;
    }

    private static void Unfilter(int filter, byte[] row, byte[] above, int step)
    {
        switch (filter)
        {
            case 1:
                for (int i = step; i < row.Length; i++) row[i] += row[i - step];
                break;
            case 2:
                for (int i = 0; i < row.Length; i++) row[i] += above[i];
                break;
            case 3:
                for (int i = 0; i < row.Length; i++) row[i] += (byte)(((i >= step ? row[i - step] : 0) + above[i]) / 2);
                break;
            case 4:
                for (int i = 0; i < row.Length; i++)
                {
                    int left = i >= step ? row[i - step] : 0, up = above[i], corner = i >= step ? above[i - step] : 0;
                    int estimate = left + up - corner, toLeft = Math.Abs(estimate - left), toUp = Math.Abs(estimate - up), toCorner = Math.Abs(estimate - corner);
                    row[i] += (byte)(toLeft <= toUp && toLeft <= toCorner ? left : toUp <= toCorner ? up : corner);
                }

                break;
        }
    }

    private static void CopyPixel(ReadOnlySpan<byte> from, int fromX, Span<byte> to, int toX, int bits)
    {
        if (bits >= 8)
        {
            int size = bits / 8;
            from.Slice(fromX * size, size).CopyTo(to[(toX * size)..]);
            return;
        }

        int value = from[fromX * bits / 8] >> (8 - bits - fromX * bits % 8) & ((1 << bits) - 1);
        to[toX * bits / 8] |= (byte)(value << (8 - bits - toX * bits % 8));
    }

    private static int RowBytes(int width, int bits) => checked((int)(((long)width * bits + 7) / 8));

    private static PngImage ReadHeader(ReadOnlySpan<byte> header, long maxPixels)
    {
        uint width = BinaryPrimitives.ReadUInt32BigEndian(header), height = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        int depth = header[8], color = header[9];
        bool valid = color switch { 0 => depth is 1 or 2 or 4 or 8 or 16, 3 => depth is 1 or 2 or 4 or 8, 2 or 4 or 6 => depth is 8 or 16, _ => false };
        if (!valid || width is 0 or > int.MaxValue || height is 0 or > int.MaxValue || header[12] > 1) throw new PdfWriterException("The PNG image is damaged.");
        PdfImageChecks.RequireSize(width, height, maxPixels);
        return new PngImage { Width = (int)width, Height = (int)height, BitDepth = depth, ColorType = color, Interlaced = header[12] == 1 };
    }
}

internal static class PdfImageChecks
{
    public static void RequireSize(long width, long height, long maxPixels)
    {
        if (width * height > maxPixels) throw new PdfWriterException($"The image has {width} x {height} pixels, more than the limit of {maxPixels}.");
    }
}
