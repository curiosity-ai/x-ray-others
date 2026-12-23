using System.Buffers.Binary;
using XRay.Pdf.Fonts.TrueType;

namespace XRay.Pdf.Fonts;

/// <summary>
/// The vertical metrics of an sfnt program, in font units: each glyph's advance height (<c>vmtx</c>) and the y coordinate of its
/// vertical origin (<c>VORG</c>, else the glyph's top side bearing above its <c>glyf</c> bounding box top), which an embedded
/// font's <c>W2</c> array is written from.
/// </summary>
/// <remarks>
/// OpenType specification, "vhea — Vertical Header Table", "vmtx — Vertical Metrics Table" and "VORG — Vertical Origin Table"
/// (not in <c>Specs/</c>); ISO 32000-2 §9.2.4 (Figure 55: the position vector v from the horizontal to the vertical origin) and
/// §9.7.4.3 (<c>W2</c>). A table shorter than its counts claim is read as far as it goes; the metrics of a glyph past it are
/// the last entry's (vmtx) or the default (VORG).
/// </remarks>
internal sealed class VerticalFontMetrics
{
    private const int VheaLength = 36;

    private readonly ReadOnlyMemory<byte> _vmtx;
    private readonly int _longMetrics;
    private readonly ReadOnlyMemory<byte> _vorg;
    private readonly int _vorgCount;
    private readonly ReadOnlyMemory<byte> _loca;
    private readonly ReadOnlyMemory<byte> _glyf;
    private readonly bool _longOffsets;

    private VerticalFontMetrics(ReadOnlyMemory<byte> vmtx, int longMetrics, double ascent)
    {
        _vmtx = vmtx;
        _longMetrics = longMetrics;
        DefaultOriginY = ascent;
    }

    private VerticalFontMetrics(ReadOnlyMemory<byte> vmtx, int longMetrics, double ascent, ReadOnlyMemory<byte> vorg, int vorgCount, double vorgDefault)
        : this(vmtx, longMetrics, ascent)
    {
        _vorg = vorg;
        _vorgCount = vorgCount;
        DefaultOriginY = vorgDefault;
        HasOrigins = true;
    }

    private VerticalFontMetrics(ReadOnlyMemory<byte> vmtx, int longMetrics, double ascent, ReadOnlyMemory<byte> loca, ReadOnlyMemory<byte> glyf, bool longOffsets)
        : this(vmtx, longMetrics, ascent)
    {
        _loca = loca;
        _glyf = glyf;
        _longOffsets = longOffsets;
    }

    /// <summary>Gets the vertical origin's y coordinate of a glyph nothing else says about: <c>VORG</c>'s default, else the <c>vhea</c> ascent.</summary>
    public double DefaultOriginY { get; }

    /// <summary>Gets a value indicating whether the program has a <c>VORG</c> table (CFF outlines).</summary>
    public bool HasOrigins { get; }

    /// <summary>
    /// Reads the vertical metrics of <paramref name="sfnt"/>, or returns <see langword="null"/> when it has no usable <c>vhea</c> and
    /// <c>vmtx</c> tables (the font then takes the defaults of ISO 32000-2 §9.7.4.3).
    /// </summary>
    public static VerticalFontMetrics? Read(SfntFile? sfnt)
    {
        if (sfnt is null
            || !sfnt.TryGetTable(SfntFile.Tag("vhea"), out ReadOnlyMemory<byte> vhea) || vhea.Length < VheaLength
            || !sfnt.TryGetTable(SfntFile.Tag("vmtx"), out ReadOnlyMemory<byte> vmtx) || vmtx.Length < 4)
        {
            return null;
        }

        int longMetrics = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(vhea.Span[34..]), vmtx.Length / 4);
        if (longMetrics == 0)
        {
            return null;
        }

        double ascent = BinaryPrimitives.ReadInt16BigEndian(vhea.Span[4..]);
        if (sfnt.TryGetTable(SfntFile.Tag("VORG"), out ReadOnlyMemory<byte> vorg) && vorg.Length >= 8)
        {
            int count = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(vorg.Span[6..]), (vorg.Length - 8) / 4);
            return new VerticalFontMetrics(vmtx, longMetrics, ascent, vorg[8..], count, BinaryPrimitives.ReadInt16BigEndian(vorg.Span[4..]));
        }

        if (sfnt.TryGetTable(SfntFile.Tag("head"), out ReadOnlyMemory<byte> head) && head.Length >= 54
            && sfnt.TryGetTable(SfntFile.Tag("loca"), out ReadOnlyMemory<byte> loca)
            && sfnt.TryGetTable(SfntFile.Tag("glyf"), out ReadOnlyMemory<byte> glyf))
        {
            return new VerticalFontMetrics(vmtx, longMetrics, ascent, loca, glyf, BinaryPrimitives.ReadInt16BigEndian(head.Span[50..]) != 0);
        }

        return new VerticalFontMetrics(vmtx, longMetrics, ascent);
    }

    /// <summary>The advance height of <paramref name="glyph"/>, in font units.</summary>
    public double AdvanceOf(int glyph)
    {
        ReadOnlySpan<byte> vmtx = _vmtx.Span;
        int index = Math.Clamp(glyph, 0, _longMetrics - 1);
        return BinaryPrimitives.ReadUInt16BigEndian(vmtx[(index * 4)..]);
    }

    /// <summary>The y coordinate of <paramref name="glyph"/>'s vertical origin, in font units.</summary>
    public double OriginYOf(int glyph)
    {
        if (HasOrigins)
        {
            return VorgOrigin(glyph);
        }

        if (!_glyf.IsEmpty && TopSideBearing(glyph) is { } bearing && GlyphTop(glyph) is { } top)
        {
            return top + bearing;
        }

        return DefaultOriginY;
    }

    /// <summary>The <c>VORG</c> entry of a glyph (binary search over the sorted entries), else its default.</summary>
    private double VorgOrigin(int glyph)
    {
        ReadOnlySpan<byte> entries = _vorg.Span;
        int low = 0;
        int high = _vorgCount - 1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            int id = BinaryPrimitives.ReadUInt16BigEndian(entries[(middle * 4)..]);
            if (id == glyph)
            {
                return BinaryPrimitives.ReadInt16BigEndian(entries[((middle * 4) + 2)..]);
            }

            if (id < glyph)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return DefaultOriginY;
    }

    /// <summary>The top side bearing of a glyph from <c>vmtx</c>: a long metric's, else the trailing array's.</summary>
    private short? TopSideBearing(int glyph)
    {
        ReadOnlySpan<byte> vmtx = _vmtx.Span;
        if (glyph < _longMetrics)
        {
            return BinaryPrimitives.ReadInt16BigEndian(vmtx[((glyph * 4) + 2)..]);
        }

        int offset = (_longMetrics * 4) + ((glyph - _longMetrics) * 2);
        return offset + 2 <= vmtx.Length ? BinaryPrimitives.ReadInt16BigEndian(vmtx[offset..]) : null;
    }

    /// <summary>The <c>yMax</c> of a glyph's <c>glyf</c> header, or <see langword="null"/> for an empty or damaged glyph.</summary>
    private short? GlyphTop(int glyph)
    {
        ReadOnlySpan<byte> loca = _loca.Span;
        int size = _longOffsets ? 4 : 2;
        if (glyph < 0 || ((glyph + 2) * size) > loca.Length)
        {
            return null;
        }

        long start = _longOffsets ? BinaryPrimitives.ReadUInt32BigEndian(loca[(glyph * size)..]) : BinaryPrimitives.ReadUInt16BigEndian(loca[(glyph * size)..]) * 2L;
        long end = _longOffsets ? BinaryPrimitives.ReadUInt32BigEndian(loca[((glyph + 1) * size)..]) : BinaryPrimitives.ReadUInt16BigEndian(loca[((glyph + 1) * size)..]) * 2L;
        return end - start >= 10 && end <= _glyf.Length ? BinaryPrimitives.ReadInt16BigEndian(_glyf.Span[((int)start + 8)..]) : null;
    }
}
