using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace XRay.ThreeD.Tests;

/// <summary>Writes the few records of V7 and V8 files the tests need, from the layouts in the readers. The sample files cover the rest.</summary>
internal static class DgnBuilder
{
    // ------------------------------------------------------------------------------------------------------------
    // V7: little-endian 16-bit words, 32-bit numbers with the high word first, VAX D floats.

    public static byte[] Mid(int v) => [(byte)(v >> 16), (byte)(v >> 24), (byte)v, (byte)(v >> 8)];

    public static byte[] Vax(double v)
    {
        if (v == 0)
        {
            return new byte[8];
        }

        var bits = (ulong)BitConverter.DoubleToInt64Bits(v);
        var exponent = (int)((bits >> 52) & 0x7FF) - 1022 + 128;
        var d = (bits & 0x8000000000000000) | ((ulong)exponent << 55) | ((bits & 0xFFFFFFFFFFFFF) << 3);
        var result = new byte[8];
        for (var i = 0; i < 4; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2 * i), (ushort)(d >> (48 - 16 * i)));
        }

        return result;
    }

    public static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    public static byte[] U16(int v) => [(byte)v, (byte)(v >> 8)];

    /// <summary>A record with a display header; <paramref name="body"/> starts at byte 36.</summary>
    public static byte[] V7Element(int type, int level, byte[] body, int color = 0, int weight = 0, int style = 0, bool component = false, byte[]? linkages = null, int properties = 0)
    {
        var length = 36 + body.Length + (linkages?.Length ?? 0);
        var b = new byte[(length + 1) & ~1];
        b[0] = (byte)(level | (component ? 0x80 : 0));
        b[1] = (byte)type;
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), (ushort)((b.Length - 4) / 2));
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(30), (ushort)((36 + body.Length - 32) / 2));
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(32), (ushort)(properties | (linkages is null ? 0 : 0x0800)));
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(34), (ushort)(style | (weight << 3) | (color << 8)));
        body.CopyTo(b, 36);
        linkages?.CopyTo(b, 36 + body.Length);
        return b;
    }

    /// <summary>A header (cell, chain, text node ...) with the components behind it; the group length counts from byte 38.</summary>
    public static byte[] V7Group(int type, int level, byte[] rest, byte[][] children, bool component = false, byte[]? linkages = null)
    {
        var inside = Join(children);
        var probe = V7Element(type, level, Join(U16(0), rest), component: component, linkages: linkages);
        return Join(V7Element(type, level, Join(U16((probe.Length - 38 + inside.Length) / 2), rest), component: component, linkages: linkages), inside);
    }

    public static byte[] V7Points(params (int X, int Y)[] points) => Join(points.Select(p => Join(Mid(p.X), Mid(p.Y))).ToArray());

    public static byte[] V7Counted(params (int X, int Y)[] points) => Join(U16(points.Length), V7Points(points));

    public static byte[] V7Text(string text, int x, int y, int size, int justification = 2) =>
        Join([1, (byte)justification], Mid(size * 1000 / 6), Mid(size * 1000 / 6), Mid(0), Mid(x), Mid(y), [(byte)text.Length, 0], Encoding.Latin1.GetBytes(text));

    /// <summary>A design header (2D): <paramref name="sub"/> sub units in a master unit, <paramref name="uor"/> storage units in a sub unit.</summary>
    public static byte[] V7File(byte[][] records, int sub = 1, int uor = 1000, string master = "m ", string subLabel = "mm")
    {
        var header = new byte[1536];
        new byte[] { 0x08, 0x09, 0xFE, 0x02 }.CopyTo(header, 0);
        Mid(sub).CopyTo(header, 1112);
        Mid(uor).CopyTo(header, 1116);
        Encoding.ASCII.GetBytes(master).CopyTo(header, 1120);
        Encoding.ASCII.GetBytes(subLabel).CopyTo(header, 1122);
        return Join([header, .. records, [0xFF, 0xFF]]);
    }

    // ------------------------------------------------------------------------------------------------------------
    // V8: plain little-endian numbers in zlib pages of a compound file.

    public const uint HeaderBit = 0x20000000;
    public const uint ComponentBit = 0x40000000;

    public static byte[] F64(params double[] values)
    {
        var b = new byte[8 * values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(8 * i), values[i]);
        }

        return b;
    }

    public static byte[] U32(params uint[] values)
    {
        var b = new byte[4 * values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4 * i), values[i]);
        }

        return b;
    }

    /// <summary>An element with a display header; <paramref name="body"/> starts at 0x68.</summary>
    public static byte[] V8Element(uint typeWord, byte[] body, uint level = 64, uint color = 0, uint weight = 0, uint style = 0, uint properties = 0, bool is3D = false, byte[]? linkages = null, ulong id = 0)
    {
        var b = new byte[0x68 + body.Length + (linkages?.Length ?? 0)];
        BinaryPrimitives.WriteUInt32LittleEndian(b, typeWord);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), (uint)b.Length / 2);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), (uint)(0x68 + body.Length) / 2);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x0C), level);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(0x10), id);
        U32(properties | (is3D ? 0x0800u : 0), style, weight, color).CopyTo(b, 0x28);
        body.CopyTo(b, 0x68);
        linkages?.CopyTo(b, 0x68 + body.Length);
        return b;
    }

    public static byte[] V8Line(double x1, double y1, double x2, double y2, uint typeWord = 3, uint level = 64, uint color = 0, uint weight = 0, uint style = 0, uint properties = 0) =>
        V8Element(typeWord, F64(x1, y1, x2, y2), level, color, weight, style, properties);

    public static byte[] V8Points(params double[] xy) => Join(U32((uint)xy.Length / 2, 0), F64(xy));

    public static byte[] V8Group(uint type, byte[][] children, byte[]? linkages = null, uint color = 0, uint properties = 0, bool component = false) =>
        Join([V8Element(type | HeaderBit | (component ? ComponentBit : 0), U32((uint)children.Length, 0), color: color, properties: properties, linkages: linkages), .. children]);

    public static byte[] Linkage(int id, byte[] body)
    {
        var padded = new byte[(body.Length + 4 + 7) & ~7];
        padded[0] = (byte)(padded.Length / 2 - 1);
        padded[1] = 0x10;
        U16(id).CopyTo(padded, 2);
        body.CopyTo(padded, 4);
        return padded;
    }

    public static byte[] Name(string text, uint number = 1) => Linkage(0x56D2, Join(U32(number, (uint)text.Length), Encoding.Latin1.GetBytes(text)));

    public static byte[] Fill(uint color) => Linkage(0x0041, Join(U16(8), U16(0), U32(color, 0)));

    /// <summary>Shared cell definition (34) or instance (35) in the 3D form, which is the one definitions always have.</summary>
    public static byte[] V8SharedCell(uint type, string name, double[] matrix, double[] origin, byte[][]? children = null, bool component = false)
    {
        var body = new byte[0x98];
        U32((uint)(children?.Length ?? 0), 0).CopyTo(body, 0);
        F64(matrix).CopyTo(body, 0x38);
        F64(origin).CopyTo(body, 0x80);
        var word = type | (children is null ? 0 : HeaderBit) | (component ? ComponentBit : 0);
        return Join([V8Element(word, body, linkages: Name(name)), .. children ?? []]);
    }

    public static byte[] V8Level(uint id, string name, bool visible = true, uint color = 0)
    {
        var b = new byte[240];
        U32(DgnTableEntry, 0, 120, 1).CopyTo(b, 0);
        U32(id, 0, visible ? 0x00200000u : 0).CopyTo(b, 0x20);
        U32(color).CopyTo(b, 0x48);
        var all = Join(b, Name(name));
        U32((uint)all.Length / 2).CopyTo(all, 4);
        return all;
    }

    /// <summary>A point of a dimension; a text without the automatic flag 0x80 is where the offsets put it.</summary>
    internal readonly record struct DimensionPoint(double X, double Y, double Offset = 0, string? Text = null, int Flags = 0x80, double TextOffset = 0, int Z = 0);

    /// <summary>Witness lines on both sides, an arrow at both ends.</summary>
    public const uint DimensionEnds = 0xC00000 | 1 << 3 | 1 << 6;

    /// <summary>Texts 200 high and 200 wide, arrows 200 by 100, witness lines from 50 off the point to 100 past the line, texts 50 above it.</summary>
    private static readonly double[] DimensionSizes = [50, 100, 50, 50, 200, 200, 100, 0, 300];

    private static (byte[] Strings, int[] Offsets) DimensionStrings(DimensionPoint[] points)
    {
        var strings = new List<byte>();
        var offsets = points.Select(p =>
        {
            if (p.Text is null)
            {
                return 0xFFFF;
            }

            var at = strings.Count;
            strings.AddRange([0xFF, 0xFE, 1, 0, .. Encoding.Latin1.GetBytes(p.Text), 0]);
            return at;
        }).ToArray();
        return ([.. strings, 0, 0], offsets);
    }

    /// <summary>The optional block that names the unit of the values: units a metre as a ratio.</summary>
    private static byte[] DimensionUnit(double unitsPerMeter)
    {
        var b = new byte[40];
        b[0] = 20;
        b[1] = 9;
        F64(unitsPerMeter, 1).CopyTo(b, 24);
        return b;
    }

    public static byte[] V8Dimension(int kind, DimensionPoint[] points, uint flags = 0, uint ends = DimensionEnds, double unitsPerMeter = 0, double scale = 1, double[]? range = null)
    {
        const int Body = 0x68;
        var (strings, offsets) = DimensionStrings(points);
        var b = new byte[0x130 - Body + 0x30 * points.Length];
        b[0x85 - Body] = (byte)kind;
        b[0x87 - Body] = (byte)points.Length;
        F64(scale).CopyTo(b, 0x78 - Body);
        F64(200, 200).CopyTo(b, 0x98 - Body);
        F64(DimensionSizes).CopyTo(b, 0xC0 - Body);
        U32(flags, ends).CopyTo(b, 0x108 - Body);
        F64(1, 0, 0, 1).CopyTo(b, 0x110 - Body);
        for (var i = 0; i < points.Length; i++)
        {
            var at = 0x130 - Body + 0x30 * i;
            F64(points[i].X, points[i].Y, 0, points[i].Offset, points[i].TextOffset).CopyTo(b, at);
            U16(offsets[i]).CopyTo(b, at + 0x28);
            U16(points[i].Flags).CopyTo(b, at + 0x2A);
        }

        var body = Join(b, unitsPerMeter > 0 ? DimensionUnit(unitsPerMeter) : [], strings);
        var e = V8Element(33, Join(body, new byte[body.Length & 1]));
        range ??= [-1e6, -1e6, 1e6, 1e6];
        BinaryPrimitives.WriteInt64LittleEndian(e.AsSpan(0x38), (long)range[0]);
        BinaryPrimitives.WriteInt64LittleEndian(e.AsSpan(0x40), (long)range[1]);
        BinaryPrimitives.WriteInt64LittleEndian(e.AsSpan(0x50), (long)(range[2] - range[0]));
        BinaryPrimitives.WriteInt64LittleEndian(e.AsSpan(0x58), (long)(range[3] - range[1]));
        return e;
    }

    public static byte[] V7Dimension(int kind, DimensionPoint[] points, uint flags = 0, uint ends = DimensionEnds, double unitsPerMeter = 0, double scale = 1)
    {
        const int Body = 36;
        var (strings, offsets) = DimensionStrings(points);
        var b = new byte[136 - Body + 20 * points.Length];
        Vax(scale).CopyTo(b, 0);
        b[47 - Body] = (byte)kind;
        b[49 - Body] = (byte)points.Length;
        U32(200, 200).CopyTo(b, 56 - Body);
        U32([.. DimensionSizes.Select(v => (uint)v)]).CopyTo(b, 72 - Body);
        U32(flags, ends).CopyTo(b, 108 - Body);
        U32(int.MaxValue, 0, 0, int.MaxValue).CopyTo(b, 120 - Body);
        for (var i = 0; i < points.Length; i++)
        {
            var at = 136 - Body + 20 * i;
            U32((uint)(int)points[i].X, (uint)(int)points[i].Y, (uint)points[i].Z, (uint)(int)points[i].Offset).CopyTo(b, at);
            U16(offsets[i]).CopyTo(b, at + 16);
            U16(points[i].Flags).CopyTo(b, at + 18);
        }

        var body = Join(b, unitsPerMeter > 0 ? DimensionUnit(unitsPerMeter) : [], strings);
        var e = V7Element(33, 1, Join(body, new byte[body.Length & 1]));

        // The range: as wide as it can be, the first number of each with the sign bit turned.
        Join(Mid(0), Mid(0), Mid(0), Mid(-1), Mid(-1), Mid(-1)).CopyTo(e, 4);
        return e;
    }

    public static byte[] V8Cone(double x1, double y1, double r1, double x2, double y2, double r2, double height) =>
        V8Element(23, Join(U32(0, 0), F64(1, 0, 0, 0, x1, y1, 0, r1, x2, y2, height, r2)), is3D: true);

    /// <summary>A mesh: the header with its style, then a header and the values for each matrix (1: loops, 2: points).</summary>
    public static byte[] V8Mesh(uint style, double[] points, int[]? loops = null, int row = 1)
    {
        byte[] Matrix(uint tag, uint rowLength) => V8Element(101 | ComponentBit | HeaderBit, U32(1, 0, rowLength, tag));
        byte[] Values(uint type, int count, byte[] values) => V8Element(type | ComponentBit, Join(U32(0, (uint)count, 0, 0), values));
        return Join(
            V8Element(105 | HeaderBit, U32(loops is null ? 1u : 2u, style, 0, 0), is3D: true),
            loops is null ? [] : Join(Matrix(1, (uint)row), Values(102, loops.Length, U32([.. loops.Select(v => unchecked((uint)v))]))),
            Matrix(2, 3), Values(103, points.Length, F64(points)));
    }

    private const uint DgnTableEntry = 95;

    private static byte[] Zlib(byte[] data)
    {
        var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Fastest))
        {
            z.Write(data);
        }

        return output.ToArray();
    }

    private static byte[] Page(byte[] records)
    {
        var count = 0u;
        var framed = new MemoryStream();
        for (var at = 0; at < records.Length;)
        {
            var length = 2 * (int)BinaryPrimitives.ReadUInt32LittleEndian(records.AsSpan(at + 4));
            framed.Write(new byte[4]);
            framed.Write(records, at, length);
            at += length;
            count++;
        }

        return Join(U32(count, 0, 0, 0), Zlib(framed.ToArray()));
    }

    /// <summary>One model per entry, 1000 storage units to the metre unless <paramref name="numerator"/> / <paramref name="denominator"/> say otherwise.</summary>
    public static byte[] V8File(byte[][][] models, byte[][]? named = null, double numerator = 1, double denominator = 1, bool is3D = false, double[]? origin = null, double uor = 1000, (double, double)? storage = null)
    {
        var streams = new SortedDictionary<string, byte[]>(StringComparer.Ordinal) { ["Dgn~H"] = new byte[16] };
        if (named is not null)
        {
            streams["Dgn^Nm/$1"] = Page(Join(named));
        }

        for (var m = 0; m < models.Length; m++)
        {
            var header = new byte[0xF8];
            U32(66 | (is3D ? 0 : 0x00800000u), 0, 0xF8 / 2).CopyTo(header, 0);
            F64(numerator, denominator).CopyTo(header, 0x50);
            F64(origin ?? [0, 0, 0]).CopyTo(header, 0x70);
            F64(uor, storage?.Item1 ?? 0, storage?.Item2 ?? 0).CopyTo(header, 0xE0);
            header = Join(header, Name("Model " + (m + 1)), Name("m", 0x13));
            U32((uint)header.Length / 2).CopyTo(header, 4);

            // The reader finds the header by its attribute word count reaching the end of the stream; the length word at 8 frames it.
            streams[$"Dgn-Md/#{m:D6}/Dgn~Mh"] = Zlib(HeaderStream(header));
            streams[$"Dgn-Md/#{m:D6}/Dgn^G/$1"] = Page(Join(models[m]));
        }

        return Compound(streams);
    }

    private static byte[] HeaderStream(byte[] element) => Join(new byte[4], element);

    /// <summary>A version 3 compound file; every stream is padded to 4096 bytes so no mini stream is needed.</summary>
    public static byte[] Compound(SortedDictionary<string, byte[]> streams)
    {
        const int Sector = 512;
        var entries = new List<(string Name, byte Type, byte[] Data, List<int> Children)> { ("Root Entry", 5, [], []) };
        var folders = new Dictionary<string, int> { [""] = 0 };
        int Folder(string path)
        {
            if (!folders.TryGetValue(path, out var index))
            {
                var slash = path.LastIndexOf('/');
                var parent = Folder(slash < 0 ? "" : path[..slash]);
                index = entries.Count;
                entries.Add((path[(slash + 1)..], 1, [], []));
                entries[parent].Children.Add(index);
                folders[path] = index;
            }

            return index;
        }

        foreach (var (path, data) in streams)
        {
            var slash = path.LastIndexOf('/');
            var parent = Folder(slash < 0 ? "" : path[..slash]);
            entries[parent].Children.Add(entries.Count);
            entries.Add((path[(slash + 1)..], 2, data, []));
        }

        var body = new MemoryStream();
        var chains = new List<(int Start, int Count)>();
        int Append(byte[] data)
        {
            var start = (int)(body.Length / Sector);
            body.Write(data);
            body.Write(new byte[(Sector - data.Length % Sector) % Sector]);
            chains.Add((start, (int)(body.Length / Sector) - start));
            return start;
        }

        var starts = new int[entries.Count];
        for (var i = 0; i < starts.Length; i++)
        {
            if (entries[i].Type == 2)
            {
                var data = entries[i].Data;
                Array.Resize(ref data, Math.Max(4096, data.Length));
                starts[i] = Append(data);
            }
        }

        var directory = new byte[(entries.Count * 128 + Sector - 1) / Sector * Sector];
        for (var i = 0; i < entries.Count; i++)
        {
            var e = directory.AsSpan(i * 128, 128);
            Encoding.Unicode.GetBytes(entries[i].Name).CopyTo(e);
            U16(2 * entries[i].Name.Length + 2).CopyTo(e[64..]);
            e[66] = entries[i].Type;
            e[67] = 1;
            var siblings = entries.FirstOrDefault(x => x.Children.Contains(i)).Children;
            var next = siblings is null ? -1 : siblings.IndexOf(i) + 1 is var k && k < siblings.Count ? siblings[k] : -1;
            U32(uint.MaxValue, unchecked((uint)next), entries[i].Children.Count > 0 ? (uint)entries[i].Children[0] : uint.MaxValue).CopyTo(e[68..]);
            U32(entries[i].Type == 2 ? (uint)starts[i] : 0xFFFFFFFE, entries[i].Type == 2 ? (uint)Math.Max(4096, entries[i].Data.Length) : 0).CopyTo(e[116..]);
        }

        var directoryStart = Append(directory);
        var used = (int)(body.Length / Sector);
        var fatSectors = 1;
        while (fatSectors * 128 < used + fatSectors)
        {
            fatSectors++;
        }

        Assert.True(fatSectors <= 109);
        var fat = Enumerable.Repeat(uint.MaxValue, fatSectors * 128).ToArray();
        foreach (var (start, count) in chains)
        {
            for (var i = 0; i < count; i++)
            {
                fat[start + i] = i + 1 < count ? (uint)(start + i + 1) : 0xFFFFFFFE;
            }
        }

        for (var i = 0; i < fatSectors; i++)
        {
            fat[used + i] = 0xFFFFFFFD;
        }

        var header = Enumerable.Repeat((byte)0xFF, Sector).ToArray();
        new byte[0x4C].CopyTo(header, 0);
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(header, 0);
        Join(U16(0x3E), U16(3), U16(0xFFFE), U16(9), U16(6)).CopyTo(header, 0x18);
        U32((uint)fatSectors, (uint)directoryStart, 0, 4096, 0xFFFFFFFE, 0, 0xFFFFFFFE, 0).CopyTo(header, 0x2C);
        for (var i = 0; i < fatSectors; i++)
        {
            U32((uint)(used + i)).CopyTo(header, 0x4C + 4 * i);
        }

        return Join(header, body.ToArray(), U32(fat));
    }
}
