using System.Buffers.Binary;

namespace XRay.Pdf.Fonts.TrueType;

/// <summary>
/// The glyph descriptions and horizontal metrics of a TrueType program (<c>glyf</c>, <c>loca</c>, <c>hmtx</c>), read in place, and
/// the <c>head</c>, <c>hhea</c> and <c>maxp</c> tables a program written from it starts from.
/// </summary>
/// <remarks>ISO 32000-2 §9.9 (Table 124). The tables are those of the OpenType specification's <c>glyf</c> outlines.</remarks>
internal readonly struct TrueTypeGlyphTable
{
    private readonly ReadOnlyMemory<byte> _loca;
    private readonly ReadOnlyMemory<byte> _glyf;
    private readonly ReadOnlyMemory<byte> _hmtx;
    private readonly bool _longOffsets;
    private readonly int _longMetrics;

    private TrueTypeGlyphTable(SfntFile font, ReadOnlyMemory<byte> head, ReadOnlyMemory<byte> hhea, ReadOnlyMemory<byte> maxp, ReadOnlyMemory<byte> loca, ReadOnlyMemory<byte> glyf, int count, bool longOffsets)
    {
        Font = font;
        HeadTable = head;
        HheaTable = hhea;
        MaxpTable = maxp;
        _loca = loca;
        _glyf = glyf;
        Count = count;
        _longOffsets = longOffsets;
        font.TryGetTable(SfntFile.Tag("hmtx"), out _hmtx);
        _longMetrics = Math.Clamp((int)BinaryPrimitives.ReadUInt16BigEndian(hhea.Span[34..]), 1, count);
    }

    /// <summary>Gets the program's table directory.</summary>
    public SfntFile Font { get; }

    /// <summary>Gets the <c>head</c> table, at least 54 bytes long.</summary>
    public ReadOnlyMemory<byte> HeadTable { get; }

    /// <summary>Gets the <c>hhea</c> table, at least 36 bytes long.</summary>
    public ReadOnlyMemory<byte> HheaTable { get; }

    /// <summary>Gets the <c>maxp</c> table, at least 6 bytes long.</summary>
    public ReadOnlyMemory<byte> MaxpTable { get; }

    /// <summary>Gets the number of glyphs (<c>maxp</c> <c>numGlyphs</c>), at least 1.</summary>
    public int Count { get; }

    /// <summary>Gets the length of the <c>glyf</c> table, which the descriptions of distinct glyphs share without overlapping.</summary>
    public int GlyphDataLength => _glyf.Length;

    /// <summary>Gets the units per em (<c>head</c> <c>unitsPerEm</c>).</summary>
    public int UnitsPerEm => BinaryPrimitives.ReadUInt16BigEndian(HeadTable.Span[18..]);

    /// <summary>Reads the glyph tables of a TrueType program.</summary>
    /// <param name="font">The program's table directory.</param>
    /// <returns>The tables, or <see langword="null"/> when the program has no usable <c>head</c>, <c>hhea</c>, <c>maxp</c>, <c>loca</c> and <c>glyf</c>.</returns>
    public static TrueTypeGlyphTable? Open(SfntFile font)
    {
        if (!font.TryGetTable(SfntFile.Tag("head"), out ReadOnlyMemory<byte> head) || head.Length < 54
            || !font.TryGetTable(SfntFile.Tag("hhea"), out ReadOnlyMemory<byte> hhea) || hhea.Length < 36
            || !font.TryGetTable(SfntFile.Tag("maxp"), out ReadOnlyMemory<byte> maxp) || maxp.Length < 6
            || !font.TryGetTable(SfntFile.Tag("loca"), out ReadOnlyMemory<byte> loca)
            || !font.TryGetTable(SfntFile.Tag("glyf"), out ReadOnlyMemory<byte> glyf))
        {
            return null;
        }

        int count = BinaryPrimitives.ReadUInt16BigEndian(maxp.Span[4..]);
        bool longOffsets = BinaryPrimitives.ReadInt16BigEndian(head.Span[50..]) != 0;
        if (count == 0 || loca.Length < (count + 1) * (longOffsets ? 4 : 2))
        {
            return null;
        }

        return new TrueTypeGlyphTable(font, head, hhea, maxp, loca, glyf, count, longOffsets);
    }

    /// <summary>The bytes of one glyph description; empty when the glyph has no outline, or its id or offsets are out of range.</summary>
    /// <param name="glyph">The glyph id.</param>
    /// <returns>The description.</returns>
    public ReadOnlySpan<byte> Data(int glyph) =>
        (uint)glyph < (uint)Count ? TrueTypeSubsetter.GlyphData(_glyf.Span, _loca.Span, _longOffsets, glyph) : [];

    /// <summary>The advance width and left side bearing of a glyph, from the long metrics or the trailing left side bearings.</summary>
    /// <param name="glyph">The glyph id.</param>
    /// <returns>The metrics; zero where <c>hmtx</c> is too short.</returns>
    public (ushort Advance, short Bearing) Metrics(int glyph)
    {
        ReadOnlySpan<byte> hmtx = _hmtx.Span;
        int advanceAt = Math.Min(glyph, _longMetrics - 1) * 4;
        int bearingAt = glyph < _longMetrics ? (glyph * 4) + 2 : (_longMetrics * 4) + ((glyph - _longMetrics) * 2);
        ushort advance = advanceAt + 2 <= hmtx.Length ? BinaryPrimitives.ReadUInt16BigEndian(hmtx[advanceAt..]) : (ushort)0;
        short bearing = bearingAt + 2 <= hmtx.Length ? BinaryPrimitives.ReadInt16BigEndian(hmtx[bearingAt..]) : (short)0;
        return (advance, bearing);
    }
}

/// <summary>The glyphs of a TrueType program being written, asked for once each, in order (<see cref="TrueTypeSubsetter.Assemble"/>).</summary>
internal interface ITrueTypeGlyphSource
{
    /// <summary>Gets the number of glyphs.</summary>
    int Count { get; }

    /// <summary>Gives one glyph.</summary>
    /// <param name="index">The glyph's id in the program written.</param>
    /// <returns>Its description, components numbered in the program written, and its horizontal metrics.</returns>
    TrueTypeGlyph Get(int index);
}

/// <summary>A glyph of a TrueType program being written: its description and its horizontal metrics.</summary>
/// <param name="Data">The glyph description, its composite components numbered in the program written.</param>
/// <param name="Advance">The advance width.</param>
/// <param name="Bearing">The left side bearing.</param>
internal readonly record struct TrueTypeGlyph(byte[] Data, ushort Advance, short Bearing);
