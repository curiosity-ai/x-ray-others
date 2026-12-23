using System.Globalization;
using XRay.Pdf.Diagnostics;

namespace XRay.Pdf.Fonts.Color;

/// <summary>
/// A font program's <c>sbix</c> table: bitmap strikes, each with an image per glyph, looked up in place over the table's bytes.
/// </summary>
/// <remarks>
/// OpenType specification, "sbix — Standard Bitmap Graphics Table", version 1. Graphic types <c>png </c> and <c>jpg </c> are read;
/// <c>dupe</c> names another glyph's data (followed at most <see cref="MaxDupes"/> times); <c>tiff</c>, <c>mask</c> and any other
/// type is no color data. The strike's <c>ppi</c> and the header flags are not used: a strike's images are placed by its
/// <c>ppem</c>.
/// <para>ISO 32000-2 §9.6.4: read to write the program's color glyphs as Type 3 glyph procedures.</para>
/// </remarks>
internal sealed class SbixTable
{
    /// <summary>The longest chain of <c>dupe</c> glyphs followed.</summary>
    public const int MaxDupes = 4;

    private static readonly uint Png = TrueType.SfntFile.Tag("png ");
    private static readonly uint Jpeg = TrueType.SfntFile.Tag("jpg ");
    private static readonly uint Dupe = TrueType.SfntFile.Tag("dupe");

    private readonly ReadOnlyMemory<byte> _data;
    private readonly long[] _strikes;
    private readonly int[] _sizes;
    private readonly int _glyphCount;

    private SbixTable(ReadOnlyMemory<byte> data, long[] strikes, int[] sizes, int glyphCount)
    {
        _data = data;
        _strikes = strikes;
        _sizes = sizes;
        _glyphCount = glyphCount;
    }

    /// <summary>Gets the pixels per em of each strike, in table order.</summary>
    public ReadOnlySpan<int> StrikeSizes => _sizes;

    /// <summary>
    /// Reads the table's strikes and checks each one's glyph data offsets lie in the table; <see langword="null"/> with a
    /// <see cref="FontDiagnostics.ColorGlyphTableInvalid"/> diagnostic when they do not, or the table has no strike.
    /// </summary>
    /// <param name="table">The table's bytes.</param>
    /// <param name="glyphCount">The program's glyph count (<c>maxp</c> <c>numGlyphs</c>), which sizes each strike's offset array.</param>
    /// <param name="context">Where problems are reported.</param>
    public static SbixTable? Read(ReadOnlyMemory<byte> table, int glyphCount, FontProgramContext context)
    {
        try
        {
            var reader = new ColorTableReader(table.Span);
            long count = reader.U32(4);
            reader.Require(8, count * 4);
            if (count == 0)
            {
                throw new InvalidDataException("it has no strike");
            }

            long[] strikes = new long[count];
            int[] sizes = new int[count];
            for (long index = 0; index < count; index++)
            {
                long strike = reader.U32(8 + (index * 4));
                reader.Require(strike + 4, (glyphCount + 1L) * 4);
                long previous = 0;
                for (long glyph = 0; glyph <= glyphCount; glyph++)
                {
                    long offset = reader.U32(strike + 4 + (glyph * 4));
                    if (offset < previous || strike + offset > reader.Length)
                    {
                        throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"strike {index} has a glyph data offset {offset} out of order or past the end"));
                    }

                    previous = offset;
                }

                strikes[index] = strike;
                sizes[index] = reader.U16(strike);
            }

            return new SbixTable(table, strikes, sizes, glyphCount);
        }
        catch (InvalidDataException problem)
        {
            context.Report(FontDiagnostics.ColorGlyphTableInvalid, DiagnosticSeverity.Warning, $"The sbix table is malformed: {problem.Message}. Its glyphs are written without color.");
            return null;
        }
    }

    /// <summary>Whether any strike has an image (or a <c>dupe</c> of one) for <paramref name="glyphId"/>.</summary>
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

    /// <summary>Finds a glyph's image in one strike.</summary>
    /// <returns><see langword="false"/> when the strike has no PNG or JPEG image for the glyph.</returns>
    public bool TryGetBitmap(int glyphId, int strike, out ColorBitmap bitmap)
    {
        bitmap = default;
        if ((uint)strike >= (uint)_strikes.Length)
        {
            return false;
        }

        var reader = new ColorTableReader(_data.Span);
        long start = _strikes[strike];
        for (int hop = 0; hop <= MaxDupes; hop++)
        {
            if ((uint)glyphId >= (uint)_glyphCount)
            {
                return false;
            }

            long offset = reader.U32(start + 4 + (glyphId * 4L));
            long length = reader.U32(start + 4 + ((glyphId + 1) * 4L)) - offset;
            if (length < 8)
            {
                return false;
            }

            long data = start + offset;
            uint type = (uint)reader.U32(data + 4);
            if (type == Dupe)
            {
                if (length < 10)
                {
                    return false;
                }

                glyphId = reader.U16(data + 8);
                continue;
            }

            if (type != Png && type != Jpeg)
            {
                return false;
            }

            ReadOnlyMemory<byte> image = _data.Slice((int)(data + 8), (int)(length - 8));
            (int width, int height) = type == Png ? ColorBitmap.PngSize(image.Span) : JpegSize(image.Span);
            if (width <= 0 || height <= 0)
            {
                return false;
            }

            bitmap = new ColorBitmap(image, type == Png ? ColorBitmapFormat.Png : ColorBitmapFormat.Jpeg, _sizes[strike], reader.I16(data), reader.I16(data + 2), width, height);
            return bitmap.PixelsPerEm > 0;
        }

        return false;
    }

    /// <summary>The frame size of a JPEG file: the first SOF marker's height and width, or (0, 0).</summary>
    /// <remarks>ITU-T T.81 §B.2.2.</remarks>
    private static (int Width, int Height) JpegSize(ReadOnlySpan<byte> jpeg)
    {
        int position = 2;
        while (position + 9 < jpeg.Length && jpeg[0] == 0xFF && jpeg[1] == 0xD8)
        {
            if (jpeg[position] != 0xFF)
            {
                return (0, 0);
            }

            byte marker = jpeg[position + 1];
            int length = (jpeg[position + 2] << 8) | jpeg[position + 3];
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                return ((jpeg[position + 7] << 8) | jpeg[position + 8], (jpeg[position + 5] << 8) | jpeg[position + 6]);
            }

            position += 2 + length;
        }

        return (0, 0);
    }
}
