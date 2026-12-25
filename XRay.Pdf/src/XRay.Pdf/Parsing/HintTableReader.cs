using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters;
using XRay.Pdf.IO;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Parsing;

/// <summary>Reads the hint tables of a linearized file (F.4.2 to F.4.7).</summary>
/// <remarks>
/// <para>Clauses: ISO 32000-2 Annex F.4.1; ISO 32000-2 Annex F.4.2; ISO 32000-2 Annex F.4.3; ISO 32000-2 Annex F.4.4; ISO 32000-2 Annex F.4.5; ISO 32000-2 Annex F.4.6; ISO 32000-2 Annex F.4.7.</para>
/// <para>
/// ISO 32000-2 F.3.6 and F.4.1 to F.4.7. The primary hint stream is the object at <c>H[0]</c>; an overflow stream at <c>H[2]</c> is
/// appended to it. The page offset table starts at 0, the shared object table at the primary stream's <c>S</c> entry, and each
/// optional table of Table F.2 (<c>T</c>, <c>O</c>, <c>A</c>, <c>E</c>, <c>V</c>, <c>I</c>, <c>C</c>, <c>L</c>, <c>R</c>, <c>B</c>) at
/// its own entry. The data is a bit stream read most significant bit first.
/// </para>
/// <para>
/// Alignment follows qpdf, which is validated against Acrobat: every column of items (all pages' item 1, all pages' item 2, …)
/// starts on a byte boundary, where F.4.1 says only that each table does. Offsets at or past the hint stream are moved past it
/// (F.4.1 says "greater than"; a first page stored right after the hint stream needs "or equal").
/// </para>
/// <para>
/// The tables are untrusted: <c>N</c> may not exceed the file's length, no page or group may have more objects than bytes or reach
/// past the file, every count is bounded by the bits left in the data, and every shared object identifier must name a group of the
/// shared object table, so a damaged table cannot claim more objects than the file can hold.
/// </para>
/// <para>
/// A malformed page offset or shared object table makes all the hints unusable. A malformed optional table, or items 5 to 7 of the
/// page offset table that are cut short, drop only that table (or those items) with a diagnostic. The optional tables use the same
/// column alignment as the required ones: each column of items starts on a byte boundary. Table F.10 item 7 and Table F.12 item 5
/// cite Table F.3 item 11 for their width; Table F.10 gives its own (item 6), which is used, and Table F.11 none, so the page offset
/// table's is.
/// </para>
/// <para>
/// Hints are information only. A table that cannot be read yields <see langword="null"/> and a
/// <see cref="FileStructureDiagnostics.LinearizationHintsInvalid"/> diagnostic; it never affects how the document reads. Filtered hint
/// streams (qpdf writes FlateDecode by default) are decoded through the document's filter pipeline (§7.4) first.
/// </para>
/// <para>ISO 32000-2 Annex F.4.1 to Annex F.4.7.</para>
/// </remarks>
internal static class HintTableReader
{
    /// <summary>The most pages, shared references or shared groups a table may describe; more is treated as a malformed table.</summary>
    private const int MaxEntries = 1 << 20;

    private static readonly CosName SharedObjectTable = new("S");

    /// <summary>Reads the hint tables.</summary>
    /// <param name="source">The file.</param>
    /// <param name="loader">The object loader.</param>
    /// <param name="parameters">The linearization parameter dictionary, already validated.</param>
    /// <param name="hintStreams">The <c>H</c> array: offset and length of the primary hint stream, then of the overflow stream.</param>
    /// <param name="streams">The document's filter pipeline, which decodes filtered hint streams.</param>
    /// <param name="diagnostics">Where to report a malformed table.</param>
    /// <returns>The tables, or <see langword="null"/>.</returns>
    public static PdfLinearizationHints? Read(PdfSource source, ObjectLoader loader, CosDictionary parameters, long[] hintStreams, StreamDecoder streams, DiagnosticSink diagnostics)
    {
        CosStream? primary = LoadStream(source, loader, hintStreams[0]);
        CosStream? overflow = null;
        if (primary is null || (hintStreams.Length == 4 && (overflow = LoadStream(source, loader, hintStreams[2])) is null))
        {
            return Invalid(diagnostics, "The H entry of the linearization parameter dictionary does not point at a hint stream.");
        }

        byte[] data = [.. streams.Decode(primary).Span, .. overflow is null ? [] : streams.Decode(overflow).Span];
        if (!primary.Dictionary.TryGetValue(SharedObjectTable, out CosObject? sharedEntry)
            || sharedEntry is not CosInteger { Value: >= 0 } shared
            || shared.Value >= data.Length)
        {
            return Invalid(diagnostics, "The primary hint stream's S entry does not give the position of the shared object hint table.");
        }

        CosDictionary entries = primary.Dictionary;
        var positions = new HintTablePositions(
            shared.Value,
            Position(entries, "T"u8),
            Position(entries, "O"u8),
            Position(entries, "A"u8),
            Position(entries, "E"u8),
            Position(entries, "V"u8),
            Position(entries, "I"u8),
            Position(entries, "C"u8),
            Position(entries, "L"u8),
            Position(entries, "R"u8),
            Position(entries, "B"u8));
        var layout = new HintTableLayout(
            loader.Header.Offset,
            hintStreams[0],
            hintStreams[1],
            ReadInteger(parameters, PdfLinearization.Names.O),
            ReadInteger(parameters, PdfLinearization.Names.N),
            source.Length);
        // A dropped optional table, or items 5 to 7, change nothing read (the objects are found through the cross-reference
        // sections), and producers often leave one stale, so it is information, not a warning. An optional table's is reported
        // when the table is first read.
        PdfLinearizationHints? hints = Parse(
            data,
            positions,
            layout,
            out string? error,
            message => diagnostics.Report(FileStructureDiagnostics.LinearizationHintsInvalid, DiagnosticSeverity.Information, message));
        return error is null ? hints : Invalid(diagnostics, error);
    }

    /// <summary>Decodes the page offset table at the start of <paramref name="data"/> and the shared object table at <paramref name="sharedTable"/>.</summary>
    /// <param name="data">The decoded, concatenated hint stream data.</param>
    /// <param name="sharedTable">The position of the shared object hint table in <paramref name="data"/>.</param>
    /// <param name="layout">What turning table positions into file offsets needs.</param>
    /// <param name="error">Why the tables cannot be read, or <see langword="null"/>.</param>
    /// <returns>The tables, or <see langword="null"/> with <paramref name="error"/> set.</returns>
    public static PdfLinearizationHints? Parse(ReadOnlySpan<byte> data, int sharedTable, HintTableLayout layout, out string? error) =>
        Parse(data, new HintTablePositions(sharedTable), layout, out error, warnings: null);

    /// <summary>Decodes the page offset table at the start of <paramref name="data"/> and every other table at its position.</summary>
    /// <param name="data">The decoded, concatenated hint stream data.</param>
    /// <param name="positions">Where each table starts in <paramref name="data"/>.</param>
    /// <param name="layout">What turning table positions into file offsets needs.</param>
    /// <param name="error">Why the required tables cannot be read, or <see langword="null"/>.</param>
    /// <param name="warnings">Receives why an optional table, or items 5 to 7 of the page offset table, were dropped; or <see langword="null"/>.</param>
    /// <returns>The tables, or <see langword="null"/> with <paramref name="error"/> set.</returns>
    public static PdfLinearizationHints? Parse(ReadOnlySpan<byte> data, HintTablePositions positions, HintTableLayout layout, out string? error, List<string>? warnings) =>
        Parse(data, positions, layout, out error, warnings is null ? null : warnings.Add);

    /// <summary>
    /// Decodes the page offset table at the start of <paramref name="data"/> and the shared object table at its position, and keeps
    /// what the optional tables need: they are decoded when one of them is first read (<see cref="ReadOptionalTables"/>).
    /// </summary>
    /// <param name="data">The decoded, concatenated hint stream data.</param>
    /// <param name="positions">Where each table starts in <paramref name="data"/>.</param>
    /// <param name="layout">What turning table positions into file offsets needs.</param>
    /// <param name="error">Why the required tables cannot be read, or <see langword="null"/>.</param>
    /// <param name="report">Receives why an optional table, or items 5 to 7 of the page offset table, were dropped; or <see langword="null"/>.</param>
    /// <returns>The tables, or <see langword="null"/> with <paramref name="error"/> set.</returns>
    public static PdfLinearizationHints? Parse(ReadOnlySpan<byte> data, HintTablePositions positions, HintTableLayout layout, out string? error, Action<string>? report)
    {
        error = null;
        if (layout.PageCount < 0 || layout.PageCount > MaxEntries || layout.PageCount > layout.FileLength)
        {
            error = "The linearization parameter dictionary's N entry is too large for a hint table.";
            return null;
        }

        if (positions.Shared < 0 || positions.Shared >= data.Length)
        {
            error = "The primary hint stream's S entry does not give the position of the shared object hint table.";
            return null;
        }

        var pageReader = new HintBitReader(data);
        if (!TryReadPages(ref pageReader, layout, out PageTable pageTable, out bool pagesOverfull))
        {
            error = pagesOverfull
                ? "The page offset hint table gives a page more objects than bytes."
                : "The page offset hint table is truncated or malformed.";
            return null;
        }

        var sharedReader = new HintBitReader(data[(int)positions.Shared..]);
        if (!TryReadSharedObjects(ref sharedReader, layout, pageTable.FirstPageLocation, out List<PdfSharedObjectHint> groups, out bool groupsOverfull))
        {
            error = groupsOverfull
                ? "The shared object hint table gives a group more objects than bytes."
                : "The shared object hint table is truncated or malformed.";
            return null;
        }

        if (!IdentifiersExist(pageTable.Pages, groups.Count))
        {
            error = "The page offset hint table names a shared object group the shared object hint table does not have.";
            return null;
        }

        if (!pageTable.ContentItemsRead)
        {
            report?.Invoke("Items 5 to 7 of the page offset hint table (shared object positions, content stream offsets and lengths) are truncated or malformed; they are ignored.");
        }

        OptionalHintSource? optional = positions.HasOptionalTables
            ? new OptionalHintSource(data.ToArray(), positions, new OptionalContext(layout, groups.Count, pageTable.IdentifierWidth, report))
            : null;
        return new PdfLinearizationHints(pageTable.Pages, groups, optional) { SharedObjectPositionDenominator = pageTable.Denominator };
    }

    /// <summary>Decodes the optional tables of Table F.2 (F.4.4 to F.4.7), each at its position; one that cannot be read is left out.</summary>
    /// <param name="source">The hint stream data, the tables' positions and what they are checked against.</param>
    /// <returns>The tables.</returns>
    public static OptionalHintTables ReadOptionalTables(OptionalHintSource source)
    {
        ReadOnlySpan<byte> data = source.Data;
        HintTablePositions positions = source.Positions;
        OptionalContext context = source.Context;
        var tables = new OptionalHintTables
        {
            Thumbnails = ReadOptional<PdfThumbnailHints>(data, positions.Thumbnails, "thumbnail", context, TryReadThumbnails),
            Outline = ReadOptional<PdfGenericHint>(data, positions.Outline, "outline", context, TryReadGeneric),
            Threads = ReadOptional<PdfGenericHint>(data, positions.Threads, "thread information", context, TryReadGeneric),
            NamedDestinations = ReadOptional<PdfGenericHint>(data, positions.NamedDestinations, "named destination", context, TryReadGeneric),
            Information = ReadOptional<PdfGenericHint>(data, positions.Information, "information dictionary", context, TryReadGeneric),
            PageLabels = ReadOptional<PdfGenericHint>(data, positions.PageLabels, "page label", context, TryReadGeneric),
            InteractiveForm = ReadOptional<PdfExtendedGenericHint>(data, positions.InteractiveForm, "interactive form", context, TryReadExtendedGeneric),
            LogicalStructure = ReadOptional<PdfExtendedGenericHint>(data, positions.LogicalStructure, "logical structure", context, TryReadExtendedGeneric),
            Renditions = ReadOptional<PdfExtendedGenericHint>(data, positions.Renditions, "renditions name tree", context, TryReadExtendedGeneric),
            EmbeddedFiles = ReadOptional<IReadOnlyList<PdfEmbeddedFileHint>>(data, positions.EmbeddedFiles, "embedded file stream", context, TryReadEmbeddedFiles),
        };
        tables.Groups = Groups(tables);
        return tables;
    }

    /// <summary>Every run of consecutively numbered objects <paramref name="tables"/> place, for the hinted object search (Annex G.3).</summary>
    private static List<PdfGenericHint> Groups(OptionalHintTables tables)
    {
        var groups = new List<PdfGenericHint>();
        if (tables.Thumbnails is { } thumbnails)
        {
            foreach (PdfThumbnailHint thumbnail in thumbnails.Thumbnails)
            {
                groups.Add(new PdfGenericHint(thumbnail.FirstObjectNumber, thumbnail.ObjectCount, thumbnail.Offset, thumbnail.Length));
            }

            if (thumbnails.SharedObjects is { } shared)
            {
                groups.Add(shared);
            }
        }

        foreach (PdfGenericHint? group in (PdfGenericHint?[])[tables.Outline, tables.Threads, tables.NamedDestinations, tables.Information, tables.PageLabels])
        {
            if (group is not null)
            {
                groups.Add(group);
            }
        }

        foreach (PdfExtendedGenericHint? group in (PdfExtendedGenericHint?[])[tables.InteractiveForm, tables.LogicalStructure, tables.Renditions])
        {
            if (group is not null)
            {
                groups.Add(new PdfGenericHint(group.FirstObjectNumber, group.ObjectCount, group.Offset, group.Length));
            }
        }

        foreach (PdfEmbeddedFileHint group in tables.EmbeddedFiles ?? [])
        {
            if (group.ObjectCount > 0)
            {
                groups.Add(new PdfGenericHint(group.FirstObjectNumber, group.ObjectCount, group.Offset, group.Length));
            }
        }

        return groups;
    }

    /// <summary>Whether every page's shared object identifiers (Table F.4 item 4) name a group of the shared object table.</summary>
    private static bool IdentifiersExist(List<PdfPageHint> pages, int groupCount)
    {
        foreach (PdfPageHint page in pages)
        {
            foreach (int identifier in page.SharedObjects)
            {
                if (identifier >= groupCount)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>Reads the page offset hint table (F.4.2, Tables F.3 and F.4).</summary>
    private static bool TryReadPages(ref HintBitReader reader, HintTableLayout context, out PageTable table, out bool overfull)
    {
        table = default;
        overfull = false;
        long minObjects = reader.Read(32);
        long firstPageLocation = reader.Read(32);
        int bitsObjects = reader.ReadWidth();
        long minLength = reader.Read(32);
        int bitsLength = reader.ReadWidth();
        long minContentOffset = reader.Read(32);
        int bitsContentOffset = reader.ReadWidth();
        long minContentLength = reader.Read(32);
        int bitsContentLength = reader.ReadWidth();
        int bitsShared = reader.ReadWidth();
        int bitsIdentifier = reader.ReadWidth();
        int bitsNumerator = reader.ReadWidth();
        long denominator = reader.Read(16);
        if (reader.Failed)
        {
            return false;
        }

        int count = (int)context.PageCount;
        long[] objects = reader.ReadColumn(count, bitsObjects);
        long[] lengths = reader.ReadColumn(count, bitsLength);
        long[] sharedCounts = reader.ReadColumn(count, bitsShared);
        if (reader.Failed || sharedCounts.Sum() > MaxEntries)
        {
            return false;
        }

        // Item 4 of every page, page after page, then aligned (qpdf reads page 0's too when Acrobat writes them).
        var identifiers = new int[count][];
        for (int page = 0; page < count; page++)
        {
            identifiers[page] = new int[sharedCounts[page]];
            for (int index = 0; index < identifiers[page].Length; index++)
            {
                identifiers[page][index] = (int)reader.Read(bitsIdentifier);
            }
        }

        reader.AlignToByte();
        if (reader.Failed)
        {
            return false;
        }

        // Items 5, 6 and 7: information only, so a table cut short before them keeps its pages.
        var numerators = new int[count][];
        for (int page = 0; page < count; page++)
        {
            numerators[page] = new int[sharedCounts[page]];
            for (int index = 0; index < numerators[page].Length; index++)
            {
                numerators[page][index] = (int)reader.Read(bitsNumerator);
            }
        }

        reader.AlignToByte();
        long[] contentOffsets = reader.ReadColumn(count, bitsContentOffset);
        long[] contentLengths = reader.ReadColumn(count, bitsContentLength);
        bool contentItemsRead = !reader.Failed;

        var pages = new List<PdfPageHint>(count);
        long location = firstPageLocation;
        long objectNumber = context.FirstPageObjectNumber;
        for (int page = 0; page < count; page++)
        {
            long objectCount = minObjects + objects[page];
            long length = minLength + lengths[page];
            if (!HoldsItsObjects(objectCount, length))
            {
                overfull = true;
                return false;
            }

            if (objectCount > int.MaxValue || objectNumber + objectCount > int.MaxValue)
            {
                return false;
            }

            pages.Add(new PdfPageHint((int)objectNumber, (int)objectCount, context.Absolute(location), length, identifiers[page])
            {
                SharedObjectPositions = contentItemsRead ? numerators[page] : [],
                ContentOffset = contentItemsRead ? minContentOffset + contentOffsets[page] : 0,
                ContentLength = contentItemsRead ? minContentLength + contentLengths[page] : 0,
            });
            location += length;
            objectNumber = page == 0 ? 1 : objectNumber + objectCount;
        }

        table = new PageTable(pages, firstPageLocation, bitsIdentifier, (int)denominator, contentItemsRead);
        return true;
    }

    /// <summary>Reads the shared object hint table (F.4.3, Tables F.5 and F.6).</summary>
    private static bool TryReadSharedObjects(ref HintBitReader reader, HintTableLayout context, long firstPageLocation, out List<PdfSharedObjectHint> groups, out bool overfull)
    {
        groups = [];
        overfull = false;
        long firstSharedObject = reader.Read(32);
        long firstSharedLocation = reader.Read(32);
        long firstPageEntries = reader.Read(32);
        long totalEntries = reader.Read(32);
        int bitsObjects = reader.ReadWidth();
        long minLength = reader.Read(32);
        int bitsLength = reader.ReadWidth();
        if (reader.Failed || firstPageEntries > totalEntries || totalEntries > MaxEntries)
        {
            return false;
        }

        int count = (int)totalEntries;
        long[] lengths = reader.ReadColumn(count, bitsLength);
        long[] signed = reader.ReadColumn(count, 1);
        if (reader.Failed)
        {
            return false;
        }

        // Item 3, the 128-bit MD5 signature, for each group that has one (qpdf: no alignment needed, the column is aligned).
        foreach (long flag in signed)
        {
            if (flag != 0)
            {
                reader.Skip(128);
            }
        }

        long[] objectCounts = reader.ReadColumn(count, bitsObjects);
        if (reader.Failed)
        {
            return false;
        }

        long location = firstPageLocation;
        long objectNumber = context.FirstPageObjectNumber;
        for (int index = 0; index < count; index++)
        {
            if (index == firstPageEntries)
            {
                location = firstSharedLocation;
                objectNumber = firstSharedObject;
            }

            long objectCount = objectCounts[index] + 1;
            long length = minLength + lengths[index];
            if (!HoldsItsObjects(objectCount, length))
            {
                overfull = true;
                return false;
            }

            if (objectNumber + objectCount > int.MaxValue)
            {
                return false;
            }

            groups.Add(new PdfSharedObjectHint((int)objectNumber, (int)objectCount, context.Absolute(location), length));
            location += length;
            objectNumber += objectCount;
        }

        return true;
    }

    /// <summary>Reads one optional table, or reports why it is dropped.</summary>
    private static T? ReadOptional<T>(ReadOnlySpan<byte> data, long? position, string name, OptionalContext context, OptionalTableReader<T> read)
        where T : class
    {
        if (position is not { } start)
        {
            return null;
        }

        if (start < 0 || start >= data.Length)
        {
            context.Report?.Invoke($"The primary hint stream's entry for the {name} hint table does not give a position in the hint stream; the table is ignored.");
            return null;
        }

        var reader = new HintBitReader(data[(int)start..]);
        if (read(ref reader, context, out T? table) && !reader.Failed)
        {
            return table;
        }

        context.Report?.Invoke($"The {name} hint table is truncated or malformed; it is ignored.");
        return null;
    }

    /// <summary>Reads a generic hint table (F.4.5, Table F.9).</summary>
    private static bool TryReadGeneric(ref HintBitReader reader, OptionalContext context, out PdfGenericHint? table)
    {
        table = null;
        long first = reader.Read(32);
        long location = reader.Read(32);
        long count = reader.Read(32);
        long length = reader.Read(32);
        if (reader.Failed || !context.TryGroup(first, location, count, length, out PdfGenericHint? group))
        {
            return false;
        }

        table = group;
        return true;
    }

    /// <summary>Reads an extended generic hint table (F.4.6, Table F.10).</summary>
    private static bool TryReadExtendedGeneric(ref HintBitReader reader, OptionalContext context, out PdfExtendedGenericHint? table)
    {
        table = null;
        long first = reader.Read(32);
        long location = reader.Read(32);
        long count = reader.Read(32);
        long length = reader.Read(32);
        long references = reader.Read(32);
        int bitsIdentifier = reader.ReadWidth();
        if (reader.Failed || references > MaxEntries || !context.TryGroup(first, location, count, length, out PdfGenericHint? group))
        {
            return false;
        }

        long[] identifiers = reader.ReadColumn((int)references, bitsIdentifier);
        if (reader.Failed || !context.TryIdentifiers(identifiers, out int[] shared))
        {
            return false;
        }

        table = new PdfExtendedGenericHint(group!.FirstObjectNumber, group.ObjectCount, group.Offset, group.Length, shared);
        return true;
    }

    /// <summary>Reads the thumbnail hint table (F.4.4, Tables F.7 and F.8).</summary>
    private static bool TryReadThumbnails(ref HintBitReader reader, OptionalContext context, out PdfThumbnailHints? table)
    {
        table = null;
        long firstObject = reader.Read(32);
        long firstLocation = reader.Read(32);
        long count = reader.Read(32);
        int bitsSkipped = reader.ReadWidth();
        long minLength = reader.Read(32);
        int bitsLength = reader.ReadWidth();
        long minObjects = reader.Read(32);
        int bitsObjects = reader.ReadWidth();
        long sharedObject = reader.Read(32);
        long sharedLocation = reader.Read(32);
        long sharedCount = reader.Read(32);
        long sharedLength = reader.Read(32);
        if (reader.Failed || count > MaxEntries || count > context.Layout.PageCount)
        {
            return false;
        }

        int entries = (int)count;
        long[] skipped = reader.ReadColumn(entries, bitsSkipped);
        long[] objects = reader.ReadColumn(entries, bitsObjects);
        long[] lengths = reader.ReadColumn(entries, bitsLength);
        if (reader.Failed)
        {
            return false;
        }

        var thumbnails = new List<PdfThumbnailHint>(entries);
        long page = -1;
        long objectNumber = firstObject;
        long location = firstLocation;
        for (int index = 0; index < entries; index++)
        {
            page += skipped[index] + 1;
            if (page >= context.Layout.PageCount || !context.TryGroup(objectNumber, location, minObjects + objects[index], minLength + lengths[index], out PdfGenericHint? group))
            {
                return false;
            }

            thumbnails.Add(new PdfThumbnailHint((int)page, group!.FirstObjectNumber, group.ObjectCount, group.Offset, group.Length));
            objectNumber += group.ObjectCount;
            location += group.Length;
        }

        PdfGenericHint? shared = null;
        if (sharedCount > 0 && !context.TryGroup(sharedObject, sharedLocation, sharedCount, sharedLength, out shared))
        {
            return false;
        }

        table = new PdfThumbnailHints(thumbnails, shared);
        return true;
    }

    /// <summary>Reads the embedded file stream hint table (F.4.7, Tables F.11 and F.12).</summary>
    private static bool TryReadEmbeddedFiles(ref HintBitReader reader, OptionalContext context, out IReadOnlyList<PdfEmbeddedFileHint>? table)
    {
        table = null;
        long firstObject = reader.Read(32);
        long firstLocation = reader.Read(32);
        long count = reader.Read(32);
        int bitsStream = reader.ReadWidth();
        int bitsObjects = reader.ReadWidth();
        int bitsLength = reader.ReadWidth();
        int bitsShared = reader.ReadWidth();
        if (reader.Failed || count > MaxEntries)
        {
            return false;
        }

        int entries = (int)count;
        long[] streams = reader.ReadColumn(entries, bitsStream);
        long[] objects = reader.ReadColumn(entries, bitsObjects);
        long[] lengths = reader.ReadColumn(entries, bitsLength);
        long[] sharedCounts = reader.ReadColumn(entries, bitsShared);
        if (reader.Failed || sharedCounts.Sum() > MaxEntries)
        {
            return false;
        }

        var identifiers = new long[entries][];
        for (int index = 0; index < entries; index++)
        {
            identifiers[index] = new long[sharedCounts[index]];
            for (int item = 0; item < identifiers[index].Length; item++)
            {
                identifiers[index][item] = reader.Read(context.IdentifierWidth);
            }
        }

        reader.AlignToByte();
        if (reader.Failed)
        {
            return false;
        }

        var groups = new List<PdfEmbeddedFileHint>(entries);
        long objectNumber = firstObject;
        long location = firstLocation;
        for (int index = 0; index < entries; index++)
        {
            long objectCount = objects[index];
            long length = lengths[index];
            if (streams[index] is <= 0 or > int.MaxValue || !context.TryIdentifiers(identifiers[index], out int[] shared))
            {
                return false;
            }

            // A group of shared object references only has no objects and no bytes (Table F.12, items 2 and 3).
            if (objectCount == 0 && length == 0)
            {
                groups.Add(new PdfEmbeddedFileHint((int)streams[index], (int)Math.Clamp(objectNumber, 0, int.MaxValue), 0, context.Layout.Absolute(location), 0, shared));
                continue;
            }

            if (!context.TryGroup(objectNumber, location, objectCount, length, out PdfGenericHint? group))
            {
                return false;
            }

            groups.Add(new PdfEmbeddedFileHint((int)streams[index], group!.FirstObjectNumber, group.ObjectCount, group.Offset, group.Length, shared));
            objectNumber += objectCount;
            location += length;
        }

        table = groups;
        return true;
    }

    /// <summary>
    /// Whether a page or group of <paramref name="objectCount"/> objects can occupy <paramref name="length"/> bytes: each object takes
    /// at least one of them (F.4.2 items 1 and 2, F.4.3 items 1 and 4 describe the file's own objects and their byte ranges). A count
    /// larger than its length is a damaged table, and trusting it would size the object search by it.
    /// </summary>
    private static bool HoldsItsObjects(long objectCount, long length) => length >= 0 && objectCount <= length;

    /// <summary>Loads the stream whose <c>N G obj</c> header is at <paramref name="offset"/> (relative to the header).</summary>
    private static CosStream? LoadStream(PdfSource source, ObjectLoader loader, long offset)
    {
        if (offset > source.Length - loader.Header.Offset)
        {
            return null;
        }

        using PdfSource.WindowHold hold = source.HoldWindows();
        ReadOnlySpan<byte> window = source.GetWindow(loader.Header.Offset + offset).Span;
        var lexer = new CosLexer(window);
        if (!StructureTokens.TryReadUnsigned(ref lexer, out long number)
            || !StructureTokens.TryReadUnsigned(ref lexer, out long generation)
            || !StructureTokens.TryReadKeyword(ref lexer, "obj"u8)
            || number is 0 or > int.MaxValue
            || generation > CosReference.MaxGeneration)
        {
            return null;
        }

        return loader.Load(new CosReference((int)number, (int)generation)) as CosStream;
    }

    private static PdfLinearizationHints? Invalid(DiagnosticSink diagnostics, string message)
    {
        diagnostics.Report(FileStructureDiagnostics.LinearizationHintsInvalid, DiagnosticSeverity.Warning, message + " The hints are ignored.");
        return null;
    }

    private static long ReadInteger(CosDictionary dictionary, CosName key) =>
        dictionary.TryGetValue(key, out CosObject? value) && value is CosInteger integer ? integer.Value : 0;

    /// <summary>The position entry <paramref name="key"/> of the primary hint stream: <see langword="null"/> when absent, -1 when not an integer.</summary>
    private static long? Position(CosDictionary dictionary, ReadOnlySpan<byte> key) =>
        !dictionary.TryGetValue(new CosName(key), out CosObject? value) ? null : value is CosInteger { Value: >= 0 } integer ? integer.Value : -1;

    /// <summary>Reads one optional table.</summary>
    private delegate bool OptionalTableReader<T>(ref HintBitReader reader, OptionalContext context, out T? table)
        where T : class;

    /// <summary>The page offset hint table, decoded.</summary>
    private readonly record struct PageTable(List<PdfPageHint> Pages, long FirstPageLocation, int IdentifierWidth, int Denominator, bool ContentItemsRead);

    /// <summary>What the optional tables are checked against: the file, the shared object groups, and the page offset table's identifier width.</summary>
    internal sealed class OptionalContext(HintTableLayout layout, int sharedGroupCount, int identifierWidth, Action<string>? report)
    {
        /// <summary>Gets what turning table positions into file offsets needs.</summary>
        public HintTableLayout Layout { get; } = layout;

        /// <summary>Gets the number of shared object groups.</summary>
        public int SharedGroupCount { get; } = sharedGroupCount;

        /// <summary>Gets the page offset table's shared object identifier width (Table F.3 item 11).</summary>
        public int IdentifierWidth { get; } = identifierWidth;

        /// <summary>Gets what receives why a table was dropped, or <see langword="null"/>.</summary>
        public Action<string>? Report { get; } = report;

        /// <summary>
        /// Makes a group from its stated object number, location, object count and length when they are possible: a first object
        /// number of 1 or more, at least one object and no more objects than bytes, numbers that fit, and bytes inside the file.
        /// </summary>
        public bool TryGroup(long firstObject, long location, long count, long length, out PdfGenericHint? group)
        {
            group = null;
            if (firstObject < 1 || count < 1 || !HoldsItsObjects(count, length) || firstObject + count > int.MaxValue)
            {
                return false;
            }

            long offset = Layout.Absolute(location);
            if (offset < Layout.HeaderOffset || offset > Layout.FileLength || length > Layout.FileLength - offset)
            {
                return false;
            }

            group = new PdfGenericHint((int)firstObject, (int)count, offset, length);
            return true;
        }

        /// <summary>Checks that every identifier names a group of the shared object table.</summary>
        public bool TryIdentifiers(long[] identifiers, out int[] shared)
        {
            shared = new int[identifiers.Length];
            for (int index = 0; index < identifiers.Length; index++)
            {
                if (identifiers[index] >= SharedGroupCount)
                {
                    return false;
                }

                shared[index] = (int)identifiers[index];
            }

            return true;
        }
    }
}

/// <summary>What decoding the optional hint tables needs: the hint stream data, the tables' positions, and what they are checked against.</summary>
/// <remarks>ISO 32000-2 F.4.4 to F.4.7 and Table F.2.</remarks>
/// <param name="data">The decoded, concatenated hint stream data.</param>
/// <param name="positions">Where each table starts in the data.</param>
/// <param name="context">What the tables are checked against.</param>
internal sealed class OptionalHintSource(byte[] data, HintTablePositions positions, HintTableReader.OptionalContext context)
{
    /// <summary>Gets the decoded, concatenated hint stream data.</summary>
    public byte[] Data { get; } = data;

    /// <summary>Gets where each table starts in <see cref="Data"/>.</summary>
    public HintTablePositions Positions { get; } = positions;

    /// <summary>Gets what the tables are checked against.</summary>
    public HintTableReader.OptionalContext Context { get; } = context;
}

/// <summary>The optional hint tables of Table F.2, decoded; a table that is absent or cannot be read is <see langword="null"/>.</summary>
/// <remarks>ISO 32000-2 F.4.4 to F.4.7 and Table F.2.</remarks>
internal sealed class OptionalHintTables
{
    /// <summary>Gets the thumbnail hint table.</summary>
    public PdfThumbnailHints? Thumbnails { get; init; }

    /// <summary>Gets the outline hint table.</summary>
    public PdfGenericHint? Outline { get; init; }

    /// <summary>Gets the thread information hint table.</summary>
    public PdfGenericHint? Threads { get; init; }

    /// <summary>Gets the named destination hint table.</summary>
    public PdfGenericHint? NamedDestinations { get; init; }

    /// <summary>Gets the information dictionary hint table.</summary>
    public PdfGenericHint? Information { get; init; }

    /// <summary>Gets the page label hint table.</summary>
    public PdfGenericHint? PageLabels { get; init; }

    /// <summary>Gets the interactive form hint table.</summary>
    public PdfExtendedGenericHint? InteractiveForm { get; init; }

    /// <summary>Gets the logical structure hint table.</summary>
    public PdfExtendedGenericHint? LogicalStructure { get; init; }

    /// <summary>Gets the renditions name tree hint table.</summary>
    public PdfExtendedGenericHint? Renditions { get; init; }

    /// <summary>Gets the embedded file stream hint table.</summary>
    public IReadOnlyList<PdfEmbeddedFileHint>? EmbeddedFiles { get; init; }

    /// <summary>Gets every run of consecutively numbered objects the tables place.</summary>
    public IReadOnlyList<PdfGenericHint> Groups { get; set; } = [];
}
