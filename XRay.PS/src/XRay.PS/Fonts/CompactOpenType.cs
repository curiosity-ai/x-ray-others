using System.Buffers.Binary;
using XRay.PS.Internal;

namespace XRay.PS.Fonts;

/// <summary>Rewrites an OpenType font whose glyphs are in a CFF table as a TrueType font, the only
/// kind the metrics, PDF and raster code reads.</summary>
internal static class CompactOpenType
{
    /// <summary>The font as TrueType; <paramref name="data"/> itself when it is not an OpenType font
    /// with CFF outlines, or is damaged.</summary>
    public static byte[] ToTrueType(byte[] data)
    {
        if (data.Length < 12 || !data.AsSpan(0, 4).SequenceEqual("OTTO"u8))
            return data;
        var tables = new List<(string Tag, byte[] Blob)>();
        byte[]? compact = null, head = null, maxp = null;
        int count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4));
        for (int i = 0; i < count && 12 + (i + 1) * 16 <= data.Length; i++)
        {
            var record = data.AsSpan(12 + i * 16, 16);
            string tag = Py.Latin1String(record[..4]);
            uint offset = BinaryPrimitives.ReadUInt32BigEndian(record[8..]), length = BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            if ((long)offset + length > data.Length)
                return data;
            // The others say nothing this package reads, and a hostile directory could repeat them.
            if (tag is not ("CFF " or "OS/2" or "cmap" or "head" or "hhea" or "hmtx" or "maxp" or "name" or "post") || tables.Exists(t => t.Tag == tag))
                continue;
            byte[] blob = data.AsSpan((int)offset, (int)length).ToArray();
            if (tag == "CFF ")
                compact ??= blob;
            else
                tables.Add((tag, blob));
            head = tag == "head" ? blob : head;
            maxp = tag == "maxp" ? blob : maxp;
        }
        if (compact is null || head is not { Length: >= 54 } || maxp is not { Length: >= 6 } || CompactFont.Read(compact) is not [var font, ..])
            return data;

        int glyphs = Math.Min(font.GlyphCount, BinaryPrimitives.ReadUInt16BigEndian(maxp.AsSpan(4)));
        var glyf = new MemoryStream();
        byte[] loca = new byte[(glyphs + 1) * 4];
        int points = 0, contours = 0;
        for (int gid = 0; gid < glyphs; gid++)
        {
            Guard.Check();
            var shape = font.Draw(gid);
            points = Math.Max(points, ProgramFont.WriteGlyph(glyf, shape.Contours, 1).Points);
            contours = Math.Max(contours, shape.Contours.Count);
            BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan((gid + 1) * 4), (uint)glyf.Length);
        }
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(50), 1); // four-byte offsets in loca
        byte[] profile = new byte[32]; // a version 1.0 table; that of a CFF font stops at the glyph count
        BinaryPrimitives.WriteUInt32BigEndian(profile, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(profile.AsSpan(4), (ushort)glyphs);
        BinaryPrimitives.WriteUInt16BigEndian(profile.AsSpan(6), (ushort)Math.Min(points, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16BigEndian(profile.AsSpan(8), (ushort)Math.Min(contours, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16BigEndian(profile.AsSpan(14), 2);
        tables.RemoveAll(t => t.Tag == "maxp");
        tables.Add(("maxp", profile));
        tables.Add(("glyf", glyf.ToArray()));
        tables.Add(("loca", loca));
        tables.Sort((a, b) => string.CompareOrdinal(a.Tag, b.Tag));
        return TtfSubset.Assemble(tables);
    }
}
