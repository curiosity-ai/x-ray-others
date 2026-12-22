using System.Buffers.Binary;
using System.Globalization;
using XRay.PS.Internal;

namespace XRay.PS.Fonts;

/// <summary>The glyphs a document showed from a font its program supplied, collected as they are
/// shown and written as one TrueType font for the PDF and raster writers.</summary>
/// <remarks>
/// A PostScript font finds a glyph by name (or, in a CID font, by number), a TrueType font by
/// character. Each glyph is therefore given a character of its own: the Unicode character its name
/// stands for, or, when it has none or another glyph took it, one of the private use area. Text
/// commands hold these characters; <see cref="ToUnicode"/> says what they mean.
/// </remarks>
internal sealed class ProgramFont
{
    private const int MaxGlyphs = 8000; // what a format 4 character map can hold, one segment each

    internal sealed record Glyph(int Index, string Character, GlyphShape Shape);

    private readonly Dictionary<object, Glyph> _glyphs = [];
    private readonly List<Glyph> _ordered = [];
    private readonly HashSet<int> _taken = [];
    private readonly Dictionary<int, string> _toUnicode = [];
    private readonly Dictionary<int, double> _codeWidths = [];
    private readonly int _scale;
    private int _nextPrivate = 0xE000;
    private byte[]? _program;

    public ProgramFont(string name, int unitsPerEm)
    {
        Name = name;
        UnitsPerEm = Math.Clamp(unitsPerEm, 1, 16384);
        // Coordinates of a TrueType font are integers, those of a glyph need not be.
        _scale = Math.Max(1, 8192 / UnitsPerEm);
    }

    public string Name { get; }

    /// <summary>The units of the glyphs added.</summary>
    public int UnitsPerEm { get; }

    /// <summary>The units of <see cref="Program"/> and <see cref="CodeWidths"/>.</summary>
    public int ProgramUnitsPerEm => UnitsPerEm * _scale;

    /// <summary>Advances by character.</summary>
    public IReadOnlyDictionary<int, double> CodeWidths => _codeWidths;

    /// <summary>The text of the characters that do not stand for themselves.</summary>
    public IReadOnlyDictionary<int, string> ToUnicode => _toUnicode;

    /// <summary>The glyph stored under <paramref name="key"/>, drawn and given a character on its
    /// first use.</summary>
    /// <param name="key">What identifies the glyph and its description.</param>
    /// <param name="text">The text the glyph stands for; null when it is not known.</param>
    /// <param name="draw">Draws it.</param>
    public Glyph Get(object key, string? text, Func<GlyphShape> draw)
    {
        if (_glyphs.TryGetValue(key, out var known))
            return known;
        var shape = draw();
        if (_ordered.Count >= MaxGlyphs)
            return new Glyph(0, "", shape);
        var glyph = new Glyph(_ordered.Count + 1, Assign(text), shape);
        _glyphs[key] = glyph;
        _ordered.Add(glyph);
        _codeWidths[Py.Ord(glyph.Character)] = Coordinate(shape.AdvanceX, 0, ushort.MaxValue);
        _program = null;
        return glyph;
    }

    private string Assign(string? text)
    {
        if (text is { Length: 1 } && text[0] >= ' ' && text[0] is < '\u007F' or > '\u009F' && !char.IsSurrogate(text[0])
            && text[0] is < '\uE000' or > '\uF8FF' && _taken.Add(text[0]))
            return text;
        while (_nextPrivate <= 0xFFFF && !_taken.Add(_nextPrivate))
            _nextPrivate++;
        // Past the private use area, characters nothing else took: they are only labels.
        if (_nextPrivate == 0xF900)
            _nextPrivate = 0x3400;
        int code = _nextPrivate++;
        _taken.Add(code);
        _toUnicode[code] = text ?? "";
        return ((char)code).ToString(CultureInfo.InvariantCulture);
    }

    private int Coordinate(double value, int low = short.MinValue, int high = short.MaxValue) => Coordinate(value, _scale, low, high);

    private static int Coordinate(double value, int scale, int low, int high) =>
        double.IsFinite(value) ? (int)Math.Clamp(Math.Round(value * scale), low, high) : 0;

    /// <summary>The TrueType font of the glyphs collected so far.</summary>
    public byte[] Program => _program ??= Build();

    private byte[] Build()
    {
        var glyf = new MemoryStream();
        var loca = new List<uint> { 0, 0 }; // .notdef is empty
        var hmtx = new byte[(_ordered.Count + 1) * 4];
        int left = 0, bottom = 0, right = 0, top = 0, maxPoints = 0, maxContours = 0, widest = 0;
        var cmap = new Dictionary<int, int>();
        foreach (var glyph in _ordered)
        {
            Guard.Check();
            var (xMin, yMin, xMax, yMax, points) = WriteGlyph(glyf, glyph.Shape.Contours, _scale);
            left = Math.Min(left, xMin);
            bottom = Math.Min(bottom, yMin);
            right = Math.Max(right, xMax);
            top = Math.Max(top, yMax);
            maxPoints = Math.Max(maxPoints, points);
            maxContours = Math.Max(maxContours, glyph.Shape.Contours.Count);
            loca.Add((uint)glyf.Length);
            int advance = Coordinate(glyph.Shape.AdvanceX, 0, ushort.MaxValue);
            widest = Math.Max(widest, advance);
            BinaryPrimitives.WriteUInt16BigEndian(hmtx.AsSpan(glyph.Index * 4), (ushort)advance);
            BinaryPrimitives.WriteInt16BigEndian(hmtx.AsSpan(glyph.Index * 4 + 2), (short)xMin);
            cmap[Py.Ord(glyph.Character)] = glyph.Index;
        }
        var locaBytes = new byte[loca.Count * 4];
        for (int i = 0; i < loca.Count; i++)
            BinaryPrimitives.WriteUInt32BigEndian(locaBytes.AsSpan(i * 4), loca[i]);
        int em = ProgramUnitsPerEm;
        int ascent = top > 0 ? top : em * 3 / 4, descent = bottom < 0 ? bottom : -em / 4;
        ushort count = (ushort)(_ordered.Count + 1);
        byte[] head = Table(0x00010000, 0x00010000, 0, 0x5F0F3CF5, (ushort)3, (ushort)em, 0, 0, 0, 0,
            (short)left, (short)bottom, (short)right, (short)top, (ushort)0, (ushort)8, (short)2, (short)1, (short)0);
        byte[] hhea = Table(0x00010000, (short)ascent, (short)descent, (short)0, (ushort)widest, (short)left, (short)0, (short)right,
            (short)1, (short)0, (short)0, (short)0, (short)0, (short)0, (short)0, (short)0, count);
        byte[] maxp = Table(0x00010000, count, (ushort)Math.Min(maxPoints, ushort.MaxValue), (ushort)Math.Min(maxContours, ushort.MaxValue),
            (ushort)0, (ushort)0, (ushort)2, (ushort)0, (ushort)0, (ushort)0, (ushort)0, (ushort)0, (ushort)0, (ushort)0, (ushort)0);
        byte[] post = Table(0x00030000, 0, (short)(-em / 10), (short)(em / 20), 0, 0, 0, 0, 0);
        byte[] name = Table((ushort)0, (ushort)0, (ushort)6);
        byte[] os2 = Table((ushort)3, (short)(em / 2), (ushort)400, (ushort)5, (ushort)0,
            (short)(em / 2), (short)(em / 2), (short)0, (short)(em / 7), (short)(em / 2), (short)(em / 2), (short)0, (short)(em / 3),
            (short)(em / 20), (short)(em / 4), (short)0, 0, 0, (ushort)0, 1, 0, 0, 0, 0x20202020, (ushort)0x40, (ushort)0x20, (ushort)0xFFFF,
            (short)ascent, (short)descent, (short)0, (ushort)ascent, (ushort)-descent, 1, 0, (short)(em / 2), (short)ascent, (ushort)0, (ushort)0x20, (ushort)1);
        return TtfSubset.Assemble([("OS/2", os2), ("cmap", TtfSubset.BuildCmapTable(cmap)), ("glyf", glyf.ToArray()), ("head", head),
            ("hhea", hhea), ("hmtx", hmtx), ("loca", locaBytes), ("maxp", maxp), ("name", name), ("post", post)]);
    }

    private static byte[] Table(params object[] fields)
    {
        var ms = new MemoryStream();
        foreach (object field in fields)
        {
            long value = Convert.ToInt64(field, CultureInfo.InvariantCulture);
            for (int shift = field is int ? 24 : 8; shift >= 0; shift -= 8)
                ms.WriteByte((byte)(value >> shift));
        }
        return ms.ToArray();
    }

    /// <summary>Appends a glyph to a glyf table; nothing for one without contours.</summary>
    internal static (int XMin, int YMin, int XMax, int YMax, int Points) WriteGlyph(MemoryStream glyf, List<List<GlyphPoint>> contours, int scale)
    {
        var ends = new List<int>();
        var points = new List<(int X, int Y, bool On)>();
        foreach (var contour in contours)
        {
            if (contour.Count < 2 || points.Count + contour.Count > ushort.MaxValue || ends.Count >= short.MaxValue)
                continue;
            foreach (var p in contour)
                points.Add((Coordinate(p.X, scale, -16000, 16000), Coordinate(p.Y, scale, -16000, 16000), p.OnCurve));
            ends.Add(points.Count - 1);
        }
        if (points.Count == 0)
            return (0, 0, 0, 0, 0);
        int xMin = points.Min(p => p.X), yMin = points.Min(p => p.Y), xMax = points.Max(p => p.X), yMax = points.Max(p => p.Y);
        void Word(int value)
        {
            glyf.WriteByte((byte)(value >> 8));
            glyf.WriteByte((byte)value);
        }
        Word(ends.Count);
        Word(xMin);
        Word(yMin);
        Word(xMax);
        Word(yMax);
        foreach (int end in ends)
            Word(end);
        Word(0); // no instructions
        // Flags: 1 on the curve, 2 and 4 a one-byte x and y, 16 and 32 their sign, or no change.
        static (int Flag, int Size) Delta(int delta, int shortBit, int sameBit) =>
            delta == 0 ? (sameBit, 0) : Math.Abs(delta) < 256 ? (shortBit | (delta > 0 ? sameBit : 0), 1) : (0, 2);
        int x = 0, y = 0;
        foreach (var p in points)
        {
            glyf.WriteByte((byte)((p.On ? 1 : 0) | Delta(p.X - x, 2, 16).Flag | Delta(p.Y - y, 4, 32).Flag));
            (x, y) = (p.X, p.Y);
        }
        void Coordinates(Func<(int X, int Y, bool On), int> of)
        {
            int previous = 0;
            foreach (var p in points)
            {
                int delta = of(p) - previous;
                int size = Delta(delta, 2, 16).Size;
                if (size == 1)
                    glyf.WriteByte((byte)Math.Abs(delta));
                else if (size == 2)
                    Word(delta);
                previous = of(p);
            }
        }
        Coordinates(p => p.X);
        Coordinates(p => p.Y);
        while (glyf.Length % 4 != 0)
            glyf.WriteByte(0);
        return (xMin, yMin, xMax, yMax, points.Count);
    }
}
