using System.Buffers.Binary;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters.Codecs;
using XRay.Pdf.Parsing;

namespace XRay.Pdf.Filters.Jpx;

/// <summary>
/// Finds the codestream in a JP2/JPX file or takes a raw codestream, and parses its main header and tile-part headers.
/// </summary>
/// <remarks>
/// ITU-T T.800 Annex A (codestream syntax) and Annex I (JP2 boxes: I.4 box header, I.5.1 signature, I.5.4 contiguous codestream).
/// Lenient: unknown boxes and marker segments are skipped, reserved markers 0xFF30 to 0xFF3F are bare (A.1.3), deviations recorded.
/// </remarks>
internal static class JpxCodestreamReader
{
    private const ushort Soc = 0xFF4F;
    private const ushort Cap = 0xFF50;
    private const ushort Siz = 0xFF51;
    private const ushort Cod = 0xFF52;
    private const ushort Coc = 0xFF53;
    private const ushort Qcd = 0xFF5C;
    private const ushort Qcc = 0xFF5D;
    private const ushort Rgn = 0xFF5E;
    private const ushort Poc = 0xFF5F;
    private const ushort Ppm = 0xFF60;
    private const ushort Ppt = 0xFF61;
    private const ushort Sot = 0xFF90;
    private const ushort Sod = 0xFF93;
    private const ushort Eoc = 0xFFD9;

    private const uint ContiguousCodestreamBox = 0x6A703263; // 'jp2c'
    private const uint FragmentTableBox = 0x6674626C; // 'ftbl'
    private const uint FragmentListBox = 0x666C7374; // 'flst'
    private const int FragmentEntrySize = 14; // OFF (8) + LEN (4) + DR (2)
    private const uint HighThroughputCapability = 0x0002_0000; // Pcap15
    private const int HighThroughputBlockStyle = 0x40;
    private const int MaxTiles = 65535;

    private static ReadOnlySpan<byte> Signature => [0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A];

    /// <summary>
    /// Returns the range of the codestream inside <paramref name="data"/>, or inside <paramref name="assembled"/> when the file stores
    /// it in fragments: the data itself, the first <c>jp2c</c> box, or the fragments of the first fragment table box joined.
    /// </summary>
    /// <param name="data">The JPXDecode data.</param>
    /// <param name="reporter">Receives the deviations found.</param>
    /// <param name="assembled">The fragments of a fragmented codestream joined, in the order the fragment list gives; <see langword="null"/> when the codestream lies in <paramref name="data"/>.</param>
    /// <returns>(offset, length) in <paramref name="assembled"/> when it is not <see langword="null"/>, else in <paramref name="data"/>; <see langword="null"/> when no codestream is found.</returns>
    /// <remarks>
    /// ISO 32000-2 §7.4.9: "The JPXDecode filter shall expect to read a full JPX file structure". Bare codestreams occur in practice
    /// and are read, with an Information diagnostic. A JPX file's first codestream is read, whether a <c>jp2c</c> box or a fragment
    /// table (ISO/IEC 15444-2); its other codestreams and fragment tables (composition, animation, which §7.4.9 says are not
    /// supported in PDF files) are not read, with a diagnostic.
    /// </remarks>
    public static (int Offset, int Length)? Locate(ReadOnlySpan<byte> data, CodecReporter reporter, out byte[]? assembled)
    {
        assembled = null;
        if (data.Length >= 4 && BinaryPrimitives.ReadUInt16BigEndian(data) == Soc && BinaryPrimitives.ReadUInt16BigEndian(data[2..]) == Siz)
        {
            reporter.Report(
                JpxDiagnostics.JpxCodestreamRaw,
                DiagnosticSeverity.Information,
                "The JPXDecode data is a bare JPEG 2000 codestream, not the JPX file structure ISO 32000-2 §7.4.9 expects; it is decoded.");
            return (0, data.Length);
        }

        if (data.StartsWith(Signature))
        {
            (int Offset, int Length)? box = FindBox(data, ContiguousCodestreamBox, reporter);
            (int Offset, int Length)? table = ReportIgnoredCodestreams(data, reporter, box?.Offset);
            if (table is { } fragments)
            {
                assembled = Reassemble(data, fragments, reporter);
                return assembled is null ? null : (0, assembled.Length);
            }

            if (box is not null)
            {
                return box;
            }

            reporter.Report(JpxDiagnostics.JpxBoxInvalid, DiagnosticSeverity.Error, "The JPEG 2000 file has no contiguous codestream box (jp2c).");
            return Scan(data);
        }

        reporter.Report(
            JpxDiagnostics.JpxSignatureInvalid,
            DiagnosticSeverity.Warning,
            "The JPXDecode data is neither a JPEG 2000 file nor a codestream; the first SOC and SIZ markers in it are used.");
        return Scan(data);
    }

    /// <summary>
    /// Reports the top-level codestream boxes of a JPX file the decoder does not read (contiguous codestreams after the first, and
    /// fragment tables after the first codestream) and returns the contents of the fragment table that holds the first codestream.
    /// </summary>
    /// <param name="data">The file.</param>
    /// <param name="reporter">Receives the diagnostics.</param>
    /// <param name="contiguousOffset">The content offset of the first <c>jp2c</c> box, if any.</param>
    /// <returns>(offset, length) of the first fragment table box when no contiguous codestream box comes before it; else <see langword="null"/>.</returns>
    /// <remarks>ITU-T T.801 | ISO/IEC 15444-2 (multiple codestreams, fragment tables); ISO 32000-2 §7.4.9.</remarks>
    private static (int Offset, int Length)? ReportIgnoredCodestreams(ReadOnlySpan<byte> data, CodecReporter reporter, int? contiguousOffset)
    {
        int codestreams = 0;
        bool fragmented = false;
        (int Offset, int Length)? firstTable = null;
        foreach ((uint type, int offset, int length) in JpxFileHeader.Boxes(data, 0, data.Length, reporter))
        {
            codestreams += type == ContiguousCodestreamBox ? 1 : 0;
            if (type == FragmentTableBox)
            {
                fragmented = true;
                firstTable ??= (offset, length);
            }
        }

        bool tableFirst = firstTable is { } table && (contiguousOffset is not { } contiguous || table.Offset < contiguous);
        if (tableFirst)
        {
            codestreams++;
            if (codestreams > 1)
            {
                reporter.Report(
                    JpxDiagnostics.JpxCodestreamsIgnored,
                    DiagnosticSeverity.Warning,
                    $"The JPX file holds {codestreams} codestreams (ISO/IEC 15444-2 composition or animation, not supported in PDF files by ISO 32000-2 §7.4.9); only the first, a fragmented one, is decoded.");
            }

            return firstTable;
        }

        if (codestreams > 1)
        {
            reporter.Report(
                JpxDiagnostics.JpxCodestreamsIgnored,
                DiagnosticSeverity.Warning,
                $"The JPX file holds {codestreams} codestreams (ISO/IEC 15444-2 composition or animation, not supported in PDF files by ISO 32000-2 §7.4.9); only the first is decoded.");
        }
        else if (fragmented)
        {
            reporter.Report(
                JpxDiagnostics.JpxCodestreamsIgnored,
                DiagnosticSeverity.Warning,
                "The JPX file holds a fragment table (an ISO/IEC 15444-2 fragmented codestream) after its contiguous codestream, which is not read; only the contiguous codestream is decoded.");
        }

        return null;
    }

    /// <summary>
    /// Joins the fragments a fragment table lists into the codestream they hold, in list order. Only fragments in this file are read:
    /// one that references another file or a URL (data reference not 0) is refused with <see cref="JpxDiagnostics.JpxFragmentExternal"/>
    /// and the codestream is not read at all, and no file or network is ever opened.
    /// </summary>
    /// <param name="data">The file; fragment offsets count from its first byte.</param>
    /// <param name="table">The contents of the fragment table box.</param>
    /// <param name="reporter">Receives the diagnostics.</param>
    /// <returns>The joined codestream, or <see langword="null"/> when nothing usable is listed or a fragment is external.</returns>
    /// <remarks>
    /// ISO/IEC 15444-2 (ITU-T T.801) fragment table box <c>ftbl</c> holding a fragment list box <c>flst</c>: NF (2 bytes), then per
    /// fragment OFF (8 bytes, from the start of the file), LEN (4 bytes) and DR (2 bytes, 0 for this file; otherwise an index into the
    /// data reference box). The standard is not in <c>Specs/</c>; the layout is the published one. A fragment past the end of the file
    /// is cut there and ends the list, the joined bytes never exceed the file's length, and a zero-length fragment adds nothing.
    /// </remarks>
    private static byte[]? Reassemble(ReadOnlySpan<byte> data, (int Offset, int Length) table, CodecReporter reporter)
    {
        var joined = new List<byte>();
        bool stop = false;
        foreach ((uint type, int offset, int length) in JpxFileHeader.Boxes(data, table.Offset, table.Offset + table.Length, reporter))
        {
            if (type != FragmentListBox || stop)
            {
                continue;
            }

            ReadOnlySpan<byte> list = data.Slice(offset, length);
            if (list.Length < 2)
            {
                reporter.Report(JpxDiagnostics.JpxBoxInvalid, DiagnosticSeverity.Warning, "A JPEG 2000 fragment list box is too short to hold its fragment count; it is not read.");
                continue;
            }

            int count = BinaryPrimitives.ReadUInt16BigEndian(list);
            if (list.Length < 2 + (FragmentEntrySize * count))
            {
                reporter.Report(JpxDiagnostics.JpxBoxInvalid, DiagnosticSeverity.Warning, "A JPEG 2000 fragment list box holds fewer entries than its fragment count says; the complete entries are read.");
                count = (list.Length - 2) / FragmentEntrySize;
            }

            for (int i = 0; i < count && !stop; i++)
            {
                ReadOnlySpan<byte> entry = list.Slice(2 + (FragmentEntrySize * i), FragmentEntrySize);
                ulong start = BinaryPrimitives.ReadUInt64BigEndian(entry);
                uint size = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
                int reference = BinaryPrimitives.ReadUInt16BigEndian(entry[12..]);
                if (reference != 0)
                {
                    reporter.Report(
                        JpxDiagnostics.JpxFragmentExternal,
                        DiagnosticSeverity.Error,
                        $"The JPX fragment table lists a fragment in another file or at a URL (data reference {reference}); external fragments are never opened or fetched, so the fragmented codestream is not read.");
                    return null;
                }

                if (size == 0)
                {
                    continue;
                }

                if (start >= (ulong)data.Length)
                {
                    reporter.Report(JpxDiagnostics.JpxBoxInvalid, DiagnosticSeverity.Warning, "A JPX fragment starts past the end of the file; it and the fragments after it are not read.");
                    stop = true;
                    break;
                }

                long take = Math.Min(size, data.Length - (long)start);
                take = Math.Min(take, data.Length - joined.Count);
                if (take < size)
                {
                    reporter.Report(JpxDiagnostics.JpxBoxInvalid, DiagnosticSeverity.Warning, "A JPX fragment runs past the end of the file, or the fragments hold more than the file does; the list ends there.");
                    stop = true;
                }

                joined.AddRange(data.Slice((int)start, (int)take).ToArray());
            }
        }

        if (joined.Count == 0)
        {
            reporter.Report(JpxDiagnostics.JpxBoxInvalid, DiagnosticSeverity.Error, "The JPX fragment table lists no readable fragment of this file.");
            return null;
        }

        return [.. joined];
    }

    /// <summary>Reads the SIZ marker segment only.</summary>
    public static JpxImageSize? ReadSize(ReadOnlySpan<byte> codestream, CodecReporter reporter)
    {
        if (codestream.Length < 4 || BinaryPrimitives.ReadUInt16BigEndian(codestream) != Soc || BinaryPrimitives.ReadUInt16BigEndian(codestream[2..]) != Siz)
        {
            reporter.Report(JpxDiagnostics.JpxMarkerUnexpected, DiagnosticSeverity.Error, "The JPEG 2000 codestream does not start with the SOC and SIZ markers.");
            return null;
        }

        if (!TrySegment(codestream, 2, reporter, out ReadOnlySpan<byte> body))
        {
            return null;
        }

        return ParseSize(body, reporter);
    }

    /// <summary>
    /// Reads the fewest decomposition levels the main header's COD and COC marker segments give any component, without parsing
    /// them or allocating; 0 when the header is unreadable, has no COD, or signals high-throughput coding. It counts only the
    /// segments <see cref="Read"/> accepts (a COD or COC the parse refuses, and so ignores, is skipped here too; a later COD replaces
    /// an earlier one) and steps over the bare markers 0xFF30 to 0xFF3F, so a segment the parse does not use never changes the
    /// levels offered.
    /// </summary>
    /// <param name="codestream">The codestream, from its SOC marker.</param>
    /// <param name="components">The number of components SIZ declares.</param>
    /// <returns>The levels, which tile-part headers may still lower (a decode takes those into account).</returns>
    /// <remarks>ITU-T T.800 A.6.1 (COD: SPcod's first byte is the number of levels, its fourth the code-block style), A.6.2 (COC).</remarks>
    public static int ReadMainHeaderLevels(ReadOnlySpan<byte> codestream, int components)
    {
        if (codestream.Length < 6)
        {
            return 0;
        }

        int used = components < 257 ? 1 : 2;
        int codLevels = -1;
        int cocLevels = int.MaxValue;
        int position = 4 + BinaryPrimitives.ReadUInt16BigEndian(codestream[4..]);
        while (position + 2 <= codestream.Length)
        {
            ushort marker = BinaryPrimitives.ReadUInt16BigEndian(codestream[position..]);
            if (marker is >= 0xFF30 and <= 0xFF3F)
            {
                position += 2;
                continue;
            }

            if (position + 4 > codestream.Length)
            {
                break;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(codestream[(position + 2)..]);
            if (marker is Sot or Eoc || marker < 0xFF00 || length < 2 || position + 2 + length > codestream.Length)
            {
                break;
            }

            ReadOnlySpan<byte> body = codestream.Slice(position + 4, length - 2);
            switch (marker)
            {
                case Cap when body.Length >= 4 && (BinaryPrimitives.ReadUInt32BigEndian(body) & HighThroughputCapability) != 0:
                    return 0;
                case Cod when IsUsableCodingStyle(body):
                    if ((body[8] & HighThroughputBlockStyle) != 0)
                    {
                        return 0;
                    }

                    // A later COD replaces an earlier one, as the parse keeps the last.
                    codLevels = body[5];
                    break;
                case Coc when body.Length > used && (used == 1 ? body[0] : BinaryPrimitives.ReadUInt16BigEndian(body)) < components
                    && IsUsableComponentStyle(body[(used + 1)..], (body[used] & 1) != 0):
                    if ((body[used + 4] & HighThroughputBlockStyle) != 0)
                    {
                        return 0;
                    }

                    cocLevels = Math.Min(cocLevels, body[used + 1]);
                    break;
            }

            position += 2 + length;
        }

        return codLevels < 0 ? 0 : Math.Min(codLevels, cocLevels);
    }

    /// <summary>Parses the main header and every tile-part header of <paramref name="codestream"/>.</summary>
    public static JpxCodestream? Read(ReadOnlySpan<byte> codestream, CodecReporter reporter)
    {
        if (ReadSize(codestream, reporter) is not { } size)
        {
            return null;
        }

        int components = size.Components.Length;
        var main = new JpxMarkerSet(components);
        var mainPacked = new List<(int Index, byte[] Data)>();
        int position = 4 + BinaryPrimitives.ReadUInt16BigEndian(codestream[4..]);
        bool ended = !ReadMarkers(codestream, ref position, main, mainPacked, size, inTile: false, reporter);
        bool highThroughput = main.HighThroughput;
        if (main.Cod is null || main.Qcd is null)
        {
            reporter.Report(JpxDiagnostics.JpxMarkerSegmentInvalid, DiagnosticSeverity.Error, "The JPEG 2000 main header has no COD or no QCD marker segment.");
            return null;
        }

        var ppm = new PpmCursor(mainPacked);
        int tileCount = size.TilesWide * size.TilesHigh;
        var tiles = new JpxTile?[tileCount];
        while (!ended && position + 2 <= codestream.Length)
        {
            ushort marker = BinaryPrimitives.ReadUInt16BigEndian(codestream[position..]);
            if (marker == Eoc)
            {
                break;
            }

            if (marker != Sot || position + 12 > codestream.Length)
            {
                if (marker == Sot)
                {
                    Truncated(reporter);
                }
                else
                {
                    reporter.Report(JpxDiagnostics.JpxMarkerUnexpected, DiagnosticSeverity.Warning, $"A JPEG 2000 tile-part is expected where the codestream holds 0x{marker:X4}; the rest is ignored.");
                }

                break;
            }

            int start = position;
            int index = BinaryPrimitives.ReadUInt16BigEndian(codestream[(position + 4)..]);
            long length = BinaryPrimitives.ReadUInt32BigEndian(codestream[(position + 6)..]);
            int part = codestream[position + 10];
            long end;
            if (length == 0)
            {
                end = codestream.Length;
                if (codestream.EndsWith((ReadOnlySpan<byte>)[0xFF, 0xD9]))
                {
                    end -= 2;
                }
            }
            else if (length < 14)
            {
                end = FindNextTilePart(codestream, start + 12, tileCount);
                reporter.Report(
                    JpxDiagnostics.JpxPsotInvalid,
                    DiagnosticSeverity.Warning,
                    $"A JPEG 2000 tile-part length Psot of {length} is impossible; the tile-part is taken to end at the next tile-part or the end of the codestream.");
            }
            else
            {
                end = start + length;
                if (end > codestream.Length)
                {
                    Truncated(reporter);
                    end = codestream.Length;
                }
            }

            JpxTile? tile = null;
            if (index >= tileCount)
            {
                reporter.Report(JpxDiagnostics.JpxMarkerSegmentInvalid, DiagnosticSeverity.Warning, $"A JPEG 2000 tile-part names tile {index} of {tileCount}; it is ignored.");
            }
            else
            {
                tile = tiles[index] ??= new JpxTile(index, components);
            }

            position = start + 12;
            var markers = new JpxMarkerSet(components);
            var packed = new List<(int Index, byte[] Data)>();
            int headerEnd = (int)end;
            if (!ReadMarkers(codestream[..headerEnd], ref position, markers, packed, size, inTile: true, reporter))
            {
                Truncated(reporter);
                break;
            }

            highThroughput |= markers.HighThroughput;

            byte[]? mainHeaders = mainPacked.Count > 0 ? ppm.Next(reporter) : null;
            if (tile is not null)
            {
                AddTilePart(tile, part, markers, packed, mainHeaders, (position, headerEnd - position), reporter);
            }

            position = headerEnd;
        }

        var present = new List<JpxTile>();
        foreach (JpxTile? tile in tiles)
        {
            if (tile is not null)
            {
                Finish(tile);
                present.Add(tile);
            }
        }

        if (present.Count < tileCount)
        {
            Truncated(reporter);
        }

        return new JpxCodestream { Size = size, Main = main, Tiles = present, HasMainPacketHeaders = mainPacked.Count > 0, HighThroughput = highThroughput };
    }

    /// <summary>Records one tile-part: its packet data, and its header's markers by the rules of A.4.2 and A.6.</summary>
    private static void AddTilePart(JpxTile tile, int part, JpxMarkerSet markers, List<(int Index, byte[] Data)> packed, byte[]? mainHeaders, (int Offset, int Length) data, CodecReporter reporter)
    {
        foreach ((int seen, int _, int _) in tile.Parts)
        {
            if (seen == part)
            {
                reporter.Report(JpxDiagnostics.JpxTilePartOrder, DiagnosticSeverity.Warning, $"Tile {tile.Index} has two tile-parts with TPsot {part}; the second is ignored.");
                return;
            }
        }

        if (tile.Parts.Count > 0 && tile.Parts[^1].Part > part)
        {
            reporter.Report(JpxDiagnostics.JpxTilePartOrder, DiagnosticSeverity.Warning, $"The tile-parts of tile {tile.Index} are not in TPsot order; they are read in that order.");
        }

        tile.Parts.Add((part, data.Offset, data.Length));
        if (part == 0)
        {
            JpxMarkerSet target = tile.Markers;
            target.Cod = markers.Cod;
            markers.Coc.CopyTo(target.Coc, 0);
            target.Qcd = markers.Qcd;
            markers.Qcc.CopyTo(target.Qcc, 0);
            markers.RoiShift.CopyTo(target.RoiShift, 0);
        }
        else if (markers.Cod is not null || markers.Qcd is not null || Array.Exists(markers.Coc, c => c is not null) || Array.Exists(markers.Qcc, q => q is not null))
        {
            reporter.Report(JpxDiagnostics.JpxMarkerUnexpected, DiagnosticSeverity.Warning, "A JPEG 2000 tile-part other than the first of its tile holds COD, COC, QCD or QCC; they are ignored (A.4.2).");
        }

        foreach (JpxProgressionVolume volume in markers.Volumes)
        {
            tile.PartVolumes.Add((part, volume));
        }

        tile.PacketHeaderSegments.AddRange(packed);
        if (mainHeaders is not null)
        {
            tile.MainPacketHeaders.Add((part, mainHeaders));
        }
    }

    /// <summary>Puts a tile's tile-parts, POC volumes and packed headers in the orders A.4.2, A.6.6, A.7.4 and A.7.5 give.</summary>
    private static void Finish(JpxTile tile)
    {
        StableSort(tile.Parts, static p => p.Part);
        StableSort(tile.PartVolumes, static v => v.Part);
        StableSort(tile.PacketHeaderSegments, static p => p.Index);
        StableSort(tile.MainPacketHeaders, static p => p.Part);
        foreach ((int _, JpxProgressionVolume volume) in tile.PartVolumes)
        {
            tile.Markers.Volumes.Add(volume);
        }
    }

    private static void StableSort<T>(List<T> list, Func<T, int> key)
    {
        if (list.Count < 2)
        {
            return;
        }

        T[] sorted = [.. list.Select((item, i) => (item, i)).OrderBy(p => key(p.item)).ThenBy(p => p.i).Select(p => p.item)];
        list.Clear();
        list.AddRange(sorted);
    }

    /// <summary>The offset of the next plausible SOT (Lsot 10, a tile index in range) or EOC after <paramref name="from"/>, else the end.</summary>
    /// <remarks>Compressed data cannot hold 0xFF90 to 0xFFFF (B.10.1, C.3.4, D.6), so a match is a marker.</remarks>
    private static int FindNextTilePart(ReadOnlySpan<byte> codestream, int from, int tileCount)
    {
        for (int i = Math.Max(from, 0); i + 1 < codestream.Length; i++)
        {
            if (codestream[i] != 0xFF)
            {
                continue;
            }

            if (codestream[i + 1] == 0xD9)
            {
                return i;
            }

            if (codestream[i + 1] == 0x90 && i + 12 <= codestream.Length
                && BinaryPrimitives.ReadUInt16BigEndian(codestream[(i + 2)..]) == 10
                && BinaryPrimitives.ReadUInt16BigEndian(codestream[(i + 4)..]) < tileCount)
            {
                return i;
            }
        }

        return codestream.Length;
    }

    private static void Truncated(CodecReporter reporter) => reporter.Report(
        JpxDiagnostics.JpxCodestreamTruncated,
        DiagnosticSeverity.Warning,
        "The JPEG 2000 codestream ends early; what is present is decoded and the rest of the image is left empty.");

    /// <summary>
    /// Reads marker segments from <paramref name="position"/> up to the first SOT (main header) or past the SOD (tile-part header).
    /// </summary>
    /// <returns><see langword="false"/> when the header is cut short or broken.</returns>
    private static bool ReadMarkers(ReadOnlySpan<byte> data, ref int position, JpxMarkerSet markers, List<(int Index, byte[] Data)> packed, JpxImageSize size, bool inTile, CodecReporter reporter)
    {
        while (position + 2 <= data.Length)
        {
            ushort marker = BinaryPrimitives.ReadUInt16BigEndian(data[position..]);
            if (marker is >= 0xFF30 and <= 0xFF3F)
            {
                position += 2;
                continue;
            }

            if (inTile && marker == Sod)
            {
                position += 2;
                return true;
            }

            if (!inTile && marker is Sot or Eoc)
            {
                return true;
            }

            if (marker < 0xFF00 || !TrySegment(data, position, reporter, out ReadOnlySpan<byte> body))
            {
                if (marker < 0xFF00)
                {
                    reporter.Report(JpxDiagnostics.JpxMarkerUnexpected, DiagnosticSeverity.Warning, "A JPEG 2000 header holds bytes that are not a marker segment; the header ends there.");
                }

                return false;
            }

            switch (marker)
            {
                case Cap when !inTile && body.Length >= 4:
                    markers.HighThroughput |= (BinaryPrimitives.ReadUInt32BigEndian(body) & HighThroughputCapability) != 0;
                    break;
                case Cod when ParseCodingStyle(body, reporter) is { } style:
                    markers.Cod = style;
                    markers.HighThroughput |= (style.Component.BlockStyle & HighThroughputBlockStyle) != 0;
                    break;
                case Coc when ParseComponentIndex(body, size, reporter, out int c, out int used) && ParseComponentStyle(body[(used + 1)..], (body[used] & 1) != 0, reporter) is { } component:
                    markers.Coc[c] = component;
                    markers.HighThroughput |= (component.BlockStyle & HighThroughputBlockStyle) != 0;
                    break;
                case Qcd when ParseQuantization(body, reporter) is { } quantization:
                    markers.Qcd = quantization;
                    break;
                case Qcc when ParseComponentIndex(body, size, reporter, out int c, out int used) && ParseQuantization(body[used..], reporter) is { } quantization:
                    markers.Qcc[c] = quantization;
                    break;
                case Rgn:
                    ParseRegion(body, size, markers, reporter);
                    break;
                case Poc:
                    ParseProgressionChanges(body, size, markers, reporter);
                    break;
                case Ppm when !inTile && body.Length >= 1:
                    packed.Add((body[0], body[1..].ToArray()));
                    break;
                case Ppt when inTile && body.Length >= 1:
                    packed.Add((body[0], body[1..].ToArray()));
                    break;
                case Ppm or Ppt:
                    reporter.Report(JpxDiagnostics.JpxPpmInvalid, DiagnosticSeverity.Warning, "A JPEG 2000 PPM or PPT marker segment is empty or in the wrong header (A.7.4, A.7.5); it is ignored.");
                    break;
            }

            position += 2 + body.Length + 2;
        }

        return false;
    }

    /// <summary>RGN (A.6.3, Tables A.24 to A.26): the Maxshift shift of one component.</summary>
    private static void ParseRegion(ReadOnlySpan<byte> body, JpxImageSize size, JpxMarkerSet markers, CodecReporter reporter)
    {
        if (!ParseComponentIndex(body, size, reporter, out int c, out int used) || body.Length < used + 2 || body[used] != 0)
        {
            Invalid(reporter, "RGN");
            return;
        }

        markers.RoiShift[c] = body[used + 1];
    }

    /// <summary>POC (A.6.6, Table A.32): progression volumes of 7 bytes (9 when Csiz &gt;= 257).</summary>
    private static void ParseProgressionChanges(ReadOnlySpan<byte> body, JpxImageSize size, JpxMarkerSet markers, CodecReporter reporter)
    {
        bool wide = size.Components.Length >= 257;
        int entry = wide ? 9 : 7;
        if (body.Length < entry || body.Length % entry != 0)
        {
            reporter.Report(JpxDiagnostics.JpxPocInvalid, DiagnosticSeverity.Warning, "A JPEG 2000 POC marker segment has a length that is not a whole number of progression volumes; the whole ones are used.");
        }

        for (int offset = 0; offset + entry <= body.Length; offset += entry)
        {
            ReadOnlySpan<byte> e = body[offset..];
            int rs = e[0];
            int cs = wide ? BinaryPrimitives.ReadUInt16BigEndian(e[1..]) : e[1];
            int i = wide ? 3 : 2;
            int lye = BinaryPrimitives.ReadUInt16BigEndian(e[i..]);
            int re = e[i + 2];
            int ce = wide ? BinaryPrimitives.ReadUInt16BigEndian(e[(i + 3)..]) : e[i + 3];
            int order = e[wide ? 8 : 6];
            if (ce == 0)
            {
                ce = wide ? 16384 : 256;
            }

            if (order > 4 || rs >= re || cs >= ce || lye == 0)
            {
                reporter.Report(JpxDiagnostics.JpxPocInvalid, DiagnosticSeverity.Warning, "A JPEG 2000 progression volume of a POC marker segment is empty or has an unknown order; it is skipped.");
                continue;
            }

            markers.Volumes.Add(new JpxProgressionVolume(rs, cs, lye, re, ce, order));
        }
    }

    /// <summary>Reads the Nppm records of the main header's concatenated PPM marker segments, one per tile-part (A.7.4).</summary>
    private sealed class PpmCursor
    {
        private readonly byte[] _data;
        private int _position;

        public PpmCursor(List<(int Index, byte[] Data)> segments)
        {
            StableSort(segments, static s => s.Index);
            _data = [.. segments.SelectMany(s => s.Data)];
        }

        public byte[] Next(CodecReporter reporter)
        {
            if (_position + 4 > _data.Length)
            {
                reporter.Report(JpxDiagnostics.JpxPpmInvalid, DiagnosticSeverity.Warning, "The JPEG 2000 PPM marker segments hold fewer packet-header records than there are tile-parts; the rest have none.");
                _position = _data.Length;
                return [];
            }

            long count = BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(_position));
            _position += 4;
            if (count > _data.Length - _position)
            {
                reporter.Report(JpxDiagnostics.JpxPpmInvalid, DiagnosticSeverity.Warning, "A JPEG 2000 PPM packet-header record runs past the PPM data; it is cut there.");
                count = _data.Length - _position;
            }

            byte[] record = _data.AsSpan(_position, (int)count).ToArray();
            _position += (int)count;
            return record;
        }
    }

    /// <summary>Returns the body of the marker segment at <paramref name="position"/> (after its length field).</summary>
    private static bool TrySegment(ReadOnlySpan<byte> data, int position, CodecReporter reporter, out ReadOnlySpan<byte> body)
    {
        body = default;
        if (position + 4 > data.Length)
        {
            Truncated(reporter);
            return false;
        }

        int length = BinaryPrimitives.ReadUInt16BigEndian(data[(position + 2)..]);
        if (length < 2)
        {
            reporter.Report(JpxDiagnostics.JpxMarkerSegmentInvalid, DiagnosticSeverity.Warning, $"A JPEG 2000 marker segment has the impossible length {length}.");
            return false;
        }

        if (position + 2 + length > data.Length)
        {
            Truncated(reporter);
            return false;
        }

        body = data.Slice(position + 4, length - 2);
        return true;
    }

    private static JpxImageSize? ParseSize(ReadOnlySpan<byte> body, CodecReporter reporter)
    {
        if (body.Length < 36)
        {
            return InvalidSize(reporter, "it is too short");
        }

        int count = BinaryPrimitives.ReadUInt16BigEndian(body[34..]);
        if (count is < 1 or > 16384 || body.Length < 36 + (3 * count))
        {
            return InvalidSize(reporter, $"it declares {count} components");
        }

        var components = new JpxComponentInfo[count];
        for (int c = 0; c < count; c++)
        {
            byte precision = body[36 + (3 * c)];
            int dx = body[37 + (3 * c)];
            int dy = body[38 + (3 * c)];
            int depth = (precision & 0x7F) + 1;
            if (depth > 38 || dx == 0 || dy == 0)
            {
                return InvalidSize(reporter, $"component {c} has {depth} bits or a zero separation");
            }

            components[c] = new JpxComponentInfo(depth, (precision & 0x80) != 0, dx, dy);
        }

        var size = new JpxImageSize
        {
            Width = U32(body, 2),
            Height = U32(body, 6),
            OriginX = U32(body, 10),
            OriginY = U32(body, 14),
            TileWidth = U32(body, 18),
            TileHeight = U32(body, 22),
            TileOriginX = U32(body, 26),
            TileOriginY = U32(body, 30),
            Components = components,
        };

        if (size.Width <= size.OriginX || size.Height <= size.OriginY || size.TileWidth == 0 || size.TileHeight == 0
            || size.TileOriginX > size.OriginX || size.TileOriginY > size.OriginY
            || size.TileOriginX + size.TileWidth <= size.OriginX || size.TileOriginY + size.TileHeight <= size.OriginY)
        {
            return InvalidSize(reporter, "its image and tile areas are inconsistent (B-3, B-4)");
        }

        long wide = JpxMath.CeilDivide(size.Width - size.TileOriginX, size.TileWidth);
        long high = JpxMath.CeilDivide(size.Height - size.TileOriginY, size.TileHeight);
        if (wide > MaxTiles || high > MaxTiles || wide * high > MaxTiles)
        {
            reporter.Report(JpxDiagnostics.JpxLimitExceeded, DiagnosticSeverity.Error, $"The JPEG 2000 codestream declares more than {MaxTiles} tiles.");
            return null;
        }

        return size;
    }

    private static JpxImageSize? InvalidSize(CodecReporter reporter, string reason)
    {
        reporter.Report(JpxDiagnostics.JpxMarkerSegmentInvalid, DiagnosticSeverity.Error, $"The JPEG 2000 SIZ marker segment cannot be used: {reason}.");
        return null;
    }

    private static JpxCodingStyle? ParseCodingStyle(ReadOnlySpan<byte> body, CodecReporter reporter)
    {
        if (body.Length < 5)
        {
            Invalid(reporter, "COD");
            return null;
        }

        int layers = BinaryPrimitives.ReadUInt16BigEndian(body[2..]);
        if (!IsUsableCodingStyle(body) || ParseComponentStyle(body[5..], (body[0] & 1) != 0, reporter) is not { } component)
        {
            Invalid(reporter, "COD");
            return null;
        }

        return new JpxCodingStyle
        {
            MayUseSop = (body[0] & 2) != 0,
            UsesEph = (body[0] & 4) != 0,
            Progression = body[1],
            Layers = layers,
            Transform = body[4],
            Component = component,
        };
    }

    private static JpxComponentStyle? ParseComponentStyle(ReadOnlySpan<byte> body, bool precinctsDefined, CodecReporter reporter)
    {
        if (body.Length < 5)
        {
            Invalid(reporter, "COD or COC");
            return null;
        }

        int levels = body[0];
        int width = (body[1] & 0x0F) + 2;
        int height = (body[2] & 0x0F) + 2;
        if (!IsUsableComponentStyle(body, precinctsDefined))
        {
            Invalid(reporter, "COD or COC");
            return null;
        }

        byte[] precincts = new byte[levels + 1];
        for (int r = 0; r <= levels; r++)
        {
            precincts[r] = precinctsDefined ? body[5 + r] : (byte)0xFF;
            if (r > 0 && ((precincts[r] & 0x0F) == 0 || (precincts[r] >> 4) == 0))
            {
                // A.6.1, Table A.21: only resolution level 0 may have precincts of size 1 (exponent 0).
                Invalid(reporter, "COD or COC");
                precincts[r] = (byte)(precincts[r] | ((precincts[r] & 0x0F) == 0 ? 0x01 : 0) | ((precincts[r] >> 4) == 0 ? 0x10 : 0));
            }
        }

        return new JpxComponentStyle
        {
            Levels = levels,
            BlockWidthExponent = width,
            BlockHeightExponent = height,
            BlockStyle = body[3],
            Reversible = body[4] == 1,
            Precincts = precincts,
        };
    }

    /// <summary>Whether a COD body (Scod, SGcod, SPcod) is one <see cref="ParseCodingStyle"/> accepts (ITU-T T.800 A.6.1, Tables A.12 to A.14).</summary>
    private static bool IsUsableCodingStyle(ReadOnlySpan<byte> body) =>
        body.Length >= 5 && BinaryPrimitives.ReadUInt16BigEndian(body[2..]) != 0 && body[1] <= 4
        && IsUsableComponentStyle(body[5..], (body[0] & 1) != 0);

    /// <summary>
    /// Whether an SPcod or SPcoc body is one <see cref="ParseComponentStyle"/> accepts: at most 32 levels, code-block exponents within
    /// Table A.18's limits, and a precinct size for every resolution level when Scod or Scoc signals them (ITU-T T.800 A.6.1, A.6.2).
    /// </summary>
    private static bool IsUsableComponentStyle(ReadOnlySpan<byte> body, bool precinctsDefined)
    {
        if (body.Length < 5)
        {
            return false;
        }

        int levels = body[0];
        int width = (body[1] & 0x0F) + 2;
        int height = (body[2] & 0x0F) + 2;
        return levels <= 32 && width <= 10 && height <= 10 && width + height <= 12 && (!precinctsDefined || body.Length >= 5 + levels + 1);
    }

    private static bool ParseComponentIndex(ReadOnlySpan<byte> body, JpxImageSize size, CodecReporter reporter, out int component, out int used)
    {
        used = size.Components.Length < 257 ? 1 : 2;
        component = 0;
        if (body.Length <= used)
        {
            Invalid(reporter, "COC or QCC");
            return false;
        }

        component = used == 1 ? body[0] : BinaryPrimitives.ReadUInt16BigEndian(body);
        if (component >= size.Components.Length)
        {
            Invalid(reporter, "COC or QCC");
            return false;
        }

        return true;
    }

    private static JpxQuantization? ParseQuantization(ReadOnlySpan<byte> body, CodecReporter reporter)
    {
        if (body.Length < 2)
        {
            Invalid(reporter, "QCD or QCC");
            return null;
        }

        int style = body[0] & 0x1F;
        int guard = body[0] >> 5;
        ReadOnlySpan<byte> entries = body[1..];
        int count = style == 0 ? entries.Length : entries.Length / 2;
        if (style > 2 || count == 0)
        {
            Invalid(reporter, "QCD or QCC");
            return null;
        }

        int[] exponents = new int[count];
        int[] mantissas = new int[count];
        for (int i = 0; i < count; i++)
        {
            if (style == 0)
            {
                exponents[i] = entries[i] >> 3;
            }
            else
            {
                int value = BinaryPrimitives.ReadUInt16BigEndian(entries[(2 * i)..]);
                exponents[i] = value >> 11;
                mantissas[i] = value & 0x7FF;
            }
        }

        return new JpxQuantization { Style = style, GuardBits = guard, Exponents = exponents, Mantissas = mantissas };
    }

    private static void Invalid(CodecReporter reporter, string segment) => reporter.Report(
        JpxDiagnostics.JpxMarkerSegmentInvalid,
        DiagnosticSeverity.Warning,
        $"A JPEG 2000 {segment} marker segment holds values outside Annex A's ranges; what can be used is kept.");

    private static long U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);

    /// <summary>Walks the boxes of a JP2 file (I.4) and returns the contents of the first box of <paramref name="type"/>.</summary>
    private static (int Offset, int Length)? FindBox(ReadOnlySpan<byte> data, uint type, CodecReporter reporter)
    {
        long position = 0;
        while (position + 8 <= data.Length)
        {
            long length = BinaryPrimitives.ReadUInt32BigEndian(data[(int)position..]);
            uint boxType = BinaryPrimitives.ReadUInt32BigEndian(data[((int)position + 4)..]);
            int header = 8;
            if (length == 1)
            {
                if (position + 16 > data.Length)
                {
                    break;
                }

                ulong extended = BinaryPrimitives.ReadUInt64BigEndian(data[((int)position + 8)..]);
                length = extended > long.MaxValue ? long.MaxValue : (long)extended;
                header = 16;
            }
            else if (length == 0)
            {
                length = data.Length - position;
            }

            if (length < header)
            {
                reporter.Report(JpxDiagnostics.JpxBoxInvalid, DiagnosticSeverity.Warning, $"A JPEG 2000 box has the impossible length {length}; the boxes after it are not read.");
                break;
            }

            long end = length > data.Length - position ? data.Length + 1L : position + length;
            if (end > data.Length)
            {
                if (boxType != type)
                {
                    break;
                }

                end = data.Length;
            }

            if (boxType == type)
            {
                return ((int)position + header, (int)(end - position - header));
            }

            position = end;
        }

        return null;
    }

    /// <summary>Finds the first SOC followed by SIZ.</summary>
    private static (int Offset, int Length)? Scan(ReadOnlySpan<byte> data)
    {
        int found = data.IndexOf((ReadOnlySpan<byte>)[0xFF, 0x4F, 0xFF, 0x51]);
        return found < 0 ? null : (found, data.Length - found);
    }
}
