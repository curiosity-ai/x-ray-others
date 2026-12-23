using System.Buffers.Binary;

namespace XRay.Visio.Internal;

/// <summary>Finds the picture that an embedded object keeps of itself for programs that cannot open it ([MS-OLEDS] 2.3.4).</summary>
internal static class OlePreview
{
    public static byte[]? Find(ReadOnlyMemory<byte> data, ReadContext context)
    {
        if (!CompoundFile.HasSignature(data.Span))
        {
            return VdxReader.PictureOf(data.Span);
        }

        try
        {
            var file = new CompoundFile(data, context.Token);

            // The object's own streams come before those of objects in it.
            foreach (var name in file.StreamNames.Where(n => n.Contains("\u0002OlePres", StringComparison.Ordinal)).OrderBy(n => n.Count('/')).ThenBy(n => n, StringComparer.Ordinal))
            {
                if (file.Read(name, context.Token, context.Options.MaxPartSize) is { } stream && Picture(stream) is { } picture)
                {
                    context.CountBytes(picture.Length);
                    return picture;
                }
            }

            foreach (var name in (ReadOnlySpan<string>)["CONTENTS", "Contents", "\u0001Ole10Native"])
            {
                if (file.Contains(name) && file.Read(name, context.Token, context.Options.MaxPartSize) is { } stream)
                {
                    var picture = ImageData.Sniff(stream) != ImageKind.Unknown ? stream
                        : stream.Length > 4 && ImageData.Sniff(stream.AsSpan(4)) != ImageKind.Unknown ? stream[4..]
                        : null;
                    if (picture is not null)
                    {
                        return picture;
                    }
                }
            }
        }
        catch (VisioFormatException)
        {
            // A damaged object is a missing picture, not a damaged drawing.
        }

        return null;
    }

    private static byte[]? Picture(ReadOnlySpan<byte> stream)
    {
        if (stream.Length < 40)
        {
            return null;
        }

        var kind = BinaryPrimitives.ReadInt32LittleEndian(stream);
        if (kind is not (-1 or -2))
        {
            return null;
        }

        var device = BinaryPrimitives.ReadInt32LittleEndian(stream[8..]);
        long header = 8 + (device > 4 ? (long)device : 4) + 16;
        if (header + 12 > stream.Length)
        {
            return null;
        }

        var body = stream[(int)header..];
        double width = BinaryPrimitives.ReadUInt32LittleEndian(body), height = BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
        var size = BinaryPrimitives.ReadUInt32LittleEndian(body[8..]);
        var bits = body[12..];
        bits = bits[..(int)Math.Min(size, bits.Length)];

        // Some programs say that a picture is an enhanced metafile and then store a plain one.
        return ImageData.Sniff(bits) switch
        {
            ImageKind.Wmf => Placeable(bits, width, height),
            ImageKind.Unknown => ImageData.FromDib(bits, default)?.Bytes,
            _ => bits.ToArray(),
        };
    }

    /// <summary>Puts the header before a metafile that tells its size, which is given in hundredths of a millimetre.</summary>
    private static byte[] Placeable(ReadOnlySpan<byte> bits, double width, double height)
    {
        if (BinaryPrimitives.ReadUInt32LittleEndian(bits) == 0x9AC6CDD7 || width <= 0 || height <= 0)
        {
            return bits.ToArray();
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
