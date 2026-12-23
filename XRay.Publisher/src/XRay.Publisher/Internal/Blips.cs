using System.Buffers.Binary;
using System.IO.Compression;

namespace XRay.Publisher.Internal;

/// <summary>Reads the pictures of OfficeArt data ([MS-ODRAW] 2.2.22 and following).</summary>
internal static class Blips
{
    /// <summary>Reads an entry of the picture store.</summary>
    /// <param name="data">The stream with the store.</param>
    /// <param name="start">Where the entry's content starts.</param>
    /// <param name="end">Where it ends.</param>
    /// <param name="delay">The stream that holds the pictures themselves, when there is one.</param>
    /// <param name="context">The limits and the token.</param>
    public static ImageData? ReadEntry(byte[] data, int start, int end, byte[]? delay, ReadContext context)
    {
        if (end - start < 36)
        {
            return null;
        }

        long inside = start + 36 + Bytes.U8(data, start + 33);
        if (inside + 8 <= end)
        {
            return ReadBlip(data, inside, end, context);
        }

        var offset = Bytes.U32(data, start + 28);
        return delay is not null && offset != uint.MaxValue && Bytes.U32(data, start + 20) != 0 ? ReadBlip(delay, offset, delay.Length, context) : null;
    }

    private static ImageData? ReadBlip(byte[] data, long at, long end, ReadContext context)
    {
        context.Token.ThrowIfCancellationRequested();
        int instance = Bytes.U16(data, at) >> 4, type = Bytes.U16(data, at + 2);
        long length = Bytes.U32(data, at + 4), start = at + 8;
        end = Math.Min(end, start + length);
        if (type is < 0xF018 or > 0xF117 || end - start < 18)
        {
            return null;
        }

        // An odd instance has a second identifier before the picture. TIFF files are the one kind where the parity is the other way round.
        start += 16 + ((instance & 1) != 0 ? 16 : 0);
        if (type is 0xF01A or 0xF01B or 0xF01C)
        {
            return end - start > 34 ? ReadMetafile(data, start, end, type, context) : null;
        }

        start++;
        if (end <= start || end - start > context.Options.MaxPartSize)
        {
            return null;
        }

        var bytes = data.AsSpan((int)start, (int)(end - start));
        var kind = ImageData.Sniff(bytes);
        if (kind == ImageKind.Unknown && bytes.Length > 16 && ImageData.Sniff(bytes[16..]) is not ImageKind.Unknown and var other)
        {
            // The second identifier is there although the instance does not say so, or the other way round.
            kind = other;
            bytes = bytes[16..];
        }

        if (kind != ImageKind.Unknown)
        {
            context.CountBytes(bytes.Length);
            return new ImageData(bytes.ToArray(), kind);
        }

        return type == 0xF01F ? ImageData.FromDib(bytes, default) : null;
    }

    private static ImageData? ReadMetafile(byte[] data, long start, long end, int type, ReadContext context)
    {
        long size = Bytes.U32(data, start), stored = Bytes.U32(data, start + 28);
        int width = Bytes.I32(data, start + 20), height = Bytes.I32(data, start + 24);
        var isCompressed = Bytes.U8(data, start + 32) == 0;
        start += 34;
        end = Math.Min(end, start + stored);
        if (end <= start || size > context.Options.MaxPartSize)
        {
            return null;
        }

        byte[] bytes;
        if (isCompressed)
        {
            using var input = new ZLibStream(new MemoryStream(data, (int)start, (int)(end - start)), CompressionMode.Decompress);
            using var output = new MemoryStream();
            var block = new byte[81920];
            try
            {
                // The size may be wrong: what is really there counts against the limit.
                int read;
                while (output.Length < size && (read = input.Read(block, 0, (int)Math.Min(block.Length, size - output.Length))) > 0)
                {
                    context.CountBytes(read);
                    output.Write(block, 0, read);
                }
            }
            catch (InvalidDataException)
            {
                context.Warn("A metafile picture is damaged; it was drawn up to the damage.");
            }

            bytes = output.ToArray();
        }
        else
        {
            context.CountBytes(end - start);
            bytes = data[(int)start..(int)end];
        }

        return ImageData.Sniff(bytes) switch
        {
            ImageKind.Emf => new ImageData(bytes, ImageKind.Emf),
            ImageKind.Wmf => new ImageData(Placeable(bytes, width / 360.0, height / 360.0), ImageKind.Wmf),
            _ when type == 0xF01C => Pict(context),
            _ => null,
        };
    }

    private static ImageData? Pict(ReadContext context)
    {
        context.Warn("A picture in the PICT format of older Macintosh systems is not drawn.");
        return null;
    }

    /// <summary>Puts the header before a plain metafile that tells its size, given in hundredths of a millimetre.</summary>
    internal static byte[] Placeable(byte[] bits, double width, double height)
    {
        if (BinaryPrimitives.ReadUInt32LittleEndian(bits) == 0x9AC6CDD7 || !(width > 0) || !(height > 0))
        {
            return bits;
        }

        // Only used when the metafile sets no window of its own.
        var scale = Math.Min(1, 32_000 / Math.Max(width, height));
        var result = new byte[22 + bits.Length];
        var header = result.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(header, 0x9AC6CDD7);
        BinaryPrimitives.WriteInt16LittleEndian(header[10..], (short)Math.Max(1, width * scale));
        BinaryPrimitives.WriteInt16LittleEndian(header[12..], (short)Math.Max(1, height * scale));
        BinaryPrimitives.WriteUInt16LittleEndian(header[14..], (ushort)Math.Clamp(2540 * scale, 1, 65535));
        ushort sum = 0;
        for (var i = 0; i < 20; i += 2)
        {
            sum ^= BinaryPrimitives.ReadUInt16LittleEndian(header[i..]);
        }

        BinaryPrimitives.WriteUInt16LittleEndian(header[20..], sum);
        bits.CopyTo(header[22..]);
        return result;
    }
}
