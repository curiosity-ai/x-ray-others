// This file is part of X-Ray.Visio and derives from the libvisio project (version 0.1.12, src/lib/VSDInternalStream.cpp and libvisio_utils.cpp),
// https://wiki.documentfoundation.org/DLP/Libraries/libvisio.
//
// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
// with this file, You can obtain one at http://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;

namespace XRay.Visio.Vsd;

/// <summary>The bytes of one stream of a binary drawing. Reading past the end gives zeros and sets <see cref="Overrun"/>.</summary>
internal sealed class VsdStream(byte[] data)
{
    private int _position;

    public int Length => data.Length;

    public int Remaining => data.Length - _position;

    public bool IsEnd => _position >= data.Length;

    /// <summary>Whether something was read that the stream does not have.</summary>
    public bool Overrun { get; set; }

    /// <summary>A position outside the stream is moved to its nearest end.</summary>
    public long Position
    {
        get => _position;
        set => _position = (int)Math.Clamp(value, 0, data.Length);
    }

    public void Skip(long count) => Position = _position + count;

    public byte U8() => Take(1) is [var value] ? value : (byte)0;

    public ushort U16() => Take(2) is { Length: 2 } bytes ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : (ushort)0;

    public uint U32() => Take(4) is { Length: 4 } bytes ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : 0;

    public double Double() => Take(8) is { Length: 8 } bytes ? BinaryPrimitives.ReadDoubleLittleEndian(bytes) : 0;

    /// <summary>A number after the byte that names the unit it is shown in; the number itself is in inches or radians.</summary>
    public double Quantity()
    {
        Skip(1);
        return Double();
    }

    /// <summary>At most <paramref name="count"/> bytes.</summary>
    public ReadOnlySpan<byte> Bytes(long count)
    {
        var length = (int)Math.Clamp(count, 0, Remaining);
        var result = data.AsSpan(_position, length);
        _position += length;
        return result;
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        if (Remaining < count)
        {
            Overrun = true;
            _position = data.Length;
            return default;
        }

        var result = data.AsSpan(_position, count);
        _position += count;
        return result;
    }

    /// <summary>Undoes the compression: a sliding window of 4096 bytes, and a byte of flags before every eight items.</summary>
    /// <param name="input">The compressed bytes.</param>
    /// <param name="count">Is told what was produced, in blocks, and may throw to stop.</param>
    public static byte[] Decompress(ReadOnlySpan<byte> input, Action<long> count)
    {
        var output = new byte[Math.Max(256, Math.Min(input.Length, 1 << 28) * 3L)];
        var written = 0;
        var counted = 0;
        Span<byte> window = stackalloc byte[4096];
        window.Clear();
        var position = 0;
        var offset = 0;
        while (offset < input.Length)
        {
            if (written - counted > 1 << 20)
            {
                count(written - counted);
                counted = written;
            }

            // One round writes at most eight runs of 18 bytes.
            if (output.Length - written < 256)
            {
                Array.Resize(ref output, checked((int)Math.Min((output.Length * 2L) + 256, Array.MaxLength)));
            }

            int flags = input[offset++];
            for (var bit = 0; bit < 8 && offset < input.Length; bit++, flags >>= 1)
            {
                if ((flags & 1) != 0)
                {
                    output[written++] = window[position++ & 4095] = input[offset++];
                    continue;
                }

                if (offset > input.Length - 2)
                {
                    offset = input.Length;
                    break;
                }

                int low = input[offset++], high = input[offset++];
                var length = (high & 15) + 3;
                var from = ((high & 0xF0) << 4) | low;
                from = from > 4078 ? from - 4078 : from + 18;
                for (var i = 0; i < length; i++)
                {
                    output[written++] = window[position++ & 4095] = window[from++ & 4095];
                }
            }
        }

        count(written - counted);
        Array.Resize(ref output, written);
        return output;
    }
}
