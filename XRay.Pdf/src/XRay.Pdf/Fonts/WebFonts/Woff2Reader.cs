using System.Buffers.Binary;

namespace XRay.Pdf.Fonts.WebFonts;

/// <summary>
/// Reads big-endian values and the WOFF2 variable-length integers from a span, never past its end: every read returns
/// <see langword="false"/> instead, leaving the position unchanged.
/// </summary>
/// <remarks>WOFF File Format 2.0 §3.1: <c>UInt8</c>, <c>UInt16</c>, <c>Int16</c>, <c>UInt32</c>, <c>UIntBase128</c> and <c>255UInt16</c>.</remarks>
internal ref struct Woff2Reader
{
    private const int WordCode = 253;
    private const int OneMoreByteCode2 = 254;
    private const int OneMoreByteCode1 = 255;
    private const int LowestUCode = 253;

    private readonly ReadOnlySpan<byte> _data;

    /// <summary>Initializes a new instance of the <see cref="Woff2Reader"/> struct over <paramref name="data"/>, at its start.</summary>
    /// <param name="data">The bytes.</param>
    public Woff2Reader(ReadOnlySpan<byte> data) => _data = data;

    /// <summary>Gets or sets the position of the next read.</summary>
    public int Position { get; set; }

    /// <summary>Gets how many bytes are left.</summary>
    public readonly int Remaining => _data.Length - Position;

    /// <summary>Reads one byte.</summary>
    public bool TryReadByte(out byte value)
    {
        if (Remaining < 1)
        {
            value = 0;
            return false;
        }

        value = _data[Position++];
        return true;
    }

    /// <summary>Reads a big-endian <c>UInt16</c>.</summary>
    public bool TryReadUInt16(out ushort value)
    {
        if (Remaining < 2)
        {
            value = 0;
            return false;
        }

        value = BinaryPrimitives.ReadUInt16BigEndian(_data[Position..]);
        Position += 2;
        return true;
    }

    /// <summary>Reads a big-endian <c>Int16</c>.</summary>
    public bool TryReadInt16(out short value)
    {
        bool read = TryReadUInt16(out ushort raw);
        value = (short)raw;
        return read;
    }

    /// <summary>Reads a big-endian <c>UInt32</c>.</summary>
    public bool TryReadUInt32(out uint value)
    {
        if (Remaining < 4)
        {
            value = 0;
            return false;
        }

        value = BinaryPrimitives.ReadUInt32BigEndian(_data[Position..]);
        Position += 4;
        return true;
    }

    /// <summary>
    /// Reads a <c>UIntBase128</c>: up to five bytes of seven bits each, the high bit set on all but the last. A leading <c>0x80</c>, a
    /// sixth byte or a value past 2^32 - 1 is invalid (§3.1).
    /// </summary>
    public bool TryReadUIntBase128(out uint value)
    {
        value = 0;
        int start = Position;
        uint accumulator = 0;
        for (int i = 0; i < 5; i++)
        {
            if (!TryReadByte(out byte b) || (i == 0 && b == 0x80) || (accumulator & 0xFE000000) != 0)
            {
                Position = start;
                return false;
            }

            accumulator = (accumulator << 7) | (uint)(b & 0x7F);
            if ((b & 0x80) == 0)
            {
                value = accumulator;
                return true;
            }
        }

        Position = start;
        return false;
    }

    /// <summary>
    /// Reads a <c>255UInt16</c>: one byte below 253; 253 then a <c>UInt16</c>; 255 then a byte plus 253; 254 then a byte plus 506 (§3.1).
    /// </summary>
    public bool TryRead255UInt16(out ushort value)
    {
        value = 0;
        int start = Position;
        if (!TryReadByte(out byte code))
        {
            return false;
        }

        switch (code)
        {
            case WordCode:
                if (TryReadUInt16(out value))
                {
                    return true;
                }

                break;
            case OneMoreByteCode1:
                if (TryReadByte(out byte next1))
                {
                    value = (ushort)(next1 + LowestUCode);
                    return true;
                }

                break;
            case OneMoreByteCode2:
                if (TryReadByte(out byte next2))
                {
                    value = (ushort)(next2 + (LowestUCode * 2));
                    return true;
                }

                break;
            default:
                value = code;
                return true;
        }

        Position = start;
        return false;
    }

    /// <summary>Reads <paramref name="length"/> bytes.</summary>
    public bool TryReadBytes(int length, out ReadOnlySpan<byte> bytes)
    {
        if (length < 0 || Remaining < length)
        {
            bytes = default;
            return false;
        }

        bytes = _data.Slice(Position, length);
        Position += length;
        return true;
    }
}
