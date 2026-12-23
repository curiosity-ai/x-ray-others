using System.Buffers.Binary;
using XRay.ThreeD.Formats.Step;

namespace XRay.ThreeD.Formats.Cad;

/// <summary>
/// Bounds-checked fields of a DGN element by offset: a read outside the element, or a double that is not finite, returns false instead of throwing.
/// Ported from cadkit's <c>crates/cadkit-dgn/src/le.rs</c> (MIT, see THIRD_PARTY_NOTICES.md).
/// </summary>
internal static class DgnBinary
{
    public static bool Fits(ReadOnlySpan<byte> b, long offset, long length) => offset >= 0 && length >= 0 && offset + length <= b.Length;

    public static byte U8(ReadOnlySpan<byte> b, int offset) => (uint)offset < (uint)b.Length ? b[offset] : (byte)0;

    /// <summary>The value, or 0 when it lies outside the element (the callers that must know check <see cref="Fits"/> first).</summary>
    public static int U16(ReadOnlySpan<byte> b, int offset) => Fits(b, offset, 2) ? BinaryPrimitives.ReadUInt16LittleEndian(b[offset..]) : 0;

    public static uint U32(ReadOnlySpan<byte> b, int offset, uint missing = 0) => Fits(b, offset, 4) ? BinaryPrimitives.ReadUInt32LittleEndian(b[offset..]) : missing;

    public static ulong U64(ReadOnlySpan<byte> b, int offset) => Fits(b, offset, 8) ? BinaryPrimitives.ReadUInt64LittleEndian(b[offset..]) : 0;

    public static bool F64(ReadOnlySpan<byte> b, int offset, out double value)
    {
        value = Fits(b, offset, 8) ? BinaryPrimitives.ReadDoubleLittleEndian(b[offset..]) : double.NaN;
        if (double.IsFinite(value))
        {
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>A point of three doubles, or of two (z = 0).</summary>
    public static bool Point(ReadOnlySpan<byte> b, int offset, bool is3D, out V3 point)
    {
        var z = 0.0;
        var ok = F64(b, offset, out var x) & F64(b, offset + 8, out var y);
        ok &= !is3D || F64(b, offset + 16, out z);
        point = new V3(x, y, z);
        return ok;
    }

    /// <summary>A 32-bit integer of a V7 file: two little-endian words, the high word first.</summary>
    public static uint V7U32(ReadOnlySpan<byte> b, int offset) =>
        Fits(b, offset, 4) ? ((uint)BinaryPrimitives.ReadUInt16LittleEndian(b[offset..]) << 16) | BinaryPrimitives.ReadUInt16LittleEndian(b[(offset + 2)..]) : 0;

    public static int V7I32(ReadOnlySpan<byte> b, int offset) => unchecked((int)V7U32(b, offset));

    /// <summary>
    /// A VAX D-float as an IEEE double: four little-endian words, the most significant first; a sign bit, an exponent in excess of 128 and 55 bits of
    /// fraction behind a hidden leading 0.1. An exponent of zero is zero. The three lowest bits of the fraction are cut.
    /// </summary>
    public static double Vax(ReadOnlySpan<byte> b, int offset)
    {
        if (!Fits(b, offset, 8))
        {
            return 0;
        }

        ulong bits = 0;
        for (var i = 0; i < 4; i++)
        {
            bits = (bits << 16) | BinaryPrimitives.ReadUInt16LittleEndian(b[(offset + 2 * i)..]);
        }

        var exponent = (bits >> 55) & 0xFF;
        return exponent == 0 ? 0 : BitConverter.UInt64BitsToDouble((bits & 0x8000000000000000) | ((exponent + 894) << 52) | ((bits & ((1UL << 55) - 1)) >> 3));
    }
}
