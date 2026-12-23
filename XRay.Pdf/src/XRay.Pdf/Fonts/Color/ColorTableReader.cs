using System.Buffers.Binary;

namespace XRay.Pdf.Fonts.Color;

/// <summary>
/// Bounds-checked big-endian reads over one color table (OpenType data types <c>uint8</c>, <c>uint16</c>, <c>Offset24</c>,
/// <c>uint32</c>, <c>FWORD</c>, <c>F2DOT14</c>, <c>Fixed</c>): a read past the end throws <see cref="InvalidDataException"/> (never escaping a parser), which
/// the table's parser catches and turns into a <see cref="Diagnostics.FontDiagnostics.ColorGlyphTableInvalid"/> diagnostic.
/// </summary>
/// <remarks>OpenType specification, "Data types".</remarks>
internal readonly ref struct ColorTableReader(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;

    /// <summary>Gets the table's length in bytes.</summary>
    public int Length => _data.Length;

    /// <summary>Reads a <c>uint8</c>.</summary>
    public int U8(long offset) => Slice(offset, 1)[0];

    /// <summary>Reads an <c>int8</c>.</summary>
    public int I8(long offset) => (sbyte)Slice(offset, 1)[0];

    /// <summary>Reads a <c>uint16</c>.</summary>
    public int U16(long offset) => BinaryPrimitives.ReadUInt16BigEndian(Slice(offset, 2));

    /// <summary>Reads an <c>int16</c> (<c>FWORD</c>).</summary>
    public int I16(long offset) => BinaryPrimitives.ReadInt16BigEndian(Slice(offset, 2));

    /// <summary>Reads an <c>Offset24</c>.</summary>
    public int U24(long offset)
    {
        ReadOnlySpan<byte> bytes = Slice(offset, 3);
        return (bytes[0] << 16) | (bytes[1] << 8) | bytes[2];
    }

    /// <summary>Reads a <c>uint32</c> (<c>Offset32</c>), as a non-negative long.</summary>
    public long U32(long offset) => BinaryPrimitives.ReadUInt32BigEndian(Slice(offset, 4));

    /// <summary>Reads an <c>F2DOT14</c> as a double.</summary>
    public double F2Dot14(long offset) => I16(offset) / 16384.0;

    /// <summary>Reads a <c>Fixed</c> (16.16) as a double.</summary>
    public double Fixed(long offset) => BinaryPrimitives.ReadInt32BigEndian(Slice(offset, 4)) / 65536.0;

    /// <summary>The bytes from <paramref name="offset"/> on, <paramref name="length"/> long.</summary>
    public ReadOnlySpan<byte> Slice(long offset, long length)
    {
        if (offset < 0 || length < 0 || offset + length > _data.Length)
        {
            throw new InvalidDataException(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{length} bytes at offset {offset} are past the end of the table ({_data.Length} bytes)"));
        }

        return _data.Slice((int)offset, (int)length);
    }

    /// <summary>Throws when the bytes from <paramref name="offset"/> on, <paramref name="length"/> long, are not all in the table.</summary>
    public void Require(long offset, long length) => _ = Slice(offset, length);
}
