using System.Globalization;
using XRay.Pdf.Diagnostics;

namespace XRay.Pdf.Fonts.Color;

/// <summary>
/// A font program's <c>CBLC</c> and <c>CBDT</c> tables: color bitmap strikes, located through the <c>CBLC</c> index subtables and
/// read in place from <c>CBDT</c>.
/// </summary>
/// <remarks>
/// OpenType specification, "CBLC — Color Bitmap Location Table" (version 3.0; index subtable formats 1 to 5) and "CBDT — Color
/// Bitmap Data Table" (glyph image formats 17, 18 and 19: PNG data with small, big or index-given metrics). The monochrome and
/// greyscale formats of <c>EBDT</c> (1 to 9) are no color data. Only horizontal metrics are used.
/// <para>ISO 32000-2 §9.6.4: read to write the program's color glyphs as Type 3 glyph procedures.</para>
/// </remarks>
internal sealed class CbdtTable
{
    private readonly ReadOnlyMemory<byte> _locations;
    private readonly ReadOnlyMemory<byte> _data;
    private readonly Strike[] _strikes;
    private readonly int[] _sizes;

    private CbdtTable(ReadOnlyMemory<byte> locations, ReadOnlyMemory<byte> data, Strike[] strikes)
    {
        _locations = locations;
        _data = data;
        _strikes = strikes;
        _sizes = [.. strikes.Select(static strike => strike.PixelsPerEm)];
    }

    /// <summary>Gets the pixels per em of each strike, in table order.</summary>
    public ReadOnlySpan<int> StrikeSizes => _sizes;

    /// <summary>
    /// Reads the <c>CBLC</c> strikes and checks their index subtable arrays lie in the table; <see langword="null"/> with a
    /// <see cref="FontDiagnostics.ColorGlyphTableInvalid"/> diagnostic when they do not, or there is no strike.
    /// </summary>
    public static CbdtTable? Read(ReadOnlyMemory<byte> cblc, ReadOnlyMemory<byte> cbdt, FontProgramContext context)
    {
        try
        {
            var reader = new ColorTableReader(cblc.Span);
            int major = reader.U16(0);
            if (major != 3)
            {
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"its CBLC major version is {major}, not 3"));
            }

            long count = reader.U32(4);
            reader.Require(8, count * 48);
            if (count == 0)
            {
                throw new InvalidDataException("it has no strike");
            }

            var strikes = new Strike[count];
            for (long index = 0; index < count; index++)
            {
                long size = 8 + (index * 48);
                long array = reader.U32(size);
                long subtables = reader.U32(size + 8);
                reader.Require(array, subtables * 8);
                strikes[index] = new Strike(array, subtables, reader.U16(size + 40), reader.U16(size + 42), reader.U8(size + 45));
            }

            return new CbdtTable(cblc, cbdt, strikes);
        }
        catch (InvalidDataException problem)
        {
            context.Report(FontDiagnostics.ColorGlyphTableInvalid, DiagnosticSeverity.Warning, $"The CBLC table is malformed: {problem.Message}. Its glyphs are written without color.");
            return null;
        }
    }

    /// <summary>Whether any strike has a color image for <paramref name="glyphId"/>.</summary>
    public bool HasColor(int glyphId)
    {
        for (int strike = 0; strike < _strikes.Length; strike++)
        {
            if (TryGetBitmap(glyphId, strike, out _))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Finds a glyph's PNG image in one strike.</summary>
    /// <returns><see langword="false"/> when the strike has no color image for the glyph, or its index or data is malformed.</returns>
    public bool TryGetBitmap(int glyphId, int strike, out ColorBitmap bitmap)
    {
        bitmap = default;
        if ((uint)strike >= (uint)_strikes.Length)
        {
            return false;
        }

        Strike found = _strikes[strike];
        if (glyphId < found.StartGlyph || glyphId > found.EndGlyph || found.PixelsPerEm == 0)
        {
            return false;
        }

        try
        {
            return Locate(found, glyphId, out bitmap);
        }
        catch (InvalidDataException)
        {
            bitmap = default;
            return false;
        }
    }

    private bool Locate(Strike strike, int glyphId, out ColorBitmap bitmap)
    {
        bitmap = default;
        var index = new ColorTableReader(_locations.Span);
        for (long subtable = 0; subtable < strike.SubtableCount; subtable++)
        {
            long entry = strike.Array + (subtable * 8);
            int first = index.U16(entry);
            int last = index.U16(entry + 2);
            if (glyphId < first || glyphId > last)
            {
                continue;
            }

            long header = strike.Array + index.U32(entry + 4);
            int indexFormat = index.U16(header);
            int imageFormat = index.U16(header + 2);
            long imageData = index.U32(header + 4);
            long start, end;
            Metrics? metrics = null;
            switch (indexFormat)
            {
                case 1:
                    start = imageData + index.U32(header + 8 + ((glyphId - first) * 4L));
                    end = imageData + index.U32(header + 8 + ((glyphId - first + 1) * 4L));
                    break;
                case 3:
                    start = imageData + index.U16(header + 8 + ((glyphId - first) * 2L));
                    end = imageData + index.U16(header + 8 + ((glyphId - first + 1) * 2L));
                    break;
                case 2:
                    {
                        long size = index.U32(header + 8);
                        start = imageData + ((glyphId - first) * size);
                        end = start + size;
                        metrics = BigMetrics(index, header + 12);
                        break;
                    }

                case 4:
                    {
                        long glyphs = index.U32(header + 8);
                        index.Require(header + 12, (glyphs + 1) * 4);
                        long position = -1;
                        for (long pair = 0; pair < glyphs; pair++)
                        {
                            if (index.U16(header + 12 + (pair * 4)) == glyphId)
                            {
                                position = pair;
                                break;
                            }
                        }

                        if (position < 0)
                        {
                            return false;
                        }

                        start = imageData + index.U16(header + 12 + (position * 4) + 2);
                        end = imageData + index.U16(header + 12 + ((position + 1) * 4) + 2);
                        break;
                    }

                case 5:
                    {
                        long size = index.U32(header + 8);
                        metrics = BigMetrics(index, header + 12);
                        long glyphs = index.U32(header + 20);
                        index.Require(header + 24, glyphs * 2);
                        long low = 0, high = glyphs - 1, position = -1;
                        while (low <= high)
                        {
                            long middle = (low + high) / 2;
                            int candidate = index.U16(header + 24 + (middle * 2));
                            if (candidate == glyphId)
                            {
                                position = middle;
                                break;
                            }

                            (low, high) = candidate < glyphId ? (middle + 1, high) : (low, middle - 1);
                        }

                        if (position < 0)
                        {
                            return false;
                        }

                        start = imageData + (position * size);
                        end = start + size;
                        break;
                    }

                default:
                    return false;
            }

            return end > start && Image(imageFormat, start, end - start, metrics, strike.PixelsPerEm, out bitmap);
        }

        return false;
    }

    /// <summary>Reads a glyph image of format 17, 18 or 19 at <paramref name="start"/> in <c>CBDT</c>.</summary>
    private bool Image(int format, long start, long length, Metrics? metrics, int pixelsPerEm, out ColorBitmap bitmap)
    {
        bitmap = default;
        var data = new ColorTableReader(_data.Span);
        data.Require(start, length);
        long png;
        switch (format)
        {
            case 17:
                metrics = new Metrics(data.U8(start), data.U8(start + 1), data.I8(start + 2), data.I8(start + 3));
                png = start + 5;
                break;
            case 18:
                metrics = BigMetrics(data, start);
                png = start + 8;
                break;
            case 19 when metrics is not null:
                png = start;
                break;
            default:
                return false;
        }

        long size = data.U32(png);
        data.Require(png + 4, size);
        if (png + 4 + size > start + length)
        {
            return false;
        }

        ReadOnlyMemory<byte> image = _data.Slice((int)(png + 4), (int)size);
        (int width, int height) = ColorBitmap.PngSize(image.Span);
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        Metrics placed = metrics.Value;
        bitmap = new ColorBitmap(image, ColorBitmapFormat.Png, pixelsPerEm, placed.BearingX, placed.BearingY - placed.Height, width, height);
        return true;
    }

    /// <summary>The horizontal part of a <c>BigGlyphMetrics</c> record.</summary>
    private static Metrics BigMetrics(ColorTableReader reader, long offset) =>
        new(reader.U8(offset), reader.U8(offset + 1), reader.I8(offset + 2), reader.I8(offset + 3));

    /// <summary>A strike's <c>BitmapSize</c> record: its index subtable array, glyph range and pixels per em (<c>ppemY</c>).</summary>
    private readonly record struct Strike(long Array, long SubtableCount, int StartGlyph, int EndGlyph, int PixelsPerEm);

    /// <summary>A glyph's height and width in pixels, and its left and top edges from the glyph origin (<c>bearingX</c>, <c>bearingY</c>).</summary>
    private readonly record struct Metrics(int Height, int Width, int BearingX, int BearingY);
}
