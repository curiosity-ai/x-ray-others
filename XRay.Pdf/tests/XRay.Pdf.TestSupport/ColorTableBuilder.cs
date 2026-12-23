using System.Buffers.Binary;
using System.IO.Compression;

namespace XRay.Pdf.TestSupport;

/// <summary>
/// Synthesized color tables: a <c>COLR</c> version 1 table that uses every paint format, version 0 records, a
/// <c>CPAL</c> table, <c>sbix</c> strikes and <c>CBLC</c>/<c>CBDT</c> strikes with every index subtable format, and small PNG files;
/// plus <see cref="Font"/>, which puts them in a TrueType program with rectangle glyphs to clip to. Linked into the fuzz project
/// as its templates and seeds.
/// </summary>
/// <remarks>OpenType specification, "COLR", "CPAL", "sbix", "CBLC" and "CBDT"; ISO/IEC 15948 (PNG).</remarks>
public static class ColorTableBuilder
{
    /// <summary>The glyph ids of the synthesized font: 1 and 2 are rectangles the paints clip to, the others color glyphs.</summary>
    public const int LayersGlyph = 10, MultiplyGlyph = 11, ReuseGlyph = 12, XorGlyph = 13, Version0Glyph = 20, GlyphCount = 21;

    /// <summary>
    /// A TrueType program of <see cref="GlyphCount"/> glyphs mapping <c>A</c> to <see cref="LayersGlyph"/>, <c>B</c>, <c>C</c>,
    /// <c>D</c> to the next three and <c>E</c> to <see cref="Version0Glyph"/>, with the given extra tables (a <see langword="null"/>
    /// value removes a table, such as <c>glyf</c> for a bitmap-only program).
    /// </summary>
    public static byte[] Font(params (string Tag, byte[]? Table)[] tables)
    {
        var builder = new TrueTypeBuilder
        {
            Name = "BroadsideColor",
            Cmap = TrueTypeBuilder.CmapTable((3, 1, TrueTypeBuilder.Format4((0x20, 0x20, 3 - 0x20), (0x41, 0x44, LayersGlyph - 0x41), (0x45, 0x45, Version0Glyph - 0x45)))),
        };
        builder.Glyphs.Add([]);
        builder.Glyphs.Add(TrueTypeBuilder.Rectangle(100, 0, 500, 700));
        builder.Glyphs.Add(TrueTypeBuilder.Rectangle(300, 200, 900, 600));
        for (int glyph = 3; glyph < GlyphCount; glyph++)
        {
            builder.Glyphs.Add(glyph is LayersGlyph or Version0Glyph ? TrueTypeBuilder.Rectangle(0, 0, 1000, 700) : []);
        }

        builder.Metrics = [.. Enumerable.Repeat(((ushort)1000, (short)0), GlyphCount)];
        foreach ((string tag, byte[]? table) in tables)
        {
            builder.Overrides[tag] = table;
        }

        return builder.Build();
    }

    /// <summary>A CPAL version 0 table: palettes of RGBA colors (<c>0xRRGGBBAA</c>), all of the first one's length.</summary>
    public static byte[] Cpal(params uint[][] palettes)
    {
        ArgumentNullException.ThrowIfNull(palettes);
        int entries = palettes[0].Length;
        var table = new Writer();
        table.U16(0).U16(entries).U16(palettes.Length).U16(entries * palettes.Length).U32(12 + (2 * palettes.Length));
        for (int palette = 0; palette < palettes.Length; palette++)
        {
            table.U16(palette * entries);
        }

        foreach (uint[] palette in palettes)
        {
            foreach (uint rgba in palette)
            {
                table.U8((int)((rgba >> 8) & 0xFF)).U8((int)((rgba >> 16) & 0xFF)).U8((int)(rgba >> 24)).U8((int)(rgba & 0xFF));
            }
        }

        return table.ToArray();
    }

    /// <summary>The default palette: red, green, blue, half-transparent yellow.</summary>
    public static byte[] Cpal() => Cpal([0xFF0000FF, 0x00FF00FF, 0x0000FFFF, 0xFFFF0080]);

    /// <summary>A COLR version 0 table: base glyph <see cref="Version0Glyph"/> with glyph 1 in palette entry 0 and glyph 2 in the text color.</summary>
    public static byte[] ColrV0()
    {
        var table = new Writer();
        table.U16(0).U16(1).U32(14).U32(20).U16(2);
        table.U16(Version0Glyph).U16(0).U16(2);
        table.U16(1).U16(0).U16(2).U16(0xFFFF);
        return table.ToArray();
    }

    /// <summary>
    /// A COLR version 1 table using every paint format 1 to 32: <see cref="LayersGlyph"/> is one layer per format (gradients in
    /// every extend mode, every transform), <see cref="MultiplyGlyph"/> and <see cref="XorGlyph"/> composite two glyphs,
    /// <see cref="ReuseGlyph"/> translates <see cref="LayersGlyph"/> through <c>PaintColrGlyph</c>; a ClipList gives the first three
    /// a box; the version 0 record of <see cref="ColrV0"/> is kept.
    /// </summary>
    public static byte[] ColrV1()
    {
        var table = new Writer();
        table.U16(1).U16(1).U32(34).U32(40).U16(2);
        int baseList = table.Reserve32(), layerList = table.Reserve32(), clipList = table.Reserve32();
        table.U32(0).U32(0);
        table.U16(Version0Glyph).U16(0).U16(2);
        table.U16(1).U16(0).U16(2).U16(0xFFFF);

        // Layers of the layers glyph: one per paint format.
        List<Action<Writer>> layers =
        [
            w => Glyph(w, 1, s => s.U8(2).U16(0).F2Dot14(1)),
            w => Glyph(w, 2, s => s.U8(3).U16(3).F2Dot14(0.5).U32(0)),
            w => Glyph(w, 1, s => Gradient(s, 4, 0, variable: false, (0, 0), (500, 0), (0, 500))),
            w => Glyph(w, 1, s => Gradient(s, 5, 1, variable: true, (0, 0), (200, 100), (0, 300))),
            w => Glyph(w, 2, s => Radial(s, 6, 2, variable: false)),
            w => Glyph(w, 2, s => Radial(s, 7, 0, variable: true)),
            w => Glyph(w, 1, s => Sweep(s, 8, 0, variable: false)),
            w => Glyph(w, 1, s => Sweep(s, 9, 2, variable: true)),
            w => Transform(w, 12, t => t.Fixed(1).Fixed(0).Fixed(0.2).Fixed(1).Fixed(10).Fixed(20)),
            w => Transform(w, 13, t => t.Fixed(0.9).Fixed(0).Fixed(0).Fixed(0.9).Fixed(0).Fixed(0).U32(0)),
        ];
        foreach ((int format, Action<Writer> fields) in (ReadOnlySpan<(int, Action<Writer>)>)
        [
            (14, f => f.I16(30).I16(-40)), (15, f => f.I16(30).I16(-40).U32(0)),
            (16, f => f.F2Dot14(0.5).F2Dot14(1.5)), (17, f => f.F2Dot14(0.5).F2Dot14(1.5).U32(0)),
            (18, f => f.F2Dot14(0.5).F2Dot14(0.75).I16(500).I16(350)), (19, f => f.F2Dot14(0.5).F2Dot14(0.75).I16(500).I16(350).U32(0)),
            (20, f => f.F2Dot14(0.8)), (21, f => f.F2Dot14(0.8).U32(0)),
            (22, f => f.F2Dot14(0.8).I16(500).I16(350)), (23, f => f.F2Dot14(0.8).I16(500).I16(350).U32(0)),
            (24, f => f.F2Dot14(0.25)), (25, f => f.F2Dot14(0.25).U32(0)),
            (26, f => f.F2Dot14(-0.5).I16(500).I16(350)), (27, f => f.F2Dot14(-0.5).I16(500).I16(350).U32(0)),
            (28, f => f.F2Dot14(0.1).F2Dot14(-0.1)), (29, f => f.F2Dot14(0.1).F2Dot14(-0.1).U32(0)),
            (30, f => f.F2Dot14(0.1).F2Dot14(0.2).I16(500).I16(350)), (31, f => f.F2Dot14(0.1).F2Dot14(0.2).I16(500).I16(350).U32(0)),
        ])
        {
            layers.Add(w => Wrapped(w, format, fields));
        }

        // BaseGlyphList: four glyphs, their paints after it.
        table.Patch32(baseList, table.Length);
        int listStart = table.Length;
        int[] glyphs = [LayersGlyph, MultiplyGlyph, ReuseGlyph, XorGlyph];
        table.U32(glyphs.Length);
        int[] records = new int[glyphs.Length];
        for (int index = 0; index < glyphs.Length; index++)
        {
            table.U16(glyphs[index]);
            records[index] = table.Reserve32();
        }

        table.Patch32(records[0], table.Length - listStart);
        table.U8(1).U8(layers.Count).U32(0);
        table.Patch32(records[1], table.Length - listStart);
        Composite(table, 23);
        table.Patch32(records[2], table.Length - listStart);
        int translate = table.Length;
        table.U8(14);
        int child = table.Reserve24();
        table.I16(100).I16(0);
        table.Patch24(child, table.Length - translate);
        table.U8(11).U16(LayersGlyph);
        table.Patch32(records[3], table.Length - listStart);
        Composite(table, 11);

        // LayerList.
        table.Patch32(layerList, table.Length);
        int layerStart = table.Length;
        table.U32(layers.Count);
        int[] layerOffsets = [.. layers.Select(_ => table.Reserve32())];
        for (int index = 0; index < layers.Count; index++)
        {
            table.Patch32(layerOffsets[index], table.Length - layerStart);
            layers[index](table);
        }

        // ClipList: glyphs 10 to 12 share a format 1 box; 13 has a format 2 box.
        table.Patch32(clipList, table.Length);
        int clipStart = table.Length;
        table.U8(1).U32(2);
        table.U16(LayersGlyph).U16(ReuseGlyph);
        int box1 = table.Reserve24();
        table.U16(XorGlyph).U16(XorGlyph);
        int box2 = table.Reserve24();
        table.Patch24(box1, table.Length - clipStart);
        table.U8(1).I16(-100).I16(-200).I16(1100).I16(900);
        table.Patch24(box2, table.Length - clipStart);
        table.U8(2).I16(0).I16(0).I16(1000).I16(700).U32(0);
        return table.ToArray();
    }

    /// <summary>An sbix table of two strikes (20 and 109 pixels per em) over <paramref name="glyphCount"/> glyphs: glyph 4 a PNG in both, glyph 5 a <c>dupe</c> of it, glyph 6 a <c>tiff</c> (no color).</summary>
    public static byte[] Sbix(int glyphCount)
    {
        var table = new Writer();
        table.U16(1).U16(1).U32(2);
        int[] strikes = [table.Reserve32(), table.Reserve32()];
        foreach ((int ppem, int index) in (ReadOnlySpan<(int, int)>)[(20, 0), (109, 1)])
        {
            int start = table.Length;
            table.Patch32(strikes[index], start);
            table.U16(ppem).U16(72);
            int[] offsets = [.. Enumerable.Range(0, glyphCount + 1).Select(_ => table.Reserve32())];
            for (int glyph = 0; glyph <= glyphCount; glyph++)
            {
                table.Patch32(offsets[glyph], table.Length - start);
                if (glyph == glyphCount)
                {
                    break;
                }

                byte[] png = Png(ppem, ppem, 0xFF8000FF);
                switch (glyph)
                {
                    case 4:
                        table.I16(0).I16(-ppem / 5).Tag("png ").Bytes(png);
                        break;
                    case 5:
                        table.I16(0).I16(0).Tag("dupe").U16(4);
                        break;
                    case 6:
                        table.I16(0).I16(0).Tag("tiff").Bytes([1, 2, 3, 4]);
                        break;
                }
            }
        }

        return table.ToArray();
    }

    /// <summary>
    /// CBLC and CBDT tables of one strike of <paramref name="ppem"/> pixels per em, with one index subtable per format: format 1
    /// (glyph 4, image format 17), 2 (glyph 5, format 19 with the subtable's metrics), 3 (glyph 6, format 18), 4 (glyph 7, format
    /// 17) and 5 (glyphs 8 and 9, format 19).
    /// </summary>
    public static (byte[] Cblc, byte[] Cbdt) Cbdt(int ppem = 109)
    {
        byte[] png = Png(ppem, ppem, 0x0080FFFF);
        var data = new Writer();
        data.U16(3).U16(0);
        int Small()
        {
            int offset = data.Length;
            data.U8(ppem).U8(ppem).U8(0).U8(ppem * 4 / 5).U8(ppem).U32(png.Length).Bytes(png);
            return offset;
        }

        int Big()
        {
            int offset = data.Length;
            data.U8(ppem).U8(ppem).U8(0).U8(ppem * 4 / 5).U8(ppem).U8(0).U8(0).U8(ppem).U32(png.Length).Bytes(png);
            return offset;
        }

        int Bare()
        {
            int offset = data.Length;
            data.U32(png.Length).Bytes(png);
            return offset;
        }

        int image1 = Small(), image2 = Bare(), image3 = Big(), image4 = Small(), image5a = Bare(), image5b = Bare();
        int bareSize = image5b - image5a;

        var index = new Writer();
        index.U16(3).U16(0).U32(1);
        int arrayOffset = index.Reserve32();
        index.U32(0).U32(5).U32(0);
        for (int metric = 0; metric < 24; metric++)
        {
            index.U8(0);
        }

        index.U16(4).U16(9).U8(ppem).U8(ppem).U8(32).U8(1);
        int array = index.Length;
        index.Patch32(arrayOffset, array);
        (int First, int Last)[] ranges = [(4, 4), (5, 5), (6, 6), (7, 7), (8, 9)];
        int[] headers = new int[ranges.Length];
        foreach ((int first, int last) in ranges)
        {
            index.U16(first).U16(last);
            headers[Array.IndexOf(ranges, (first, last))] = index.Reserve32();
        }

        void Header(int number, int indexFormat, int imageFormat, int imageData)
        {
            index.Patch32(headers[number], index.Length - array);
            index.U16(indexFormat).U16(imageFormat).U32(imageData);
        }

        void BigMetrics() => index.U8(ppem).U8(ppem).U8(0).U8(ppem * 4 / 5).U8(ppem).U8(0).U8(0).U8(ppem);

        Header(0, 1, 17, image1);
        index.U32(0).U32(image2 - image1);
        Header(1, 2, 19, image2);
        index.U32(image3 - image2);
        BigMetrics();
        Header(2, 3, 18, image3);
        index.U16(0).U16(image4 - image3);
        Header(3, 4, 17, image4);
        index.U32(1).U16(7).U16(0).U16(0).U16(image5a - image4);
        Header(4, 5, 19, image5a);
        index.U32(bareSize);
        BigMetrics();
        index.U32(2).U16(8).U16(9);
        return (index.ToArray(), data.ToArray());
    }

    /// <summary>A truecolor-with-alpha PNG file of one color (<c>0xRRGGBBAA</c>), with a transparent border column on the left.</summary>
    public static byte[] Png(int width, int height, uint rgba)
    {
        using var raw = new MemoryStream();
        using (var zlib = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] row = new byte[1 + (width * 4)];
            for (int x = 1; x < width; x++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(row.AsSpan(1 + (x * 4)), rgba);
            }

            for (int y = 0; y < height; y++)
            {
                zlib.Write(row);
            }
        }

        var png = new Writer();
        png.Bytes([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 6;
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", raw.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Writer png, string type, byte[] data)
    {
        byte[] typed = [.. System.Text.Encoding.ASCII.GetBytes(type), .. data];
        png.U32(data.Length).Bytes(typed).U32((int)Crc32(typed));
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
        }

        return ~crc;
    }

    private static void Glyph(Writer w, int glyph, Action<Writer> paint)
    {
        int start = w.Length;
        w.U8(10);
        int child = w.Reserve24();
        w.U16(glyph);
        w.Patch24(child, w.Length - start);
        paint(w);
    }

    private static void Wrapped(Writer w, int format, Action<Writer> fields)
    {
        int start = w.Length;
        w.U8(format);
        int child = w.Reserve24();
        fields(w);
        w.Patch24(child, w.Length - start);
        Glyph(w, 2, s => s.U8(2).U16(2).F2Dot14(1));
    }

    private static void Transform(Writer w, int format, Action<Writer> affine)
    {
        int start = w.Length;
        w.U8(format);
        int child = w.Reserve24();
        int transform = w.Reserve24();
        w.Patch24(transform, w.Length - start);
        affine(w);
        w.Patch24(child, w.Length - start);
        Glyph(w, 1, s => s.U8(2).U16(1).F2Dot14(1));
    }

    private static void Composite(Writer w, int mode)
    {
        int start = w.Length;
        w.U8(32);
        int source = w.Reserve24();
        w.U8(mode);
        int backdrop = w.Reserve24();
        w.Patch24(source, w.Length - start);
        Glyph(w, 1, s => s.U8(2).U16(0).F2Dot14(1));
        w.Patch24(backdrop, w.Length - start);
        Glyph(w, 2, s => s.U8(2).U16(2).F2Dot14(1));
    }

    private static void Gradient(Writer w, int format, int extend, bool variable, (int X, int Y) p0, (int X, int Y) p1, (int X, int Y) p2)
    {
        int start = w.Length;
        w.U8(format);
        int line = w.Reserve24();
        w.I16(p0.X).I16(p0.Y).I16(p1.X).I16(p1.Y).I16(p2.X).I16(p2.Y);
        if (variable)
        {
            w.U32(0);
        }

        w.Patch24(line, w.Length - start);
        ColorLine(w, extend, variable);
    }

    private static void Radial(Writer w, int format, int extend, bool variable)
    {
        int start = w.Length;
        w.U8(format);
        int line = w.Reserve24();
        w.I16(400).I16(350).U16(0).I16(600).I16(350).U16(400);
        if (variable)
        {
            w.U32(0);
        }

        w.Patch24(line, w.Length - start);
        ColorLine(w, extend, variable);
    }

    private static void Sweep(Writer w, int format, int extend, bool variable)
    {
        int start = w.Length;
        w.U8(format);
        int line = w.Reserve24();
        w.I16(500).I16(350).F2Dot14(0).F2Dot14(1);
        if (variable)
        {
            w.U32(0);
        }

        w.Patch24(line, w.Length - start);
        ColorLine(w, extend, variable);
    }

    /// <summary>Three stops: red at 0, blue at 0.5 (half transparent), green at 1 (stored out of order).</summary>
    private static void ColorLine(Writer w, int extend, bool variable)
    {
        w.U8(extend).U16(3);
        foreach ((double offset, int palette, double alpha) in (ReadOnlySpan<(double, int, double)>)[(0, 0, 1), (1, 1, 1), (0.5, 2, 0.5)])
        {
            w.F2Dot14(offset).U16(palette).F2Dot14(alpha);
            if (variable)
            {
                w.U32(0);
            }
        }
    }

    /// <summary>A big-endian byte writer with placeholders patched later.</summary>
    private sealed class Writer
    {
        private readonly List<byte> _bytes = [];

        public int Length => _bytes.Count;

        public Writer U8(int value)
        {
            _bytes.Add((byte)value);
            return this;
        }

        public Writer U16(int value) => U8(value >> 8).U8(value);

        public Writer I16(int value) => U16(value & 0xFFFF);

        public Writer U32(int value) => U16(value >> 16).U16(value);

        public Writer Fixed(double value) => U32((int)Math.Round(value * 65536));

        public Writer F2Dot14(double value) => I16((int)Math.Round(value * 16384));

        public Writer Tag(string tag) => Bytes(System.Text.Encoding.ASCII.GetBytes(tag));

        public Writer Bytes(ReadOnlySpan<byte> bytes)
        {
            foreach (byte value in bytes)
            {
                _bytes.Add(value);
            }

            return this;
        }

        public int Reserve24()
        {
            int position = Length;
            U8(0).U8(0).U8(0);
            return position;
        }

        public int Reserve32()
        {
            int position = Length;
            U32(0);
            return position;
        }

        public void Patch24(int position, int value)
        {
            _bytes[position] = (byte)(value >> 16);
            _bytes[position + 1] = (byte)(value >> 8);
            _bytes[position + 2] = (byte)value;
        }

        public void Patch32(int position, int value)
        {
            Patch24(position + 1, value & 0xFFFFFF);
            _bytes[position] = (byte)(value >> 24);
        }

        public byte[] ToArray() => [.. _bytes];
    }
}
