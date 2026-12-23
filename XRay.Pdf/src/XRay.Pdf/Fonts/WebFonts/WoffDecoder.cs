using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts.TrueType;

namespace XRay.Pdf.Fonts.WebFonts;

/// <summary>Decodes a WOFF 1.0 file: its header, its table directory, and each table, stored or compressed with zlib.</summary>
/// <remarks>
/// WOFF File Format 1.0 §3 (file structure), §4 (header), §5 (table directory), §6 (font data tables: zlib, RFC 1950). The extended
/// metadata (§7) and private data (§8) blocks are not read.
/// </remarks>
internal static class WoffDecoder
{
    /// <summary>The WOFF 1.0 signature, <c>wOFF</c> (§4).</summary>
    public const uint Signature = 0x774F4646;

    private const int HeaderLength = 44;
    private const int EntryLength = 20;

    /// <summary>The most a deflate stream expands (a 258-byte match per two bits, RFC 1951): a longer declared length cannot be right.</summary>
    private const long MaxDeflateRatio = 1032;

    /// <summary>Decodes a WOFF 1.0 file.</summary>
    /// <param name="data">The file, starting with the signature.</param>
    /// <param name="context">The limits and the diagnostics sink.</param>
    /// <returns>The sfnt, or <see langword="null"/> when nothing is usable.</returns>
    /// <remarks>WOFF File Format 1.0 §2, §3, §4, §5, §6; its bounds follow WOFF File Format 2.0 Appendix C.</remarks>
    public static byte[]? Decode(ReadOnlySpan<byte> data, FontProgramContext context)
    {
        if (data.Length < HeaderLength)
        {
            context.Report(WebFontDiagnostics.WebFontInvalid, DiagnosticSeverity.Error,
                string.Create(CultureInfo.InvariantCulture, $"The WOFF file is {data.Length} bytes, shorter than its 44-byte header (WOFF File Format 1.0 §4); there is no font."));
            return null;
        }

        uint flavor = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        uint length = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
        int numTables = BinaryPrimitives.ReadUInt16BigEndian(data[12..]);
        ushort reserved = BinaryPrimitives.ReadUInt16BigEndian(data[14..]);
        uint totalSfntSize = BinaryPrimitives.ReadUInt32BigEndian(data[16..]);
        if (length != data.Length)
        {
            context.Report(WebFontDiagnostics.WebFontHeaderInvalid, DiagnosticSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture, $"The WOFF header gives a length of {length} bytes, but the file is {data.Length} (WOFF File Format 1.0 §4); the bytes present are read."));
        }

        if (reserved != 0)
        {
            context.Report(WebFontDiagnostics.WebFontHeaderInvalid, DiagnosticSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture, $"The WOFF header's reserved field is {reserved}, not 0 (WOFF File Format 1.0 §4); it is ignored."));
        }

        if (numTables == 0)
        {
            context.Report(WebFontDiagnostics.WebFontInvalid, DiagnosticSeverity.Error, "The WOFF file has no tables (WOFF File Format 1.0 §4); there is no font.");
            return null;
        }

        int fitting = (data.Length - HeaderLength) / EntryLength;
        if (numTables > fitting)
        {
            context.Report(WebFontDiagnostics.WebFontDirectoryInvalid, DiagnosticSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture, $"The WOFF table directory has {numTables} entries, but the file ends after {fitting} (WOFF File Format 1.0 §5); the complete entries are read."));
            numTables = fitting;
        }

        var entries = new List<Entry>(numTables);
        long declaredLength = 0;
        long computedSfntSize = 12 + (16L * numTables);
        var tags = new HashSet<uint>();
        int directoryEnd = HeaderLength + (EntryLength * numTables);
        for (int i = 0; i < numTables; i++)
        {
            ReadOnlySpan<byte> record = data.Slice(HeaderLength + (EntryLength * i), EntryLength);
            var entry = new Entry(
                BinaryPrimitives.ReadUInt32BigEndian(record),
                BinaryPrimitives.ReadUInt32BigEndian(record[4..]),
                BinaryPrimitives.ReadUInt32BigEndian(record[8..]),
                BinaryPrimitives.ReadUInt32BigEndian(record[12..]));
            computedSfntSize += (entry.OrigLength + 3L) & ~3L;
            string? problem = null;
            if (!tags.Add(entry.Tag))
            {
                problem = "repeats a tag of an earlier entry";
            }
            else if (entry.Offset < directoryEnd || (long)entry.Offset + entry.CompLength > data.Length)
            {
                problem = string.Create(CultureInfo.InvariantCulture, $"has its {entry.CompLength} bytes at offset {entry.Offset}, outside the file's table data");
            }
            else if (entry.CompLength > entry.OrigLength)
            {
                problem = string.Create(CultureInfo.InvariantCulture, $"is compressed to {entry.CompLength} bytes, more than its original {entry.OrigLength}");
            }

            if (problem is not null)
            {
                context.Report(WebFontDiagnostics.WebFontDirectoryInvalid, DiagnosticSeverity.Warning,
                    $"The WOFF table directory entry for \"{SfntFile.TagText(entry.Tag)}\" {problem} (WOFF File Format 1.0 §5); the table is left out.");
                continue;
            }

            declaredLength += entry.OrigLength;
            entries.Add(entry);
        }

        if (totalSfntSize != computedSfntSize)
        {
            context.Report(WebFontDiagnostics.WebFontHeaderInvalid, DiagnosticSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture, $"The WOFF header's totalSfntSize is {totalSfntSize}, but the table directory makes it {computedSfntSize} (WOFF File Format 1.0 §4); the computed size is used."));
        }

        if (declaredLength > context.MaxDecodedWebFontLength)
        {
            context.Report(WebFontDiagnostics.WebFontTooLarge, DiagnosticSeverity.Error,
                string.Create(CultureInfo.InvariantCulture, $"The WOFF tables declare {declaredLength} bytes, more than the limit of {context.MaxDecodedWebFontLength} (FontProgramContext.MaxDecodedWebFontLength); the font is not decoded."));
            return null;
        }

        ReportOverlaps(entries, context);
        var tables = new List<SfntWriter.Table>(entries.Count);
        foreach (Entry entry in entries)
        {
            ReadOnlySpan<byte> stored = data.Slice((int)entry.Offset, (int)entry.CompLength);
            byte[]? table = entry.CompLength == entry.OrigLength ? stored.ToArray() : Inflate(stored, entry, context);
            if (table is not null)
            {
                tables.Add(new SfntWriter.Table(entry.Tag, table));
            }
        }

        if (tables.Count == 0)
        {
            context.Report(WebFontDiagnostics.WebFontInvalid, DiagnosticSeverity.Error, "None of the WOFF file's tables can be decoded (WOFF File Format 1.0 §5, §6); there is no font.");
            return null;
        }

        return SfntWriter.Write([new SfntWriter.Font(flavor, tables)], context);
    }

    /// <summary>Records tables whose data overlaps, which §3 and §5 forbid; both are still read, the data being only read.</summary>
    private static void ReportOverlaps(List<Entry> entries, FontProgramContext context)
    {
        Entry[] byOffset = [.. entries.Where(static e => e.CompLength > 0).OrderBy(static e => e.Offset)];
        for (int i = 1; i < byOffset.Length; i++)
        {
            Entry previous = byOffset[i - 1];
            if ((long)previous.Offset + previous.CompLength > byOffset[i].Offset)
            {
                context.Report(WebFontDiagnostics.WebFontDirectoryInvalid, DiagnosticSeverity.Warning,
                    $"The WOFF tables \"{SfntFile.TagText(previous.Tag)}\" and \"{SfntFile.TagText(byOffset[i].Tag)}\" overlap (WOFF File Format 1.0 §5); both are read as their entries give them.");
                return;
            }
        }
    }

    /// <summary>Decompresses one table's zlib data (§6) into exactly its original length.</summary>
    private static byte[]? Inflate(ReadOnlySpan<byte> stored, Entry entry, FontProgramContext context)
    {
        if (entry.OrigLength > (stored.Length * MaxDeflateRatio) + 1024)
        {
            context.Report(WebFontDiagnostics.WebFontTableInvalid, DiagnosticSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture, $"The WOFF table \"{SfntFile.TagText(entry.Tag)}\" declares {entry.OrigLength} bytes, more than {stored.Length} bytes of zlib data can hold (WOFF File Format 1.0 §5, §6); the table is left out."));
            return null;
        }

        var table = new byte[entry.OrigLength];
        int written = 0;
        bool extra = false;
        string? failure = null;
        try
        {
            using var input = new MemoryStream(stored.ToArray(), writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            while (written < table.Length)
            {
                int read = zlib.Read(table, written, table.Length - written);
                if (read == 0)
                {
                    break;
                }

                written += read;
            }

            Span<byte> probe = stackalloc byte[1];
            extra = written == table.Length && zlib.Read(probe) > 0;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            // InvalidDataException for damaged data, or the BCL's internal ZLibException (an IOException) for a preset dictionary
            // (FDICT); the source is memory, so no other IOException can arise.
            failure = exception.Message;
        }

        if (written < table.Length)
        {
            context.Report(WebFontDiagnostics.WebFontTableInvalid, DiagnosticSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture, $"The WOFF table \"{SfntFile.TagText(entry.Tag)}\" decompresses to {written} bytes, not its original {entry.OrigLength}{(failure is null ? string.Empty : $" ({failure})")} (WOFF File Format 1.0 §5, §6); the table is left out."));
            return null;
        }

        if (extra || failure is not null)
        {
            context.Report(WebFontDiagnostics.WebFontTableInvalid, DiagnosticSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture, $"The WOFF table \"{SfntFile.TagText(entry.Tag)}\" decompresses to more than its original {entry.OrigLength} bytes, or its zlib data is damaged after them (WOFF File Format 1.0 §5, §6); the first {entry.OrigLength} bytes are used."));
        }

        return table;
    }

    private readonly record struct Entry(uint Tag, uint Offset, uint CompLength, uint OrigLength);
}
