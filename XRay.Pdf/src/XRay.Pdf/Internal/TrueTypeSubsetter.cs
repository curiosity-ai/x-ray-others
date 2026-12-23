// Derived from Fop.Render.Pdf.Native.TrueTypeSubsetter of the C# port of Apache FOP, licensed to the Apache Software
// Foundation under the Apache License, Version 2.0 (see NOTICE and LICENSE-Apache-2.0.txt).
// Changed: works on a parsed SfntFont (so also on a font of a collection), drops the tables a PDF does not use,
// ends the glyph data after the last kept glyph, and sets the font's checksum.

using System.Buffers.Binary;
using System.Text;

namespace XRay.Pdf.Internal;

/// <summary>
/// Reduces a TrueType font to the glyphs a document uses. A glyph keeps its number: the others become empty, so
/// widths and codes stay valid.
/// </summary>
internal static class TrueTypeSubsetter
{
    private static readonly string[] CopiedTables = ["cvt ", "fpgm", "hhea", "hmtx", "maxp", "prep"];

    public static byte[] Subset(SfntFont font, IEnumerable<int> glyphs)
    {
        try
        {
            var glyf = font.Table("glyf", 0);
            var loca = font.Table("loca", 0);
            int entry = font.LongOffsets ? 4 : 2;
            int count = Math.Min(font.GlyphCount, loca.Length / entry - 1);

            var kept = new SortedSet<int> { 0 };
            var open = new Stack<int>(glyphs.Append(0));
            while (open.TryPop(out int glyph))
            {
                kept.Add(glyph);
                foreach (int component in Components(Outline(glyf, loca, glyph, count, font.LongOffsets)))
                {
                    if (!kept.Contains(component)) open.Push(component);
                }
            }

            using var outlines = new MemoryStream();
            var offsets = new byte[(font.GlyphCount + 1) * 4];
            for (int glyph = 0; glyph < font.GlyphCount; glyph++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(offsets.AsSpan(glyph * 4), (uint)outlines.Length);
                if (!kept.Contains(glyph)) continue;
                outlines.Write(Outline(glyf, loca, glyph, count, font.LongOffsets));
                while (outlines.Length % 4 != 0) outlines.WriteByte(0);
            }

            BinaryPrimitives.WriteUInt32BigEndian(offsets.AsSpan(font.GlyphCount * 4), (uint)outlines.Length);

            byte[] head = font.Table("head", 54).ToArray();
            BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(8), 0);
            BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(50), 1);

            var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["glyf"] = outlines.ToArray(),
                ["loca"] = offsets,
                ["head"] = head,
            };
            foreach (string tag in CopiedTables)
            {
                if (font.Tables.ContainsKey(tag)) tables[tag] = font.Table(tag, 0).ToArray();
            }

            return Assemble(tables);
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            throw new PdfWriterException("The font's outlines are damaged.", e);
        }
    }

    /// <summary>Puts tables together to a font file.</summary>
    public static byte[] Assemble(SortedDictionary<string, byte[]> tables)
    {
        int power = (int)Math.Floor(Math.Log2(tables.Count)), range = (1 << power) * 16;
        int at = 12 + tables.Count * 16, size = at;
        foreach (byte[] table in tables.Values) size = checked(size + ((table.Length + 3) & ~3));

        var font = new byte[size];
        BinaryPrimitives.WriteUInt32BigEndian(font, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(4), (ushort)tables.Count);
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(6), (ushort)range);
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(8), (ushort)power);
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(10), (ushort)(tables.Count * 16 - range));

        int record = 12, headAt = 0;
        foreach (var (tag, table) in tables)
        {
            table.CopyTo(font, at);
            Encoding.ASCII.GetBytes(tag, font.AsSpan(record));
            BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(record + 4), Checksum(font.AsSpan(at, (table.Length + 3) & ~3)));
            BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(record + 8), (uint)at);
            BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(record + 12), (uint)table.Length);
            if (tag == "head") headAt = at;
            at     += (table.Length + 3) & ~3;
            record += 16;
        }

        BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(headAt + 8), unchecked(0xB1B0AFBA - Checksum(font)));
        return font;
    }

    private static ReadOnlySpan<byte> Outline(ReadOnlySpan<byte> glyf, ReadOnlySpan<byte> loca, int glyph, int count, bool longOffsets)
    {
        if (glyph >= count) return [];
        long start = Offset(loca, glyph, longOffsets), end = Math.Min(Offset(loca, glyph + 1, longOffsets), glyf.Length);
        return start < end ? glyf[(int)start..(int)end] : [];
    }

    private static long Offset(ReadOnlySpan<byte> loca, int glyph, bool longOffsets) =>
        longOffsets ? BinaryPrimitives.ReadUInt32BigEndian(loca[(glyph * 4)..]) : BinaryPrimitives.ReadUInt16BigEndian(loca[(glyph * 2)..]) * 2;

    /// <summary>The glyphs a composite glyph is made of.</summary>
    private static List<int> Components(ReadOnlySpan<byte> outline)
    {
        const int argumentsAreWords = 1, scale = 8, more = 0x20, twoScales = 0x40, matrix = 0x80;

        var components = new List<int>();
        if (outline.Length < 10 || BinaryPrimitives.ReadInt16BigEndian(outline) >= 0) return components;

        for (int at = 10; at + 4 <= outline.Length;)
        {
            int flags = BinaryPrimitives.ReadUInt16BigEndian(outline[at..]);
            components.Add(BinaryPrimitives.ReadUInt16BigEndian(outline[(at + 2)..]));
            at += 4 + ((flags & argumentsAreWords) != 0 ? 4 : 2);
            at += (flags & scale) != 0 ? 2 : (flags & twoScales) != 0 ? 4 : (flags & matrix) != 0 ? 8 : 0;
            if ((flags & more) == 0) break;
        }

        return components;
    }

    private static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        for (int i = 0; i + 4 <= data.Length; i += 4) sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(data[i..]));
        return sum;
    }
}
