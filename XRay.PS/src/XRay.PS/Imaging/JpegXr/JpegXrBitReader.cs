// Bit reader of the JPEG XR decoder: most significant bit first (ITU-T T.832, 5.2).

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using XRay.PS.Internal;

namespace XRay.PS.Imaging.JpegXr;

/// <summary>Reads bits from a buffer that carries <see cref="Padding"/> spare zero bytes at its end. A
/// stream may be read a few bytes past its data, as decoders look ahead; anything more is damage.</summary>
internal sealed class JpegXrBitReader
{
    public const int Padding = 64;

    private readonly byte[] _data;
    private readonly long _limit;
    private long _position;

    public JpegXrBitReader(byte[] padded, long start)
    {
        long length = padded.Length - Padding;
        if (start < 0 || start > length)
            throw Damaged("a stream starts outside of the data");
        _data = padded;
        _position = start * 8;
        _limit = (length + 16) * 8;
    }

    public static HostErrorException Damaged(string what) => Py.ValueError($"damaged JPEG XR: {what}");

    /// <summary>The byte the next bit is in, or the next one when some of its bits are read.</summary>
    public long BytePosition => (_position + 7) >> 3;

    public void AlignToByte() => _position = BytePosition << 3;

    /// <summary>The next bits without moving on; 0 to 32.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Peek(int count)
    {
        ulong word = BinaryPrimitives.ReadUInt64BigEndian(_data.AsSpan((int)(_position >> 3)));
        return (uint)((word << (int)(_position & 7)) >> 1 >> (63 - count));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Skip(int count)
    {
        _position += count;
        if (_position > _limit)
            ThrowEnd();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Read(int count)
    {
        uint value = Peek(count);
        Skip(count);
        return (int)value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Bit()
    {
        long position = _position;
        Skip(1);
        return ((_data[(int)(position >> 3)] >> (int)(7 - (position & 7))) & 1) != 0;
    }

    /// <summary>0 or -1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Sign() => Bit() ? -1 : 0;

    /// <summary>A magnitude, and a sign behind it when it is not zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadSigned(int count)
    {
        int raw = (int)Peek(count + 1);
        int value = ((raw >> 1) ^ -(raw & 1)) + (raw & 1);
        Skip(value != 0 ? count + 1 : count);
        return value;
    }

    private static void ThrowEnd() => throw Damaged("the data ends early");
}
