using System.Buffers.Binary;
using System.Text;

namespace XRay.Pdf.TestSupport;

/// <summary>
/// Builds minimal WebP files for the allocation tests, benchmarks and fuzz synthesizers of issue 751 upstream (RFC 9649, RFC 6386): a
/// lossless image of literals under fixed 8-bit prefix codes, and a lossy key frame of DC-predicted macroblocks whose Y2 blocks
/// carry one coefficient each. The files the conformance tests read are made by libwebp instead (<c>make_webp_images.py</c>).
/// </summary>
public static class WebPSamples
{
    /// <summary>A RIFF container of form type WEBP around <paramref name="chunks"/> (RFC 9649 §2.4).</summary>
    public static byte[] Riff(params byte[][] chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        byte[] body = [.. "WEBP"u8, .. chunks.SelectMany(c => c)];
        byte[] size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, body.Length);
        return [.. "RIFF"u8, .. size, .. body];
    }

    /// <summary>A chunk (RFC 9649 §2.3), padded to an even size.</summary>
    public static byte[] Chunk(string type, byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        byte[] size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, payload.Length);
        return [.. Encoding.ASCII.GetBytes(type), .. size, .. payload, .. (payload.Length % 2 == 1 ? new byte[] { 0 } : [])];
    }

    /// <summary>A simple-format lossless file of <paramref name="argb"/> pixels (0xAARRGGBB), row by row.</summary>
    public static byte[] Lossless(int width, int height, ReadOnlySpan<uint> argb) => Riff(Chunk("VP8L", LosslessBitstream(width, height, argb)));

    /// <summary>The VP8L bitstream (RFC 9649 §3): no transform, no color cache, no meta codes, every literal 8 bits long.</summary>
    public static byte[] LosslessBitstream(int width, int height, ReadOnlySpan<uint> argb)
    {
        var bits = new BitWriter();
        bits.Write(0x2F, 8);
        bits.Write((uint)(width - 1), 14);
        bits.Write((uint)(height - 1), 14);
        bits.Write(1, 1);
        bits.Write(0, 3);
        bits.Write(0, 1); // no transform
        bits.Write(0, 1); // no color cache
        bits.Write(0, 1); // no meta prefix codes
        EightBitCode(bits, 280);
        EightBitCode(bits, 256);
        EightBitCode(bits, 256);
        EightBitCode(bits, 256);
        bits.Write(1, 1); // distance: a simple code of the one symbol 0
        bits.Write(0, 1);
        bits.Write(0, 1);
        bits.Write(0, 1);
        foreach (uint pixel in argb)
        {
            bits.Write(Reverse((pixel >> 8) & 0xFF), 8);
            bits.Write(Reverse((pixel >> 16) & 0xFF), 8);
            bits.Write(Reverse(pixel & 0xFF), 8);
            bits.Write(Reverse(pixel >> 24), 8);
        }

        return bits.ToArray();
    }

    /// <summary>
    /// A simple-format lossy file: a VP8 key frame of <paramref name="width"/> x <paramref name="height"/> pixels, every macroblock
    /// DC-predicted with a Y2 DC of +1 or -1 by <paramref name="positive"/>, normal loop filter level 20.
    /// </summary>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="updateProbabilities">RFC 6386 §13.4's coefficient update probabilities (1056 bytes), which the header writes against.</param>
    /// <param name="positive">Whether the macroblock at (column, row) gets +1.</param>
    /// <param name="quantizer">The quantizer index, 0 to 127.</param>
    public static byte[] Lossy(int width, int height, ReadOnlySpan<byte> updateProbabilities, Func<int, int, bool> positive, int quantizer = 40)
    {
        ArgumentNullException.ThrowIfNull(positive);
        var header = new BoolWriter();
        header.Literal(0, 2); // color space, clamping
        header.Literal(0, 1); // no segmentation
        header.Literal(0, 1); // normal filter
        header.Literal(20, 6);
        header.Literal(0, 3);
        header.Literal(0, 1); // no filter deltas
        header.Literal(0, 2); // one token partition
        header.Literal(quantizer, 7);
        header.Literal(0, 5); // no quantizer deltas
        header.Literal(1, 1); // refresh entropy probabilities
        foreach (byte p in updateProbabilities)
        {
            header.Bool(p, false);
        }

        header.Literal(0, 1); // no skip probability
        var tokens = new BoolWriter();
        int columns = (width + 15) / 16;
        int rows = (height + 15) / 16;
        int[] top = new int[columns];
        for (int y = 0; y < rows; y++)
        {
            int left = 0;
            for (int x = 0; x < columns; x++)
            {
                header.Bool(145, true); // 16 x 16 prediction
                header.Bool(156, false);
                header.Bool(163, false); // DC_PRED
                header.Bool(142, false); // chroma DC_PRED
                int context = left + top[x];
                (int eob, int zero, int one) = context switch
                {
                    0 => (198, 35, 237),
                    1 => (131, 45, 198),
                    _ => (68, 47, 146),
                };
                tokens.Bool(eob, true);
                tokens.Bool(zero, true);
                tokens.Bool(one, false);
                tokens.Bool(128, !positive(x, y));
                tokens.Bool(184, false); // end of the Y2 block
                for (int i = 0; i < 16; i++)
                {
                    tokens.Bool(253, false); // empty luma blocks (type 0, band 1, context 0)
                }

                for (int i = 0; i < 8; i++)
                {
                    tokens.Bool(253, false); // empty chroma blocks (type 2, band 0, context 0)
                }

                left = top[x] = 1;
            }
        }

        byte[] first = header.Flush();
        byte[] second = tokens.Flush();
        int tag = (first.Length << 5) | 0x10;
        byte[] frame =
        [
            (byte)tag, (byte)(tag >> 8), (byte)(tag >> 16), 0x9D, 0x01, 0x2A,
            (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8),
            .. first, .. second,
        ];
        return Riff(Chunk("VP8 ", frame));
    }

    /// <summary>A normal code length code giving every one of the first 256 symbols length 8 and the rest 0.</summary>
    private static void EightBitCode(BitWriter bits, int alphabet)
    {
        bits.Write(0, 1);
        bits.Write(12 - 4, 4); // code length codes up to symbol 8 in kCodeLengthCodeOrder
        ReadOnlySpan<int> order = [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8];
        foreach (int symbol in order)
        {
            bits.Write(symbol is 0 or 8 ? 1u : 0u, 3);
        }

        bits.Write(0, 1); // max_symbol is the alphabet size
        for (int s = 0; s < alphabet; s++)
        {
            bits.Write(s < 256 ? 1u : 0u, 1); // code length code: 0 is "0", 8 is "1"
        }
    }

    private static uint Reverse(uint value)
    {
        uint reversed = 0;
        for (int i = 0; i < 8; i++)
        {
            reversed = (reversed << 1) | ((value >> i) & 1);
        }

        return reversed;
    }

    /// <summary>An LSB-first bit writer (RFC 9649 §3.3).</summary>
    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private ulong _bits;
        private int _count;

        public void Write(uint value, int n)
        {
            _bits |= (ulong)value << _count;
            _count += n;
            while (_count >= 8)
            {
                _bytes.Add((byte)_bits);
                _bits >>= 8;
                _count -= 8;
            }
        }

        public byte[] ToArray()
        {
            if (_count > 0)
            {
                _bytes.Add((byte)_bits);
            }

            return [.. _bytes];
        }
    }

    /// <summary>The boolean entropy encoder of RFC 6386 §7.3.</summary>
    private sealed class BoolWriter
    {
        private readonly List<byte> _output = [];
        private uint _range = 255;
        private uint _bottom;
        private int _bitCount = 24;

        public void Bool(int probability, bool value)
        {
            uint split = 1 + (((_range - 1) * (uint)probability) >> 8);
            if (value)
            {
                _bottom += split;
                _range -= split;
            }
            else
            {
                _range = split;
            }

            while (_range < 128)
            {
                _range <<= 1;
                if ((_bottom & (1u << 31)) != 0)
                {
                    AddOne();
                }

                _bottom <<= 1;
                if (--_bitCount == 0)
                {
                    _output.Add((byte)(_bottom >> 24));
                    _bottom &= (1 << 24) - 1;
                    _bitCount = 8;
                }
            }
        }

        public void Literal(int value, int bits)
        {
            for (int i = bits - 1; i >= 0; i--)
            {
                Bool(128, ((value >> i) & 1) != 0);
            }
        }

        public byte[] Flush()
        {
            int c = _bitCount;
            uint v = _bottom;
            if ((v & (1u << (32 - c))) != 0)
            {
                AddOne();
            }

            v <<= c & 7;
            c >>= 3;
            while (--c >= 0)
            {
                v <<= 8;
            }

            for (int i = 0; i < 4; i++)
            {
                _output.Add((byte)(v >> 24));
                v <<= 8;
            }

            return [.. _output];
        }

        private void AddOne()
        {
            int at = _output.Count - 1;
            while (_output[at] == 255)
            {
                _output[at--] = 0;
            }

            _output[at]++;
        }
    }
}
