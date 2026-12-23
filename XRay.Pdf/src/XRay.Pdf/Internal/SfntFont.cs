// Derived from Fop.Render.Pdf.Native.TrueTypeFont of the C# port of Apache FOP, licensed to the Apache Software
// Foundation under the Apache License, Version 2.0 (see NOTICE and LICENSE-Apache-2.0.txt).
// Changed: reads font collections, character maps of format 12 and therefore characters above U+FFFF, bounds-checks
// every table, looks characters up by binary search, and reports a damaged font instead of returning null.

using System.Buffers.Binary;
using System.Text;

namespace XRay.Pdf.Internal;

/// <summary>What embedding needs of a TrueType or OpenType font: character map, widths and descriptor metrics.</summary>
internal sealed class SfntFont
{
    private const uint TrueTypeVersion = 0x00010000, AppleTrueType = 0x74727565, Cff = 0x4F54544F, Collection = 0x74746366;

    private readonly ushort[] _advances;
    private readonly int _unitsPerEm;
    private readonly CharacterMap _characters;

    private SfntFont(byte[] data, Dictionary<string, (int Offset, int Length)> tables, bool isCff)
    {
        Data    = data;
        Tables  = tables;
        IsCff   = isCff;

        var head = Table("head", 54);
        var hhea = Table("hhea", 36);
        var hmtx = Table("hmtx", 4);

        _unitsPerEm = Math.Max((ushort)1, U16(head, 18));
        GlyphCount  = Math.Max(1, (int)U16(Table("maxp", 6), 4));
        LongOffsets = U16(head, 50) != 0;
        Bounds      = [Scale(I16(head, 36)), Scale(I16(head, 38)), Scale(I16(head, 40)), Scale(I16(head, 42))];
        Ascent      = Scale(I16(hhea, 4));
        Descent     = Scale(I16(hhea, 6));
        CapHeight   = (int)(Ascent * 0.7);

        int metrics = Math.Clamp((int)U16(hhea, 34), 1, hmtx.Length / 4);
        _advances = new ushort[metrics];
        for (int i = 0; i < metrics; i++) _advances[i] = U16(hmtx, i * 4);

        if (tables.ContainsKey("OS/2") && Table("OS/2", 0) is { Length: >= 90 } os2 && U16(os2, 0) >= 2 && I16(os2, 88) > 0)
            CapHeight = Scale(I16(os2, 88));
        if (tables.ContainsKey("post") && Table("post", 0) is { Length: >= 16 } post)
        {
            ItalicAngle = BinaryPrimitives.ReadInt32BigEndian(post[4..]) / 65536.0;
            FixedPitch  = BinaryPrimitives.ReadUInt32BigEndian(post[12..]) != 0;
        }

        _characters = CharacterMap.Read(Table("cmap", 4));
        Name        = ReadPostScriptName();
    }

    public byte[] Data { get; }
    public IReadOnlyDictionary<string, (int Offset, int Length)> Tables { get; }
    public bool IsCff { get; }
    public bool LongOffsets { get; }
    public int GlyphCount { get; }
    public int[] Bounds { get; }
    public int Ascent { get; }
    public int Descent { get; }
    public int CapHeight { get; }
    public double ItalicAngle { get; }
    public bool FixedPitch { get; }
    public string Name { get; }

    public static SfntFont Read(byte[] data, int collectionIndex = 0)
    {
        try
        {
            int at = 0;
            uint version = BinaryPrimitives.ReadUInt32BigEndian(data);
            if (version == Collection)
            {
                uint count = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8));
                if ((uint)collectionIndex >= count) throw new PdfWriterException($"The font collection has {count} fonts, not one with index {collectionIndex}.");
                at      = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(12 + collectionIndex * 4)));
                version = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
            }

            if (version is not (TrueTypeVersion or AppleTrueType or Cff)) throw new PdfWriterException("The data is not a TrueType or OpenType font.");

            var tables = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
            int tableCount = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at + 4));
            for (int i = 0; i < tableCount; i++)
            {
                var record = data.AsSpan(at + 12 + i * 16, 16);
                uint offset = BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
                if (offset >= data.Length) continue;
                uint length = Math.Min(BinaryPrimitives.ReadUInt32BigEndian(record[12..]), (uint)data.Length - offset);
                tables[Encoding.Latin1.GetString(record[..4])] = ((int)offset, (int)length);
            }

            bool cff = tables.ContainsKey("CFF ") && !tables.ContainsKey("glyf");
            if (!cff && !(tables.ContainsKey("glyf") && tables.ContainsKey("loca"))) throw new PdfWriterException("The font has no outlines that can be embedded.");
            return new SfntFont(data, tables, cff);
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            throw new PdfWriterException("The font is damaged.", e);
        }
    }

    /// <summary>The glyph of a character, 0 when the font has none.</summary>
    public int GlyphOf(int character)
    {
        int glyph = _characters.Find(character);
        return glyph < GlyphCount ? glyph : 0;
    }

    /// <summary>A glyph's advance width in thousandths of the font size.</summary>
    public int WidthOf(int glyph) => Scale(_advances[Math.Min(glyph, _advances.Length - 1)]);

    public ReadOnlySpan<byte> Table(string tag, int minimumLength)
    {
        if (!Tables.TryGetValue(tag, out var table) || table.Length < minimumLength)
            throw new PdfWriterException($"The font's '{tag}' table is missing or too short.");
        return Data.AsSpan(table.Offset, table.Length);
    }

    private int Scale(int units) => (int)Math.Round(units * 1000.0 / _unitsPerEm);

    private string ReadPostScriptName()
    {
        string name = "";
        if (Tables.ContainsKey("name") && Table("name", 0) is { Length: >= 6 } table)
        {
            int storage = U16(table, 4);
            for (int i = 0, count = U16(table, 2); i < count && 18 + i * 12 <= table.Length && name.Length == 0; i++)
            {
                var record = table.Slice(6 + i * 12, 12);
                int length = U16(record, 8), at = storage + U16(record, 10);
                if (U16(record, 6) != 6 || at + length > table.Length) continue;
                name = (U16(record, 0) == 1 ? Encoding.Latin1 : Encoding.BigEndianUnicode).GetString(table.Slice(at, length));
            }
        }

        name = string.Concat(name.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));
        return name.Length == 0 ? "Embedded" : name[..Math.Min(name.Length, 60)];
    }

    private static ushort U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data[at..]);
    private static short I16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt16BigEndian(data[at..]);

    /// <summary>The Unicode character map, as sorted ranges.</summary>
    private sealed class CharacterMap(List<CharacterMap.Range> ranges)
    {
        // Glyphs is null when the range counts up from FirstGlyph.
        internal readonly record struct Range(int First, int Last, int FirstGlyph, ushort[]? Glyphs);

        public int Find(int character)
        {
            int low = 0, high = ranges.Count - 1;
            while (low <= high)
            {
                int middle = (low + high) / 2;
                var range = ranges[middle];
                if (character < range.First) high = middle - 1;
                else if (character > range.Last) low = middle + 1;
                else return range.Glyphs is { } glyphs ? glyphs[character - range.First] : range.FirstGlyph + character - range.First;
            }

            return 0;
        }

        public static CharacterMap Read(ReadOnlySpan<byte> cmap)
        {
            int best = -1, bestScore = 0;
            for (int i = 0, count = U16(cmap, 2); i < count && 12 + i * 8 <= cmap.Length; i++)
            {
                uint at = BinaryPrimitives.ReadUInt32BigEndian(cmap[(8 + i * 8)..]);
                if (at + 6 > cmap.Length) continue;
                int format = U16(cmap, (int)at);
                int score = (U16(cmap, 4 + i * 8), U16(cmap, 6 + i * 8), format) switch
                {
                    (3, 10, 12) or (0, _, 12) => 5,
                    (3, 1, 4)                 => 4,
                    (0, _, 4 or 6)            => 3,
                    (3, 0, 4)                 => 2,
                    (_, _, 0 or 4 or 6)       => 1,
                    _                         => 0,
                };
                if (score > bestScore) (best, bestScore) = ((int)at, score);
            }

            var ranges = new List<Range>();
            if (best >= 0)
            {
                var table = cmap[best..];
                switch (U16(table, 0))
                {
                    case 0:  ReadBytes(table, ranges); break;
                    case 4:  ReadSegments(table, ranges); break;
                    case 6:  ReadTrimmed(table, ranges); break;
                    case 12: ReadGroups(table, ranges); break;
                }
            }

            ranges.Sort((a, b) => a.First.CompareTo(b.First));
            return new CharacterMap(ranges);
        }

        private static void ReadBytes(ReadOnlySpan<byte> table, List<Range> ranges)
        {
            var glyphs = new ushort[256];
            for (int i = 0; i < 256 && 6 + i < table.Length; i++) glyphs[i] = table[6 + i];
            ranges.Add(new Range(0, 255, 0, glyphs));
        }

        private static void ReadTrimmed(ReadOnlySpan<byte> table, List<Range> ranges)
        {
            int first = U16(table, 6), count = Math.Min((int)U16(table, 8), (table.Length - 10) / 2);
            if (count <= 0) return;
            var glyphs = new ushort[count];
            for (int i = 0; i < count; i++) glyphs[i] = U16(table, 10 + i * 2);
            ranges.Add(new Range(first, first + count - 1, 0, glyphs));
        }

        private static void ReadSegments(ReadOnlySpan<byte> table, List<Range> ranges)
        {
            int segments = U16(table, 6) / 2, starts = 16 + segments * 2, deltas = starts + segments * 2, offsets = deltas + segments * 2;
            int next = 0;
            for (int s = 0; s < segments; s++)
            {
                int last = U16(table, 14 + s * 2), first = U16(table, starts + s * 2), delta = U16(table, deltas + s * 2), offset = U16(table, offsets + s * 2);
                if (last < first || first < next) continue; // overlapping segments would multiply the work
                next = last + 1;
                var glyphs = new ushort[last - first + 1];
                for (int c = first; c <= last; c++)
                {
                    int glyph = c;
                    if (offset != 0)
                    {
                        int at = offsets + s * 2 + offset + (c - first) * 2;
                        glyph = at + 2 <= table.Length ? U16(table, at) : 0;
                        if (glyph == 0) continue;
                    }

                    glyphs[c - first] = (ushort)(glyph + delta);
                }

                ranges.Add(new Range(first, last, 0, glyphs));
            }
        }

        private static void ReadGroups(ReadOnlySpan<byte> table, List<Range> ranges)
        {
            uint groups = Math.Min(BinaryPrimitives.ReadUInt32BigEndian(table[12..]), (uint)(table.Length - 16) / 12);
            for (int i = 0; i < groups; i++)
            {
                var group = table.Slice(16 + i * 12, 12);
                uint first = BinaryPrimitives.ReadUInt32BigEndian(group), last = BinaryPrimitives.ReadUInt32BigEndian(group[4..]), glyph = BinaryPrimitives.ReadUInt32BigEndian(group[8..]);
                if (last > 0x10FFFF || first > last || glyph > ushort.MaxValue) continue;
                ranges.Add(new Range((int)first, (int)last, (int)glyph, null));
            }
        }
    }
}
