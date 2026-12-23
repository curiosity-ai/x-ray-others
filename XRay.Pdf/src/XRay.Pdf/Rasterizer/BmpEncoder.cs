using System.Buffers;
using System.Buffers.Binary;

namespace XRay.Pdf.Rendering;

/// <summary>
/// Writes a <see cref="Bitmap"/> as a Windows BMP file: 24-bit bottom-up BGR with a <c>BITMAPINFOHEADER</c> when every pixel is
/// opaque, otherwise 32-bit bottom-up BGRA with straight alpha and a <c>BITMAPV4HEADER</c> whose bit-field masks name the alpha
/// channel, in sRGB.
/// </summary>
/// <remarks>
/// Microsoft Windows GDI: <c>BITMAPFILEHEADER</c>, <c>BITMAPINFOHEADER</c> (40 bytes, <c>BI_RGB</c>) and <c>BITMAPV4HEADER</c> (108
/// bytes, <c>BI_BITFIELDS</c>, <c>LCS_sRGB</c>). Rows are padded to 4 bytes; the resolution is 2835 pixels per meter (72 DPI).
/// One pooled row buffer; nothing is allocated per row.
/// </remarks>
internal static class BmpEncoder
{
    private const int FileHeader = 14;
    private const int InfoHeader = 40;
    private const int V4Header = 108;
    private const int PixelsPerMeter = 2835;

    public static void Write(Bitmap bitmap, Stream stream)
    {
        bool opaque = IsOpaque(bitmap);
        int bytesPerPixel = opaque ? 3 : 4;
        long rowBytes = (((long)bitmap.Width * bytesPerPixel) + 3) & ~3L;
        int headerSize = opaque ? InfoHeader : V4Header;
        long imageSize = rowBytes * bitmap.Height;
        long fileSize = FileHeader + headerSize + imageSize;
        if (fileSize > uint.MaxValue)
        {
            throw new ArgumentException("A BMP file is at most 4 GB.", nameof(bitmap));
        }

        Span<byte> header = stackalloc byte[FileHeader + V4Header];
        header.Clear();
        header[0] = (byte)'B';
        header[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(header[2..], (uint)fileSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header[10..], (uint)(FileHeader + headerSize));
        Span<byte> info = header[FileHeader..];
        BinaryPrimitives.WriteInt32LittleEndian(info, headerSize);
        BinaryPrimitives.WriteInt32LittleEndian(info[4..], bitmap.Width);
        BinaryPrimitives.WriteInt32LittleEndian(info[8..], bitmap.Height);          // positive: bottom-up
        BinaryPrimitives.WriteUInt16LittleEndian(info[12..], 1);                    // planes
        BinaryPrimitives.WriteUInt16LittleEndian(info[14..], (ushort)(bytesPerPixel * 8));
        BinaryPrimitives.WriteUInt32LittleEndian(info[16..], opaque ? 0u : 3u);     // BI_RGB or BI_BITFIELDS
        BinaryPrimitives.WriteUInt32LittleEndian(info[20..], (uint)imageSize);
        BinaryPrimitives.WriteInt32LittleEndian(info[24..], PixelsPerMeter);
        BinaryPrimitives.WriteInt32LittleEndian(info[28..], PixelsPerMeter);
        if (!opaque)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(info[40..], 0x00FF0000);       // red mask
            BinaryPrimitives.WriteUInt32LittleEndian(info[44..], 0x0000FF00);       // green mask
            BinaryPrimitives.WriteUInt32LittleEndian(info[48..], 0x000000FF);       // blue mask
            BinaryPrimitives.WriteUInt32LittleEndian(info[52..], 0xFF000000);       // alpha mask
            BinaryPrimitives.WriteUInt32LittleEndian(info[56..], 0x73524742);       // LCS_sRGB ('sRGB')
        }

        stream.Write(header[..(FileHeader + headerSize)]);
        byte[] row = ArrayPool<byte>.Shared.Rent((int)rowBytes);
        try
        {
            Span<byte> output = row.AsSpan(0, (int)rowBytes);
            output.Clear();
            for (int y = bitmap.Height - 1; y >= 0; y--)
            {
                ReadOnlySpan<byte> bgra = bitmap.GetRow(y);
                if (opaque)
                {
                    for (int i = 0, o = 0; i < bgra.Length; i += 4, o += 3)
                    {
                        output[o] = bgra[i];
                        output[o + 1] = bgra[i + 1];
                        output[o + 2] = bgra[i + 2];
                    }
                }
                else
                {
                    for (int i = 0; i < bgra.Length; i += 4)
                    {
                        int a = bgra[i + 3];
                        if (a == 0)
                        {
                            output.Slice(i, 4).Clear();
                            continue;
                        }

                        output[i] = RasterRows.Straight(bgra[i], a);
                        output[i + 1] = RasterRows.Straight(bgra[i + 1], a);
                        output[i + 2] = RasterRows.Straight(bgra[i + 2], a);
                        output[i + 3] = (byte)a;
                    }
                }

                stream.Write(output);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(row);
        }
    }

    internal static bool IsOpaque(Bitmap bitmap)
    {
        for (int y = 0; y < bitmap.Height; y++)
        {
            ReadOnlySpan<byte> row = bitmap.GetRow(y);
            for (int x = 3; x < row.Length; x += 4)
            {
                if (row[x] != 0xFF)
                {
                    return false;
                }
            }
        }

        return true;
    }
}
