using System.Buffers.Binary;
using System.IO.Compression;

namespace XRay.ThreeD.Internal;

internal static class BinaryHelpers
{
    /// <summary>
    /// Base64 as writers produce it: .NET 11 rejects a last symbol whose unused bits are set (RFC 4648 3.5
    /// allows it), though the data is whole.
    /// </summary>
    /// <exception cref="FormatException">The text is not base64.</exception>
    public static byte[] DecodeBase64(string text)
    {
        const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
        var body = text.AsSpan().TrimEnd();
        var end = body.TrimEnd('=').Length;
        var value = end > 0 && body.Length - end is (1 or 2) ? Alphabet.IndexOf(body[end - 1]) : -1;
        var kept = value & (body.Length - end == 2 ? 0b110000 : 0b111100);
        return value < 0 || kept == value
            ? Convert.FromBase64String(text)
            : Convert.FromBase64String(string.Concat(body[..(end - 1)], Alphabet.AsSpan(kept, 1), body[end..]));
    }

    public static bool TryReadUInt32(ReadOnlySpan<byte> data, long offset, out uint value)
    {
        if (offset < 0 || offset + 4 > data.Length)
        {
            value = 0;
            return false;
        }

        value = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice((int)offset, 4));
        return true;
    }

    /// <summary>Raw deflate into a byte array of exactly <paramref name="expected"/> bytes, or null when the stream disagrees.</summary>
    public static byte[]? InflateExact(ReadOnlyMemory<byte> compressed, int expected)
    {
        if (expected < 0)
        {
            return null;
        }

        try
        {
            using var input = System.Runtime.InteropServices.MemoryMarshal.TryGetArray(compressed, out var segment) && segment.Array is not null
                ? new MemoryStream(segment.Array, segment.Offset, segment.Count, writable: false)
                : new MemoryStream(compressed.ToArray(), writable: false);
            using var deflate = new DeflateStream(input, CompressionMode.Decompress);
            var buffer = new byte[expected];
            var read = 0;
            while (read < expected)
            {
                var n = deflate.Read(buffer, read, expected - read);
                if (n == 0)
                {
                    return null;
                }

                read += n;
            }

            // The stream must end where the header says it does.
            return deflate.ReadByte() == -1 ? buffer : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }
}
