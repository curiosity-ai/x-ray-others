using System.Globalization;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Graphics;

namespace XRay.Pdf.Fonts.Color;

/// <summary>
/// A font program's <c>COLR</c> table: which glyphs are color glyphs and the paint graph each one draws, decoded on request from
/// the table's bytes, which it keeps a reference to.
/// </summary>
/// <remarks>
/// <para>
/// OpenType specification, "COLR — Color Table": version 0 (base glyph and layer records) and version 1 (<c>BaseGlyphList</c>,
/// <c>LayerList</c>, <c>ClipList</c>, paint formats 1 to 32). A version 1 glyph wins over a version 0 record for the same glyph.
/// Variable paint formats are read at the default instance: their <c>varIndexBase</c> and the item variation store are ignored.
/// </para>
/// <para>
/// Hostile data is bounded: every offset and count is checked against the table, a paint graph deeper than
/// <see cref="MaxDepth"/>, larger than <see cref="MaxNodes"/> nodes, or with a cycle (a paint, layer list or <c>PaintColrGlyph</c>
/// reaching itself) is invalid. A malformed header makes the whole table unusable; a malformed glyph only that glyph, which
/// <see cref="GetPaint"/> reports.
/// </para>
/// <para>ISO 32000-2 §9.6.4: read to write the program's color glyphs as Type 3 glyph procedures.</para>
/// </remarks>
internal sealed class ColrTable
{
    /// <summary>The palette index that means the text's current fill color.</summary>
    public const int Foreground = 0xFFFF;

    /// <summary>The deepest a paint graph may nest.</summary>
    public const int MaxDepth = 64;

    /// <summary>The most nodes (paints and color stops) one glyph's graph may decode to.</summary>
    public const int MaxNodes = 10_000;

    private readonly ReadOnlyMemory<byte> _data;
    private readonly long _baseRecords;
    private readonly int _baseRecordCount;
    private readonly long _layerRecords;
    private readonly int _layerRecordCount;
    private readonly long _baseGlyphList;
    private readonly long _baseGlyphCount;
    private readonly long _layerList;
    private readonly long _layerCount;
    private readonly long _clipList;
    private readonly long _clipCount;

    private ColrTable(ReadOnlyMemory<byte> data, int version, (long Offset, int Count) baseRecords, (long Offset, int Count) layerRecords, (long Offset, long Count) baseGlyphs, (long Offset, long Count) layers, (long Offset, long Count) clips)
    {
        _data = data;
        Version = version;
        (_baseRecords, _baseRecordCount) = baseRecords;
        (_layerRecords, _layerRecordCount) = layerRecords;
        (_baseGlyphList, _baseGlyphCount) = baseGlyphs;
        (_layerList, _layerCount) = layers;
        (_clipList, _clipCount) = clips;
    }

    /// <summary>Gets the table's version: 0 or 1.</summary>
    public int Version { get; }

    /// <summary>
    /// Reads the table's header and checks that its record arrays and lists lie in the table; <see langword="null"/> with a
    /// <see cref="FontDiagnostics.ColorGlyphTableInvalid"/> diagnostic when they do not or the version is unknown.
    /// </summary>
    public static ColrTable? Read(ReadOnlyMemory<byte> table, FontProgramContext context)
    {
        try
        {
            var reader = new ColorTableReader(table.Span);
            int version = reader.U16(0);
            if (version > 1)
            {
                throw new InvalidDataException($"its version is {version}, not 0 or 1");
            }

            int baseCount = reader.U16(2);
            long baseOffset = reader.U32(4);
            long layerOffset = reader.U32(8);
            int layerCount = reader.U16(12);
            if (baseCount > 0)
            {
                reader.Require(baseOffset, baseCount * 6L);
            }

            if (layerCount > 0)
            {
                reader.Require(layerOffset, layerCount * 4L);
            }

            (long, long) baseGlyphs = default, layers = default, clips = default;
            if (version == 1)
            {
                long list = reader.U32(14);
                if (list != 0)
                {
                    baseGlyphs = (list, reader.U32(list));
                    reader.Require(list + 4, baseGlyphs.Item2 * 6);
                }

                list = reader.U32(18);
                if (list != 0)
                {
                    layers = (list, reader.U32(list));
                    reader.Require(list + 4, layers.Item2 * 4);
                }

                list = reader.U32(22);
                if (list != 0)
                {
                    if (reader.U8(list) != 1)
                    {
                        throw new InvalidDataException($"its ClipList has format {reader.U8(list)}, not 1");
                    }

                    clips = (list, reader.U32(list + 1));
                    reader.Require(list + 5, clips.Item2 * 7);
                }
            }

            return new ColrTable(table, version, (baseOffset, baseCount), (layerOffset, layerCount), baseGlyphs, layers, clips);
        }
        catch (InvalidDataException problem)
        {
            context.Report(FontDiagnostics.ColorGlyphTableInvalid, DiagnosticSeverity.Warning, $"The COLR table is malformed: {problem.Message}. Its glyphs are written without color.");
            return null;
        }
    }

    /// <summary>Whether <paramref name="glyphId"/> is a base glyph of the version 1 list or of a version 0 record.</summary>
    public bool HasColor(int glyphId) => FindBaseGlyph(glyphId) >= 0 || FindBaseRecord(glyphId) >= 0;

    /// <summary>The base glyphs of both versions, in table order (version 1 first): every glyph <see cref="HasColor"/> accepts.</summary>
    public IEnumerable<int> BaseGlyphs()
    {
        for (long index = 0; index < _baseGlyphCount; index++)
        {
            yield return new ColorTableReader(_data.Span).U16(_baseGlyphList + 4 + (index * 6));
        }

        for (int index = 0; index < _baseRecordCount; index++)
        {
            yield return new ColorTableReader(_data.Span).U16(_baseRecords + (index * 6L));
        }
    }

    /// <summary>
    /// Decodes the paint graph of <paramref name="glyphId"/>: <see langword="null"/> when it is no color glyph, or, with
    /// <paramref name="problem"/> set, when its graph is malformed (the caller reports it and draws the glyph's outline instead).
    /// </summary>
    public ColrPaint? GetPaint(int glyphId, out string? problem)
    {
        problem = null;
        try
        {
            var decoder = new Decoder(this);
            long v1 = FindBaseGlyph(glyphId);
            if (v1 >= 0)
            {
                return decoder.BaseGlyph(glyphId, v1, 0);
            }

            long v0 = FindBaseRecord(glyphId);
            return v0 >= 0 ? decoder.Version0(v0) : null;
        }
        catch (InvalidDataException failure)
        {
            problem = string.Create(CultureInfo.InvariantCulture, $"the paint graph of glyph {glyphId} is malformed: {failure.Message}");
            return null;
        }
    }

    /// <summary>The clip box the version 1 <c>ClipList</c> gives <paramref name="glyphId"/>, in font units.</summary>
    /// <returns><see langword="false"/> when the table has none for it (or it is malformed).</returns>
    public bool TryGetClipBox(int glyphId, out PdfRectangle box)
    {
        box = default;
        var reader = new ColorTableReader(_data.Span);
        long low = 0, high = _clipCount - 1;
        while (low <= high)
        {
            long middle = (low + high) / 2;
            long record = _clipList + 5 + (middle * 7);
            if (glyphId < reader.U16(record))
            {
                high = middle - 1;
            }
            else if (glyphId > reader.U16(record + 2))
            {
                low = middle + 1;
            }
            else
            {
                long clip = _clipList + reader.U24(record + 4);
                if (clip + 9 > reader.Length || reader.U8(clip) is not (1 or 2))
                {
                    return false;
                }

                box = new PdfRectangle(reader.I16(clip + 1), reader.I16(clip + 3), reader.I16(clip + 5), reader.I16(clip + 7));
                return true;
            }
        }

        return false;
    }

    /// <summary>The offset of the version 1 paint record of a glyph (binary search over the sorted <c>BaseGlyphList</c>), or -1.</summary>
    private long FindBaseGlyph(int glyphId)
    {
        var reader = new ColorTableReader(_data.Span);
        long low = 0, high = _baseGlyphCount - 1;
        while (low <= high)
        {
            long middle = (low + high) / 2;
            long record = _baseGlyphList + 4 + (middle * 6);
            int found = reader.U16(record);
            if (found == glyphId)
            {
                return record;
            }

            (low, high) = found < glyphId ? (middle + 1, high) : (low, middle - 1);
        }

        return -1;
    }

    /// <summary>The offset of the version 0 base glyph record of a glyph (binary search over the sorted records), or -1.</summary>
    private long FindBaseRecord(int glyphId)
    {
        var reader = new ColorTableReader(_data.Span);
        int low = 0, high = _baseRecordCount - 1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            long record = _baseRecords + (middle * 6L);
            int found = reader.U16(record);
            if (found == glyphId)
            {
                return record;
            }

            (low, high) = found < glyphId ? (middle + 1, high) : (low, middle - 1);
        }

        return -1;
    }

    /// <summary>Decodes one glyph's graph, counting nodes and tracking the paints and glyphs being decoded to stop cycles.</summary>
    private sealed class Decoder(ColrTable table)
    {
        private readonly HashSet<long> _active = [];
        private readonly HashSet<int> _glyphs = [];
        private int _nodes;

        public ColrLayersPaint Version0(long record)
        {
            var reader = new ColorTableReader(table._data.Span);
            int first = reader.U16(record + 2);
            int count = reader.U16(record + 4);
            if (first + count > table._layerRecordCount)
            {
                throw new InvalidDataException($"its layers {first} to {first + count - 1} pass the {table._layerRecordCount} layer records");
            }

            var layers = new ColrPaint[count];
            for (int index = 0; index < count; index++)
            {
                long layer = table._layerRecords + ((first + index) * 4L);
                Count(2);
                layers[index] = new ColrGlyphPaint(reader.U16(layer), new ColrSolidPaint(reader.U16(layer + 2), 1));
            }

            return new ColrLayersPaint(layers);
        }

        public ColrPaint BaseGlyph(int glyphId, long record, int depth)
        {
            if (!_glyphs.Add(glyphId))
            {
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"PaintColrGlyph reaches glyph {glyphId} from itself"));
            }

            var reader = new ColorTableReader(table._data.Span);
            ColrPaint paint = Paint(table._baseGlyphList + reader.U32(record + 2), depth);
            _glyphs.Remove(glyphId);
            return paint;
        }

        private void Count(int nodes)
        {
            _nodes += nodes;
            if (_nodes > MaxNodes)
            {
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"it decodes to more than {MaxNodes} paints and color stops"));
            }
        }

        private ColrPaint Paint(long offset, int depth)
        {
            if (depth > MaxDepth)
            {
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"it nests deeper than {MaxDepth} paints"));
            }

            if (!_active.Add(offset))
            {
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"the paint at offset {offset} reaches itself"));
            }

            Count(1);
            ColrPaint paint = Decode(offset, depth + 1);
            _active.Remove(offset);
            return paint;
        }

        private ColrPaint Decode(long p, int depth)
        {
            var reader = new ColorTableReader(table._data.Span);
            int format = reader.U8(p);
            switch (format)
            {
                case 1:
                    {
                        int count = reader.U8(p + 1);
                        long first = reader.U32(p + 2);
                        if (first + count > table._layerCount)
                        {
                            throw new InvalidDataException($"PaintColrLayers names layers {first} to {first + count - 1} of a LayerList of {table._layerCount}");
                        }

                        var layers = new ColrPaint[count];
                        for (int index = 0; index < count; index++)
                        {
                            layers[index] = Paint(table._layerList + reader.U32(table._layerList + 4 + ((first + index) * 4)), depth);
                        }

                        return new ColrLayersPaint(layers);
                    }

                case 2 or 3:
                    return new ColrSolidPaint(reader.U16(p + 1), reader.F2Dot14(p + 3));
                case 4 or 5:
                    return new ColrLinearGradientPaint(
                        ColorLine(p + reader.U24(p + 1), format == 5),
                        new PathPoint(reader.I16(p + 4), reader.I16(p + 6)),
                        new PathPoint(reader.I16(p + 8), reader.I16(p + 10)),
                        new PathPoint(reader.I16(p + 12), reader.I16(p + 14)));
                case 6 or 7:
                    return new ColrRadialGradientPaint(
                        ColorLine(p + reader.U24(p + 1), format == 7),
                        new PathPoint(reader.I16(p + 4), reader.I16(p + 6)),
                        reader.U16(p + 8),
                        new PathPoint(reader.I16(p + 10), reader.I16(p + 12)),
                        reader.U16(p + 14));
                case 8 or 9:
                    return new ColrSweepGradientPaint(
                        ColorLine(p + reader.U24(p + 1), format == 9),
                        new PathPoint(reader.I16(p + 4), reader.I16(p + 6)),
                        reader.F2Dot14(p + 8) * 180,
                        reader.F2Dot14(p + 10) * 180);
                case 10:
                    return new ColrGlyphPaint(reader.U16(p + 4), Paint(p + reader.U24(p + 1), depth));
                case 11:
                    {
                        int glyph = reader.U16(p + 1);
                        long record = table.FindBaseGlyph(glyph);
                        return record < 0 ? new ColrLayersPaint([]) : BaseGlyph(glyph, record, depth);
                    }

                case 12 or 13:
                    {
                        long affine = p + reader.U24(p + 4);
                        var matrix = new Matrix(
                            reader.Fixed(affine), reader.Fixed(affine + 4), reader.Fixed(affine + 8), reader.Fixed(affine + 12), reader.Fixed(affine + 16), reader.Fixed(affine + 20));
                        return Transformed(p, matrix, depth);
                    }

                case 14 or 15:
                    return Transformed(p, Matrix.CreateTranslation(reader.I16(p + 4), reader.I16(p + 6)), depth);
                case 16 or 17:
                    return Transformed(p, Matrix.CreateScale(reader.F2Dot14(p + 4), reader.F2Dot14(p + 6)), depth);
                case 18 or 19:
                    return Transformed(p, AroundCenter(reader.F2Dot14(p + 4), 0, 0, reader.F2Dot14(p + 6), reader.I16(p + 8), reader.I16(p + 10)), depth);
                case 20 or 21:
                    return Transformed(p, Matrix.CreateScale(reader.F2Dot14(p + 4), reader.F2Dot14(p + 4)), depth);
                case 22 or 23:
                    {
                        double scale = reader.F2Dot14(p + 4);
                        return Transformed(p, AroundCenter(scale, 0, 0, scale, reader.I16(p + 6), reader.I16(p + 8)), depth);
                    }

                case 24 or 25 or 26 or 27:
                    {
                        double radians = reader.F2Dot14(p + 4) * Math.PI;
                        (double sin, double cos) = Math.SinCos(radians);
                        (int x, int y) = format >= 26 ? (reader.I16(p + 6), reader.I16(p + 8)) : (0, 0);
                        return Transformed(p, AroundCenter(cos, sin, -sin, cos, x, y), depth);
                    }

                case 28 or 29 or 30 or 31:
                    {
                        double xSkew = Math.Tan(reader.F2Dot14(p + 4) * Math.PI);
                        double ySkew = Math.Tan(reader.F2Dot14(p + 6) * Math.PI);
                        (int x, int y) = format >= 30 ? (reader.I16(p + 8), reader.I16(p + 10)) : (0, 0);
                        return Transformed(p, AroundCenter(1, ySkew, -xSkew, 1, x, y), depth);
                    }

                case 32:
                    return new ColrCompositePaint(Paint(p + reader.U24(p + 1), depth), reader.U8(p + 4), Paint(p + reader.U24(p + 5), depth));
                default:
                    throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"the paint at offset {p} has format {format}, not 1 to 32"));
            }
        }

        private ColrTransformPaint Transformed(long p, Matrix matrix, int depth)
        {
            if (!(double.IsFinite(matrix.A) && double.IsFinite(matrix.B) && double.IsFinite(matrix.C) && double.IsFinite(matrix.D)))
            {
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"the transform at offset {p} is not finite"));
            }

            return new ColrTransformPaint(matrix, Paint(p + new ColorTableReader(table._data.Span).U24(p + 1), depth));
        }

        /// <summary>A linear map (<c>x' = a x + c y</c>, <c>y' = b x + d y</c>) about a centre instead of the origin.</summary>
        private static Matrix AroundCenter(double a, double b, double c, double d, double x, double y) =>
            new(a, b, c, d, x - (a * x) - (c * y), y - (b * x) - (d * y));

        private ColrColorLine ColorLine(long offset, bool variable)
        {
            var reader = new ColorTableReader(table._data.Span);
            int extend = reader.U8(offset);
            int count = reader.U16(offset + 1);
            int size = variable ? 10 : 6;
            reader.Require(offset + 3, (long)count * size);
            Count(count);
            var stops = new ColrColorStop[count];
            for (int index = 0; index < count; index++)
            {
                long stop = offset + 3 + ((long)index * size);
                stops[index] = new ColrColorStop(reader.F2Dot14(stop), reader.U16(stop + 2), reader.F2Dot14(stop + 4));
            }

            return new ColrColorLine(extend, stops);
        }
    }
}
