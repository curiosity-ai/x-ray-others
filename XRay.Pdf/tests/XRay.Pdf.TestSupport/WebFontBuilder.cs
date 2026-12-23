using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace XRay.Pdf.TestSupport;

/// <summary>
/// Builds WOFF and WOFF2 files in memory for tests of the web font decoder, from tables given explicitly so a test can make any part
/// malformed. A test-only encoder: WOFF tables go through <see cref="ZLibStream"/>, the WOFF2 stream through <see cref="BrotliEncoder"/>.
/// Transformed tables are passed in already transformed; <c>tests/Corpus/generate.py</c> writes the glyf transform of the corpus files.
/// </summary>
/// <remarks>WOFF File Format 1.0 §4 and §5; WOFF File Format 2.0 §3.2, §4.1, §4.2 and §5.</remarks>
public static class WebFontBuilder
{
    private static readonly string[] KnownTags =
    [
        "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "cvt ", "fpgm", "glyf", "loca", "prep", "CFF ", "VORG", "EBDT",
        "EBLC", "gasp", "hdmx", "kern", "LTSH", "PCLT", "VDMX", "vhea", "vmtx", "BASE", "GDEF", "GPOS", "GSUB", "EBSC", "JSTF", "MATH",
        "CBDT", "CBLC", "COLR", "CPAL", "SVG ", "sbix", "acnt", "avar", "bdat", "bloc", "bsln", "cvar", "fdsc", "feat", "fmtx", "fvar",
        "gvar", "hsty", "just", "lcar", "mort", "morx", "opbd", "prop", "trak", "Zapf", "Silf", "Glat", "Gloc", "Feat", "Sill",
    ];

    /// <summary>The tables of an sfnt file, in its directory order.</summary>
    public static List<(string Tag, byte[] Data)> Tables(byte[] sfnt, int fontOffset = 0)
    {
        int count = BinaryPrimitives.ReadUInt16BigEndian(sfnt.AsSpan(fontOffset + 4));
        var tables = new List<(string, byte[])>(count);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> record = sfnt.AsSpan(fontOffset + 12 + (16 * i), 16);
            int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            tables.Add((Encoding.Latin1.GetString(record[..4]), sfnt.AsSpan(offset, length).ToArray()));
        }

        return tables;
    }

    /// <summary>A WOFF 1.0 file of an sfnt's tables, each compressed when that is smaller.</summary>
    public static byte[] Woff(byte[] sfnt) => Woff(BinaryPrimitives.ReadUInt32BigEndian(sfnt), [.. Tables(sfnt).Select(static t => new WoffTable(t.Tag, t.Data))]);

    /// <summary>A WOFF 1.0 file: the header, the entries in the order given, the tables 4-byte aligned.</summary>
    /// <param name="flavor">The sfnt version.</param>
    /// <param name="tables">The tables.</param>
    /// <param name="edit">Changes the header and directory before the file is returned (offsets as written).</param>
    public static byte[] Woff(uint flavor, IReadOnlyList<WoffTable> tables, Action<byte[]>? edit = null)
    {
        int offset = 44 + (20 * tables.Count);
        var directory = new List<byte>();
        var body = new List<byte>();
        uint totalSfnt = 12 + (16 * (uint)tables.Count);
        foreach (WoffTable table in tables)
        {
            byte[] stored = table.Stored ?? Compress(table.Data);
            if (table.Stored is null && stored.Length >= table.Data.Length)
            {
                stored = table.Data;
            }

            directory.AddRange(Encoding.Latin1.GetBytes(table.Tag));
            U32(directory, (uint)(offset + body.Count));
            U32(directory, (uint)stored.Length);
            U32(directory, table.OrigLength ?? (uint)table.Data.Length);
            U32(directory, 0);
            body.AddRange(stored);
            while (body.Count % 4 != 0)
            {
                body.Add(0);
            }

            totalSfnt += (uint)((table.Data.Length + 3) & ~3);
        }

        var file = new List<byte>();
        U32(file, 0x774F4646);
        U32(file, flavor);
        U32(file, (uint)(offset + body.Count));
        U16(file, tables.Count);
        U16(file, 0);
        U32(file, totalSfnt);
        U16(file, 1);
        U16(file, 0);
        file.AddRange(new byte[20]);
        file.AddRange(directory);
        file.AddRange(body);
        byte[] result = [.. file];
        edit?.Invoke(result);
        return result;
    }

    /// <summary>A WOFF2 file of an sfnt's tables with null transforms (glyf and loca version 3).</summary>
    public static byte[] Woff2(byte[] sfnt) =>
        Woff2(BinaryPrimitives.ReadUInt32BigEndian(sfnt), [.. Tables(sfnt).Select(static t => new Woff2Table(t.Tag, t.Data, t.Tag is "glyf" or "loca" ? 3 : 0))]);

    /// <summary>A WOFF2 file: the header, the directory in the order given, an optional collection directory, one Brotli stream.</summary>
    /// <param name="flavor">The sfnt version, or <c>ttcf</c> with <paramref name="collection"/>.</param>
    /// <param name="tables">The tables; a transformed one carries its transformed bytes.</param>
    /// <param name="collection">The fonts of a collection: each one's flavor and table indexes.</param>
    /// <param name="stream">Replaces the Brotli stream (given the uncompressed table data).</param>
    /// <param name="edit">Changes the file before it is returned.</param>
    public static byte[] Woff2(uint flavor, IReadOnlyList<Woff2Table> tables, IReadOnlyList<(uint Flavor, int[] Indexes)>? collection = null,
        Func<byte[], byte[]>? stream = null, Action<byte[]>? edit = null)
    {
        var directory = new List<byte>();
        var data = new List<byte>();
        foreach (Woff2Table table in tables)
        {
            int index = Array.IndexOf(KnownTags, table.Tag);
            directory.Add((byte)((index < 0 ? 63 : index) | (table.Version << 6)));
            if (index < 0)
            {
                directory.AddRange(Encoding.Latin1.GetBytes(table.Tag));
            }

            bool glyfOrLoca = table.Tag is "glyf" or "loca";
            bool transformed = glyfOrLoca ? table.Version != 3 : table.Version != 0;
            directory.AddRange(UIntBase128(table.OrigLength ?? (uint)(transformed ? table.Original?.Length ?? table.Data.Length : table.Data.Length)));
            if (transformed)
            {
                directory.AddRange(UIntBase128((uint)table.Data.Length));
            }

            data.AddRange(table.Data);
        }

        if (collection is not null)
        {
            U32(directory, 0x00010000);
            directory.AddRange(UInt255((ushort)collection.Count));
            foreach ((uint fontFlavor, int[] indexes) in collection)
            {
                directory.AddRange(UInt255((ushort)indexes.Length));
                U32(directory, fontFlavor);
                foreach (int index in indexes)
                {
                    directory.AddRange(UInt255((ushort)index));
                }
            }
        }

        byte[] compressed = stream is null ? Brotli([.. data]) : stream([.. data]);
        var file = new List<byte>();
        U32(file, 0x774F4632);
        U32(file, flavor);
        U32(file, (uint)(48 + directory.Count + compressed.Length));
        U16(file, tables.Count);
        U16(file, 0);
        U32(file, 0);
        U32(file, (uint)compressed.Length);
        U16(file, 1);
        U16(file, 0);
        file.AddRange(new byte[20]);
        file.AddRange(directory);
        file.AddRange(compressed);
        byte[] result = [.. file];
        edit?.Invoke(result);
        return result;
    }

    /// <summary>Compresses with Brotli at the default quality.</summary>
    public static byte[] Brotli(byte[] data)
    {
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            brotli.Write(data);
        }

        return output.ToArray();
    }

    /// <summary>Compresses with zlib (RFC 1950).</summary>
    public static byte[] Compress(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    /// <summary>A WOFF2 UIntBase128 (§3.1).</summary>
    public static byte[] UIntBase128(uint value)
    {
        var bytes = new List<byte> { (byte)(value & 0x7F) };
        for (value >>= 7; value != 0; value >>= 7)
        {
            bytes.Insert(0, (byte)(0x80 | (value & 0x7F)));
        }

        return [.. bytes];
    }

    /// <summary>A WOFF2 255UInt16 in its shortest form (§3.1).</summary>
    public static byte[] UInt255(ushort value) => value switch
    {
        < 253 => [(byte)value],
        < 506 => [255, (byte)(value - 253)],
        < 762 => [254, (byte)(value - 506)],
        _ => [253, (byte)(value >> 8), (byte)value],
    };

    /// <summary>
    /// A transformed "glyf" table (§5.1): the 36-byte header and the streams, in order; <paramref name="overlap"/> sets optionFlags
    /// bit 0 and appends the overlapSimpleBitmap.
    /// </summary>
    public static byte[] TransformedGlyf(int numGlyphs, int indexFormat, byte[] contours, byte[] points, byte[] flags, byte[] glyphs,
        byte[] composites, byte[] boxes, byte[] instructions, byte[]? overlap = null)
    {
        var result = new List<byte>();
        U16(result, 0);
        U16(result, overlap is null ? 0 : 1);
        U16(result, numGlyphs);
        U16(result, indexFormat);
        foreach (byte[] part in (byte[][])[contours, points, flags, glyphs, composites, boxes, instructions])
        {
            U32(result, (uint)part.Length);
        }

        foreach (byte[] part in (byte[][])[contours, points, flags, glyphs, composites, boxes, instructions, overlap ?? []])
        {
            result.AddRange(part);
        }

        return [.. result];
    }

    private static void U16(List<byte> bytes, int value)
    {
        bytes.Add((byte)(value >> 8));
        bytes.Add((byte)value);
    }

    private static void U32(List<byte> bytes, uint value)
    {
        bytes.Add((byte)(value >> 24));
        bytes.Add((byte)(value >> 16));
        bytes.Add((byte)(value >> 8));
        bytes.Add((byte)value);
    }
}

/// <summary>One table of a WOFF 1.0 file built by <see cref="WebFontBuilder.Woff(uint, IReadOnlyList{WoffTable}, Action{byte[]})"/>.</summary>
/// <param name="Tag">The tag.</param>
/// <param name="Data">The uncompressed table.</param>
/// <param name="Stored">The bytes to store instead of compressing <paramref name="Data"/>.</param>
/// <param name="OrigLength">The origLength to write instead of the data's length.</param>
public sealed record WoffTable(string Tag, byte[] Data, byte[]? Stored = null, uint? OrigLength = null);

/// <summary>One table of a WOFF2 file built by <see cref="WebFontBuilder.Woff2(uint, IReadOnlyList{Woff2Table}, IReadOnlyList{ValueTuple{uint, int[]}}, Func{byte[], byte[]}, Action{byte[]})"/>.</summary>
/// <param name="Tag">The tag.</param>
/// <param name="Data">The stored bytes: the table, or its transformed form.</param>
/// <param name="Version">The transform version (glyf and loca: 3 is the null transform; other tables: 0).</param>
/// <param name="Original">The untransformed table, whose length is the origLength of a transformed one.</param>
/// <param name="OrigLength">The origLength to write instead.</param>
public sealed record Woff2Table(string Tag, byte[] Data, int Version = 0, byte[]? Original = null, uint? OrigLength = null);
