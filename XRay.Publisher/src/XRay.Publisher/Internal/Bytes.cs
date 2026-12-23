using System.Buffers.Binary;
using System.Text;

namespace XRay.Publisher.Internal;

/// <summary>Reads little-endian numbers. A place outside the data reads as 0, so that a damaged offset costs one value and not the file.</summary>
internal static class Bytes
{
    public static byte U8(ReadOnlySpan<byte> data, long at) => at >= 0 && at < data.Length ? data[(int)at] : (byte)0;

    public static ushort U16(ReadOnlySpan<byte> data, long at) => at >= 0 && at + 2 <= data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(data[(int)at..]) : (ushort)0;

    public static uint U32(ReadOnlySpan<byte> data, long at) => at >= 0 && at + 4 <= data.Length ? BinaryPrimitives.ReadUInt32LittleEndian(data[(int)at..]) : 0;

    public static int I32(ReadOnlySpan<byte> data, long at) => unchecked((int)U32(data, at));

    /// <summary>UTF-16 text between two places, cut to the data.</summary>
    public static string Utf16(ReadOnlySpan<byte> data, long start, long end)
    {
        end = Math.Min(end, data.Length);
        return start < 0 || end - start < 2 ? "" : Encoding.Unicode.GetString(data[(int)start..(int)(start + ((end - start) & ~1L))]);
    }
}
