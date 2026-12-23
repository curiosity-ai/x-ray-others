using System.Buffers.Binary;

namespace XRay.Email.Archives.Pst;

/// <summary>Little-endian reads that fail with the package's exception at the end of the data.</summary>
internal static class PstBinary
{
    public static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(Slice(data, offset, 2));

    public static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(Slice(data, offset, 4));

    public static ulong U64(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(Slice(data, offset, 8));

    /// <summary>An id or a position: 8 bytes in Unicode stores, 4 in ANSI ones.</summary>
    public static ulong Id(ReadOnlySpan<byte> data, int offset, bool wide) => wide ? U64(data, offset) : U32(data, offset);

    public static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> data, int offset, int length)
    {
        if (offset < 0 || length < 0 || offset > data.Length - length)
        {
            throw new MailArchiveException("A structure of the store ends early.");
        }

        return data.Slice(offset, length);
    }
}
