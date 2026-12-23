using XRay.Pdf.Diagnostics;

namespace XRay.Pdf.Fonts.Color;

/// <summary>The palettes of a font program's <c>CPAL</c> table: the colors a <c>COLR</c> table's layers and paints name by index.</summary>
/// <remarks>
/// OpenType specification, "CPAL — Color Palette Table", versions 0 and 1 (the version 1 palette types and labels are not read).
/// Colors are sRGB with straight alpha, stored blue, green, red, alpha. The table is read in place; nothing is copied.
/// <para>ISO 32000-2 §9.6.4: read to write the program's color glyphs as Type 3 glyph procedures.</para>
/// </remarks>
internal sealed class CpalTable
{
    private readonly ReadOnlyMemory<byte> _data;
    private readonly long _records;
    private readonly int[] _firstRecords;

    private CpalTable(ReadOnlyMemory<byte> data, int entryCount, long records, int[] firstRecords)
    {
        _data = data;
        EntryCount = entryCount;
        _records = records;
        _firstRecords = firstRecords;
    }

    /// <summary>Gets the number of colors in each palette.</summary>
    public int EntryCount { get; }

    /// <summary>Gets the number of palettes.</summary>
    public int PaletteCount => _firstRecords.Length;

    /// <summary>
    /// Reads the table's header and palette indices; <see langword="null"/> with a <see cref="FontDiagnostics.ColorGlyphTableInvalid"/>
    /// diagnostic when they do not fit in the table or name color records past its end.
    /// </summary>
    public static CpalTable? Read(ReadOnlyMemory<byte> table, FontProgramContext context)
    {
        try
        {
            var reader = new ColorTableReader(table.Span);
            int entries = reader.U16(2);
            int palettes = reader.U16(4);
            int recordCount = reader.U16(6);
            long records = reader.U32(8);
            reader.Require(records, recordCount * 4L);
            int[] first = new int[palettes];
            for (int palette = 0; palette < palettes; palette++)
            {
                first[palette] = reader.U16(12 + (2L * palette));
                if (first[palette] + entries > recordCount)
                {
                    throw new InvalidDataException($"palette {palette} starts at color record {first[palette]}, and its {entries} entries pass the {recordCount} records");
                }
            }

            return new CpalTable(table, entries, records, first);
        }
        catch (InvalidDataException problem)
        {
            context.Report(FontDiagnostics.ColorGlyphTableInvalid, DiagnosticSeverity.Warning, $"The CPAL table is malformed: {problem.Message}. Its glyphs are written without color.");
            return null;
        }
    }

    /// <summary>Finds color <paramref name="entry"/> of palette <paramref name="palette"/>.</summary>
    /// <returns><see langword="false"/> when either is out of range.</returns>
    public bool TryGetColor(int palette, int entry, out ColorRecord color)
    {
        if ((uint)palette >= (uint)_firstRecords.Length || (uint)entry >= (uint)EntryCount)
        {
            color = default;
            return false;
        }

        ReadOnlySpan<byte> record = _data.Span.Slice((int)(_records + ((_firstRecords[palette] + entry) * 4L)), 4);
        color = new ColorRecord(record[2], record[1], record[0], record[3]);
        return true;
    }
}

/// <summary>One CPAL color: sRGB components and straight alpha, 0 to 255 each.</summary>
/// <param name="Red">The red component.</param>
/// <param name="Green">The green component.</param>
/// <param name="Blue">The blue component.</param>
/// <param name="Alpha">The alpha (255 is opaque).</param>
internal readonly record struct ColorRecord(byte Red, byte Green, byte Blue, byte Alpha);
