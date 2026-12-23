using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts.TrueType;

namespace XRay.Pdf.Fonts.WebFonts;

/// <summary>
/// Decodes a WOFF2 file: its header, its table directory and collection directory, the Brotli stream of its tables, and the
/// transformed "glyf", "loca" and "hmtx" tables.
/// </summary>
/// <remarks>
/// WOFF File Format 2.0 §3 (file structure, data types, header), §4.1 (table directory, known table tags, transforms), §4.2 (collection
/// directory), §5 (compressed data format: one Brotli stream, RFC 7932, of the tables in directory order), §5.1 to §5.3 (glyf and loca
/// transform), §5.4 (hmtx transform). The extended metadata (§6) and private data (§7) blocks are not read.
/// </remarks>
internal static class Woff2Decoder
{
    /// <summary>The WOFF2 signature, <c>wOF2</c> (§3.2).</summary>
    public const uint Signature = 0x774F4632;

    private const int HeaderLength = 48;
    private const uint CollectionFlavor = 0x74746366;
    private const uint GlyfTag = 0x676C7966;
    private const uint LocaTag = 0x6C6F6361;
    private const uint HmtxTag = 0x686D7478;
    private const uint HeadTag = 0x68656164;
    private const uint HheaTag = 0x68686561;
    private const uint MaxpTag = 0x6D617870;

    /// <summary>The known table tags of §4.1, Table "Known Table Tags", by the index the flags byte gives (63: the tag follows).</summary>
    private static readonly uint[] KnownTags =
    [
        .. new[]
        {
            "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "cvt ", "fpgm", "glyf", "loca", "prep", "CFF ", "VORG", "EBDT",
            "EBLC", "gasp", "hdmx", "kern", "LTSH", "PCLT", "VDMX", "vhea", "vmtx", "BASE", "GDEF", "GPOS", "GSUB", "EBSC", "JSTF", "MATH",
            "CBDT", "CBLC", "COLR", "CPAL", "SVG ", "sbix", "acnt", "avar", "bdat", "bloc", "bsln", "cvar", "fdsc", "feat", "fmtx", "fvar",
            "gvar", "hsty", "just", "lcar", "mort", "morx", "opbd", "prop", "trak", "Zapf", "Silf", "Glat", "Gloc", "Feat", "Sill",
        }.Select(SfntFile.Tag),
    ];

    /// <summary>Decodes a WOFF2 file.</summary>
    /// <param name="data">The file, starting with the signature.</param>
    /// <param name="context">The limits and the diagnostics sink.</param>
    /// <returns>The sfnt or TrueType collection, or <see langword="null"/> when nothing is usable.</returns>
    /// <remarks>WOFF File Format 2.0 §2, §3.2, §4.1, §4.2, §5, §5.3, §5.4, Appendix C.</remarks>
    public static byte[]? Decode(ReadOnlySpan<byte> data, FontProgramContext context)
    {
        if (data.Length < HeaderLength)
        {
            return Invalid(context, string.Create(CultureInfo.InvariantCulture, $"The WOFF2 file is {data.Length} bytes, shorter than its 48-byte header (WOFF File Format 2.0 §3.2)"));
        }

        uint flavor = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        uint length = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
        int numTables = BinaryPrimitives.ReadUInt16BigEndian(data[12..]);
        uint totalCompressedSize = BinaryPrimitives.ReadUInt32BigEndian(data[20..]);
        if (length != data.Length)
        {
            context.Report(WebFontDiagnostics.WebFontHeaderInvalid, DiagnosticSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture, $"The WOFF2 header gives a length of {length} bytes, but the file is {data.Length} (WOFF File Format 2.0 §3.2); the bytes present are read."));
        }

        if (numTables == 0)
        {
            return Invalid(context, "The WOFF2 file has no tables (WOFF File Format 2.0 §3.2)");
        }

        var reader = new Woff2Reader(data) { Position = HeaderLength };
        var entries = new Entry[numTables];
        long streamLength = 0;
        for (int i = 0; i < numTables; i++)
        {
            if (!TryReadEntry(ref reader, out entries[i]))
            {
                return Invalid(context, string.Create(CultureInfo.InvariantCulture, $"The WOFF2 table directory ends, or holds an invalid UIntBase128, in entry {i} of {numTables} (WOFF File Format 2.0 §3.1, §4.1)"));
            }

            entries[i] = entries[i] with { StreamOffset = streamLength };
            streamLength += entries[i].StreamLength;
        }

        CheckEntries(entries, flavor == CollectionFlavor, context);
        List<int[]>? collection = null;
        List<uint>? flavors = null;
        if (flavor == CollectionFlavor && !TryReadCollection(ref reader, numTables, context, out collection, out flavors))
        {
            return Invalid(context, "The WOFF2 collection directory ends early or holds no fonts (WOFF File Format 2.0 §4.2)");
        }

        if (streamLength > context.MaxDecodedWebFontLength)
        {
            context.Report(WebFontDiagnostics.WebFontTooLarge, DiagnosticSeverity.Error,
                string.Create(CultureInfo.InvariantCulture, $"The WOFF2 tables declare {streamLength} bytes, more than the limit of {context.MaxDecodedWebFontLength} (FontProgramContext.MaxDecodedWebFontLength); the font is not decoded."));
            return null;
        }

        int compressedStart = reader.Position;
        int compressedLength = (int)Math.Min(totalCompressedSize, (uint)(data.Length - compressedStart));
        if (compressedLength < totalCompressedSize)
        {
            context.Report(WebFontDiagnostics.WebFontHeaderInvalid, DiagnosticSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture, $"The WOFF2 header's totalCompressedSize is {totalCompressedSize}, but {compressedLength} bytes follow the directories (WOFF File Format 2.0 §3.2, §5); the bytes present are decompressed."));
        }

        byte[] stream = Decompress(data.Slice(compressedStart, compressedLength), (int)streamLength, context, out int decoded);
        var builder = new Builder(entries, stream, decoded, context);
        var fonts = new List<SfntWriter.Font>();
        if (collection is null)
        {
            int[] all = [.. Enumerable.Range(0, numTables).Where(i => entries[i].Usable)];
            if (builder.Font(flavor, all) is { } font)
            {
                fonts.Add(font);
            }
        }
        else
        {
            for (int f = 0; f < collection.Count; f++)
            {
                if (builder.Font(flavors![f], collection[f]) is { } font)
                {
                    fonts.Add(font);
                }
            }
        }

        if (builder.Failed)
        {
            return null;
        }

        if (fonts.Count == 0)
        {
            return Invalid(context, "None of the WOFF2 file's tables can be decoded (WOFF File Format 2.0 §5)");
        }

        return SfntWriter.Write(fonts, context);
    }

    private static byte[]? Invalid(FontProgramContext context, string reason)
    {
        context.Report(WebFontDiagnostics.WebFontInvalid, DiagnosticSeverity.Error, reason + "; there is no font.");
        return null;
    }

    /// <summary>Reads one TableDirectoryEntry (§4.1).</summary>
    private static bool TryReadEntry(ref Woff2Reader reader, out Entry entry)
    {
        entry = default;
        if (!reader.TryReadByte(out byte flags))
        {
            return false;
        }

        int index = flags & 0x3F;
        int version = flags >> 6;
        uint tag;
        if (index == 63)
        {
            if (!reader.TryReadUInt32(out tag))
            {
                return false;
            }
        }
        else
        {
            tag = KnownTags[index];
        }

        if (!reader.TryReadUIntBase128(out uint origLength))
        {
            return false;
        }

        bool glyfOrLoca = tag is GlyfTag or LocaTag;
        bool transformed = glyfOrLoca ? version != 3 : version != 0;
        uint transformLength = 0;
        if (transformed && !reader.TryReadUIntBase128(out transformLength))
        {
            return false;
        }

        bool known = !transformed || (glyfOrLoca && version == 0) || (tag == HmtxTag && version == 1);
        entry = new Entry(tag, version, origLength, transformed, transformed ? transformLength : origLength, 0, known);
        return true;
    }

    /// <summary>
    /// Leaves out entries with an unknown transform or, outside a collection, a repeated tag, and records a transformed "loca" with
    /// data. A collection's table directory repeats tags (each font's "glyf"); a font naming two tables of one tag is checked when it
    /// is built.
    /// </summary>
    private static void CheckEntries(Entry[] entries, bool collection, FontProgramContext context)
    {
        var tags = new HashSet<uint>();
        for (int i = 0; i < entries.Length; i++)
        {
            Entry entry = entries[i];
            string? problem = !entry.Usable
                ? string.Create(CultureInfo.InvariantCulture, $"has transform version {entry.Version}, which WOFF2 does not define for it")
                : !collection && !tags.Add(entry.Tag) ? "repeats a tag of an earlier entry" : null;
            if (problem is not null)
            {
                context.Report(WebFontDiagnostics.WebFontDirectoryInvalid, DiagnosticSeverity.Warning,
                    $"The WOFF2 table directory entry for \"{SfntFile.TagText(entry.Tag)}\" {problem} (WOFF File Format 2.0 §4.1); the table is left out.");
                entries[i] = entry with { Usable = false };
            }
            else if (entry.Tag == LocaTag && entry.Transformed && entry.StreamLength != 0)
            {
                context.Report(WebFontDiagnostics.WebFontTransformInvalid, DiagnosticSeverity.Warning,
                    string.Create(CultureInfo.InvariantCulture, $"The WOFF2 transformed loca table has a transformLength of {entry.StreamLength}, not 0 (WOFF File Format 2.0 §5.3); its bytes are skipped and loca is rebuilt from glyf."));
            }
        }
    }

    /// <summary>Reads the CollectionHeader and its CollectionFontEntry records (§4.2).</summary>
    private static bool TryReadCollection(ref Woff2Reader reader, int numTables, FontProgramContext context, out List<int[]>? fonts, out List<uint>? flavors)
    {
        fonts = null;
        flavors = null;
        if (!reader.TryReadUInt32(out _) || !reader.TryRead255UInt16(out ushort numFonts) || numFonts == 0)
        {
            return false;
        }

        fonts = new List<int[]>(Math.Min((int)numFonts, reader.Remaining));
        flavors = [];
        bool reported = false;
        for (int f = 0; f < numFonts; f++)
        {
            if (!reader.TryRead255UInt16(out ushort count) || !reader.TryReadUInt32(out uint flavor))
            {
                return false;
            }

            var indexes = new List<int>(Math.Min((int)count, reader.Remaining));
            for (int t = 0; t < count; t++)
            {
                if (!reader.TryRead255UInt16(out ushort index))
                {
                    return false;
                }

                if (index >= numTables)
                {
                    if (!reported)
                    {
                        reported = true;
                        context.Report(WebFontDiagnostics.WebFontDirectoryInvalid, DiagnosticSeverity.Warning,
                            string.Create(CultureInfo.InvariantCulture, $"Font {f} of the WOFF2 collection directory names table {index}, but the table directory has {numTables} (WOFF File Format 2.0 §4.2); the index is ignored."));
                    }

                    continue;
                }

                indexes.Add(index);
            }

            fonts.Add([.. indexes]);
            flavors.Add(flavor);
        }

        return true;
    }

    /// <summary>
    /// Decompresses the Brotli stream (§5) into a buffer that grows with the output, so a short stream declaring a large size never
    /// allocates it; reports a stream that ends early, is damaged, or holds more than the tables' lengths.
    /// </summary>
    private static byte[] Decompress(ReadOnlySpan<byte> compressed, int expected, FontProgramContext context, out int written)
    {
        written = 0;
        byte[] buffer = new byte[Math.Min(expected, Math.Max(4096, compressed.Length * 4))];
        using var decoder = new BrotliDecoder();
        OperationStatus status;
        int consumedTotal = 0;
        while (true)
        {
            status = decoder.Decompress(compressed[consumedTotal..], buffer.AsSpan(written), out int consumed, out int produced);
            consumedTotal += consumed;
            written += produced;
            if (status != OperationStatus.DestinationTooSmall || written < buffer.Length)
            {
                break;
            }

            if (buffer.Length == expected)
            {
                break;
            }

            Array.Resize(ref buffer, (int)Math.Min(expected, (long)buffer.Length * 2));
        }

        if (status == OperationStatus.DestinationTooSmall)
        {
            context.Report(WebFontDiagnostics.WebFontTableInvalid, DiagnosticSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture, $"The WOFF2 Brotli stream holds more than the {expected} bytes its table directory gives (WOFF File Format 2.0 §5); the extra bytes are ignored."));
        }
        else if (status != OperationStatus.Done || written < expected)
        {
            context.Report(WebFontDiagnostics.WebFontTableInvalid, DiagnosticSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture, $"The WOFF2 Brotli stream {(status == OperationStatus.InvalidData ? "is damaged" : "ends")} after {written} of the {expected} bytes its table directory gives (WOFF File Format 2.0 §5); the tables cut short are left out."));
        }

        return buffer;
    }

    /// <summary>One TableDirectoryEntry, and where its data lies in the decompressed stream.</summary>
    private readonly record struct Entry(uint Tag, int Version, uint OrigLength, bool Transformed, uint StreamLength, long StreamOffset, bool Usable);

    /// <summary>Builds each font's tables from the decompressed stream, sharing a table between the fonts that name it.</summary>
    private sealed class Builder(Entry[] entries, byte[] stream, int decoded, FontProgramContext context)
    {
        private readonly Dictionary<int, byte[]?> _plain = [];
        private readonly Dictionary<int, byte[]> _heads = [];
        private readonly Dictionary<int, Woff2GlyfTransform.Result?> _glyf = [];
        private readonly Dictionary<(int Hmtx, int Glyf), byte[]?> _hmtx = [];
        private bool _cutReported;

        /// <summary>Gets a value indicating whether a limit was exceeded, so the whole font is not decoded.</summary>
        public bool Failed { get; private set; }

        /// <summary>Builds one font from the table directory indexes that make it up.</summary>
        public SfntWriter.Font? Font(uint flavor, int[] indexes)
        {
            var byTag = new Dictionary<uint, int>();
            foreach (int index in indexes)
            {
                if (entries[index].Usable && !byTag.TryAdd(entries[index].Tag, index))
                {
                    context.Report(WebFontDiagnostics.WebFontDirectoryInvalid, DiagnosticSeverity.Warning,
                        $"A font of the WOFF2 collection names two \"{SfntFile.TagText(entries[index].Tag)}\" tables (WOFF File Format 2.0 §4.2); the first is used.");
                }
            }

            var tables = new List<SfntWriter.Table>(byTag.Count + 1);
            Woff2GlyfTransform.Result? glyf = null;
            int glyfIndex = byTag.GetValueOrDefault(GlyfTag, -1);
            int locaIndex = byTag.GetValueOrDefault(LocaTag, -1);
            if (glyfIndex >= 0 && entries[glyfIndex].Transformed)
            {
                glyf = Glyf(glyfIndex, byTag);
                if (Failed)
                {
                    return null;
                }

                if (glyf is not null)
                {
                    if (locaIndex >= 0 && !entries[locaIndex].Transformed)
                    {
                        context.Report(WebFontDiagnostics.WebFontTransformInvalid, DiagnosticSeverity.Warning,
                            "The WOFF2 glyf table is transformed but its loca table is not (WOFF File Format 2.0 §4.1, §5.3); loca is rebuilt from glyf and the stored one ignored.");
                    }

                    tables.Add(new SfntWriter.Table(GlyfTag, glyf.Glyf));
                    tables.Add(new SfntWriter.Table(LocaTag, glyf.Loca));
                }
            }
            else if (locaIndex >= 0 && entries[locaIndex].Transformed)
            {
                context.Report(WebFontDiagnostics.WebFontTransformInvalid, DiagnosticSeverity.Warning,
                    "The WOFF2 loca table is transformed but its glyf table is not, or is missing (WOFF File Format 2.0 §4.1, §5.3); loca cannot be rebuilt and is left out.");
            }

            foreach ((uint tag, int index) in byTag)
            {
                if (tag is GlyfTag or LocaTag && (glyf is not null || entries[index].Transformed))
                {
                    continue;
                }

                byte[]? table = tag switch
                {
                    HeadTag => Head(index, glyf),
                    HmtxTag when entries[index].Transformed => Hmtx(index, glyfIndex, glyf, byTag),
                    _ => Plain(index),
                };
                if (table is not null)
                {
                    tables.Add(new SfntWriter.Table(tag, table));
                }
            }

            return tables.Count == 0 ? null : new SfntWriter.Font(flavor, tables);
        }

        /// <summary>The stored bytes of an untransformed table, or of a transformed one before it is rebuilt.</summary>
        private ReadOnlySpan<byte> Stored(int index)
        {
            Entry entry = entries[index];
            if (entry.StreamOffset + entry.StreamLength > decoded)
            {
                if (!_cutReported)
                {
                    _cutReported = true;
                    context.Report(WebFontDiagnostics.WebFontTableInvalid, DiagnosticSeverity.Warning,
                        $"The WOFF2 table \"{SfntFile.TagText(entry.Tag)}\" lies past the end of the decompressed data (WOFF File Format 2.0 §5); it is left out.");
                }

                return default;
            }

            return stream.AsSpan((int)entry.StreamOffset, (int)entry.StreamLength);
        }

        private bool Present(int index) => entries[index].StreamOffset + entries[index].StreamLength <= decoded;

        private byte[]? Plain(int index)
        {
            if (!_plain.TryGetValue(index, out byte[]? table))
            {
                table = Present(index) ? Stored(index).ToArray() : Missing(index);
                _plain[index] = table;
            }

            return table;
        }

        private byte[]? Missing(int index)
        {
            _ = Stored(index);
            return null;
        }

        /// <summary>The "head" table, its own copy (its checksum adjustment is written), with <c>indexToLocFormat</c> set to the rebuilt "loca".</summary>
        private byte[]? Head(int index, Woff2GlyfTransform.Result? glyf)
        {
            if (!_heads.TryGetValue(index, out byte[]? head))
            {
                if (Plain(index) is not { } stored)
                {
                    return null;
                }

                head = (byte[])stored.Clone();
                _heads[index] = head;
            }

            if (glyf is not null && head.Length >= 52)
            {
                BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(50), (short)(glyf.LongOffsets ? 1 : 0));
            }

            return head;
        }

        private Woff2GlyfTransform.Result? Glyf(int index, Dictionary<uint, int> byTag)
        {
            if (_glyf.TryGetValue(index, out Woff2GlyfTransform.Result? result))
            {
                return result;
            }

            int? headFormat = null;
            if (byTag.TryGetValue(HeadTag, out int head) && Present(head) && entries[head].StreamLength >= 52)
            {
                headFormat = BinaryPrimitives.ReadInt16BigEndian(Stored(head)[50..]);
            }

            result = null;
            if (!Present(index))
            {
                _ = Missing(index);
            }
            else
            {
                result = Woff2GlyfTransform.Reconstruct(Stored(index), headFormat, context, out bool tooLarge);
                Failed |= tooLarge;
            }

            _glyf[index] = result;
            return result;
        }

        /// <summary>Rebuilds "hmtx" from its transform (§5.4): advances always, side bearings stored or taken from each glyph's <c>xMin</c>.</summary>
        private byte[]? Hmtx(int index, int glyfIndex, Woff2GlyfTransform.Result? glyf, Dictionary<uint, int> byTag)
        {
            if (_hmtx.TryGetValue((index, glyfIndex), out byte[]? table))
            {
                return table;
            }

            table = BuildHmtx(index, glyf, byTag);
            _hmtx[(index, glyfIndex)] = table;
            return table;
        }

        private byte[]? BuildHmtx(int index, Woff2GlyfTransform.Result? glyf, Dictionary<uint, int> byTag)
        {
            if (!Present(index))
            {
                return Missing(index);
            }

            int numGlyphs = byTag.TryGetValue(MaxpTag, out int maxp) && Present(maxp) && entries[maxp].StreamLength >= 6
                ? BinaryPrimitives.ReadUInt16BigEndian(Stored(maxp)[4..])
                : glyf?.XMins.Length ?? -1;
            int numHMetrics = byTag.TryGetValue(HheaTag, out int hhea) && Present(hhea) && entries[hhea].StreamLength >= 36
                ? BinaryPrimitives.ReadUInt16BigEndian(Stored(hhea)[34..])
                : -1;
            if (numGlyphs < 0 || numHMetrics < 0)
            {
                context.Report(WebFontDiagnostics.WebFontTransformInvalid, DiagnosticSeverity.Warning,
                    "The WOFF2 hmtx table is transformed but the font has no maxp or hhea table to give its glyph and metric counts (WOFF File Format 2.0 §5.4); hmtx is left out.");
                return null;
            }

            short[] xMins = glyf?.XMins ?? XMinsOfPlainGlyf(byTag, numGlyphs);
            if (numHMetrics > numGlyphs)
            {
                context.Report(WebFontDiagnostics.WebFontTransformInvalid, DiagnosticSeverity.Warning,
                    string.Create(CultureInfo.InvariantCulture, $"The font's hhea gives {numHMetrics} horizontal metrics for {numGlyphs} glyphs (WOFF File Format 2.0 §5.4); the advances past the glyphs are kept and their side bearings are 0."));
                numGlyphs = numHMetrics;
            }

            var reader = new Woff2Reader(Stored(index));
            _ = reader.TryReadByte(out byte flags);
            if ((flags & 0xFC) != 0 || (flags & 0x03) == 0)
            {
                context.Report(WebFontDiagnostics.WebFontTransformInvalid, DiagnosticSeverity.Warning,
                    string.Create(CultureInfo.InvariantCulture, $"The WOFF2 transformed hmtx table's flags are 0x{flags:X2}: reserved bits set, or neither side bearing array left out (WOFF File Format 2.0 §5.4); bits 0 and 1 are read as they are."));
            }

            var output = new byte[(4 * numHMetrics) + (2 * (numGlyphs - numHMetrics))];
            bool cut = false;
            for (int i = 0; i < numHMetrics; i++)
            {
                cut |= !reader.TryReadUInt16(out ushort advance);
                BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(4 * i), advance);
            }

            for (int i = 0; i < numGlyphs; i++)
            {
                bool stored = i < numHMetrics ? (flags & 1) == 0 : (flags & 2) == 0;
                short lsb = i < xMins.Length ? xMins[i] : (short)0;
                if (stored)
                {
                    cut |= !reader.TryReadInt16(out lsb);
                }

                int offset = i < numHMetrics ? (4 * i) + 2 : (4 * numHMetrics) + (2 * (i - numHMetrics));
                BinaryPrimitives.WriteInt16BigEndian(output.AsSpan(offset), lsb);
            }

            if (cut)
            {
                context.Report(WebFontDiagnostics.WebFontTransformInvalid, DiagnosticSeverity.Warning,
                    "The WOFF2 transformed hmtx table ends before all its advances and side bearings (WOFF File Format 2.0 §5.4); the missing values are 0.");
            }

            return output;
        }

        private short[] XMinsOfPlainGlyf(Dictionary<uint, int> byTag, int numGlyphs)
        {
            if (!byTag.TryGetValue(GlyfTag, out int glyf) || !byTag.TryGetValue(LocaTag, out int loca) || !Present(glyf) || !Present(loca)
                || !byTag.TryGetValue(HeadTag, out int head) || !Present(head) || entries[head].StreamLength < 52)
            {
                return new short[numGlyphs];
            }

            bool longOffsets = BinaryPrimitives.ReadInt16BigEndian(Stored(head)[50..]) == 1;
            return Woff2GlyfTransform.ReadXMins(Stored(glyf), Stored(loca), longOffsets, numGlyphs);
        }
    }
}
