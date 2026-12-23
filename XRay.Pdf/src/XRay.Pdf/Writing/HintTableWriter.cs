using System.Numerics;

namespace XRay.Pdf.Writing;

/// <summary>What the hint tables of a linearized file say (ISO 32000-2 F.4.2 to F.4.5).</summary>
/// <param name="FirstPageOffset">The first page's page object's offset, as if the primary hint stream were not present (F.4.1).</param>
/// <param name="PageObjectCounts">The number of objects of each page, the page object included (Table F.4, item 1).</param>
/// <param name="PageLengths">The length of each page in bytes (Table F.4, item 2).</param>
/// <param name="SharedIdentifiers">The shared object hint table entries each page uses (Table F.4, items 3 and 4).</param>
/// <param name="FirstPageSharedCount">The number of shared object entries for the first page's objects (Table F.5, item 3).</param>
/// <param name="SharedLengths">The length of each shared object group, the first page's first (Table F.6, item 1).</param>
/// <param name="FirstSharedObject">The number of the first object of part 8, or 0 when it is empty (Table F.5, item 1).</param>
/// <param name="FirstSharedOffset">Its offset, as if the primary hint stream were not present, or 0 (Table F.5, item 2).</param>
/// <param name="GenericTables">
/// The generic hint tables (F.4.5, Table F.9), each under its key in the hint stream's dictionary (Table F.2): <c>O</c>, <c>A</c>,
/// <c>E</c>, <c>I</c>, <c>L</c>.
/// </param>
/// <param name="Thumbnails">The thumbnail hint table (F.4.4), or <see langword="null"/> when no page has a thumbnail image of its own.</param>
internal sealed record LinearizationHints(
    long FirstPageOffset,
    IReadOnlyList<int> PageObjectCounts,
    IReadOnlyList<long> PageLengths,
    IReadOnlyList<int[]> SharedIdentifiers,
    int FirstPageSharedCount,
    IReadOnlyList<long> SharedLengths,
    int FirstSharedObject,
    long FirstSharedOffset,
    IReadOnlyList<(string Key, HintGroup Group)> GenericTables,
    ThumbnailHintTable? Thumbnails);

/// <summary>A group of consecutively numbered objects stored together (Table F.9).</summary>
/// <param name="FirstObject">The first object's number.</param>
/// <param name="Offset">Its offset, as if the primary hint stream were not present (F.4.1).</param>
/// <param name="Count">The number of objects.</param>
/// <param name="Length">The group's length in bytes.</param>
internal readonly record struct HintGroup(int FirstObject, long Offset, int Count, long Length);

/// <summary>What the thumbnail hint table says (F.4.4, Tables F.7 and F.8).</summary>
/// <param name="Thumbnails">Each thumbnail image in page order: its page index and its group.</param>
/// <param name="SharedObjects">The thumbnail shared objects section, or <see langword="null"/>.</param>
internal sealed record ThumbnailHintTable(IReadOnlyList<(int Page, HintGroup Group)> Thumbnails, HintGroup? SharedObjects);

/// <summary>Encodes the hint tables of a linearized file into the data of its primary hint stream (ISO 32000-2 F.4).</summary>
/// <remarks>
/// <para>
/// ISO 32000-2 F.4.1 to F.4.5. The data is a bit stream, most significant bit first; each table starts on a byte boundary,
/// and so does each column of items (all pages' item 1, all pages' item 2, …), as qpdf writes it and as the reader
/// (<c>HintTableReader</c>) reads it. Following qpdf, which follows Acrobat's implementation notes: every shared object group holds
/// one object, the content stream offset and length items repeat the page's offset and length (Acrobat ignores them), shared object
/// references have no fractional position (numerator width 0, denominator 4), and no group carries an MD5 signature. The thumbnail
/// table's columns are byte-aligned the same way, as the reader expects.
/// </para>
/// </remarks>
internal static class HintTableWriter
{
    /// <summary>Writes the tables.</summary>
    /// <param name="hints">What the tables say.</param>
    /// <param name="positions">
    /// Receives where each table but the page offset table starts in the data, under its key in the hint stream's dictionary
    /// (Table F.2): <c>S</c> always, then <c>T</c> and the generic tables' keys when written.
    /// </param>
    /// <returns>The decoded hint stream data.</returns>
    public static byte[] Write(LinearizationHints hints, out IReadOnlyList<(string Key, int Position)> positions)
    {
        var writer = new BitWriter();
        var tables = new List<(string Key, int Position)>();
        WritePageOffsetTable(writer, hints);
        tables.Add(("S", writer.Length));
        WriteSharedObjectTable(writer, hints);
        if (hints.Thumbnails is { } thumbnails)
        {
            tables.Add(("T", writer.Length));
            WriteThumbnailTable(writer, thumbnails);
        }

        foreach ((string key, HintGroup group) in hints.GenericTables)
        {
            tables.Add((key, writer.Length));
            WriteGroup(writer, group);
        }

        positions = tables;
        return writer.ToArray();
    }

    /// <summary>Writes a generic hint table (F.4.5, Table F.9).</summary>
    private static void WriteGroup(BitWriter writer, HintGroup group)
    {
        writer.Write((ulong)group.FirstObject, 32);
        writer.Write((ulong)group.Offset, 32);
        writer.Write((ulong)group.Count, 32);
        writer.Write((ulong)group.Length, 32);
    }

    /// <summary>Writes the thumbnail hint table (F.4.4, Tables F.7 and F.8).</summary>
    private static void WriteThumbnailTable(BitWriter writer, ThumbnailHintTable table)
    {
        var skipped = new long[table.Thumbnails.Count];
        int previous = -1;
        for (int index = 0; index < skipped.Length; index++)
        {
            skipped[index] = table.Thumbnails[index].Page - previous - 1;
            previous = table.Thumbnails[index].Page;
        }

        int minObjects = table.Thumbnails.Min(item => item.Group.Count);
        long minLength = table.Thumbnails.Min(item => item.Group.Length);
        int bitsSkipped = BitsFor(skipped.Max());
        int bitsLength = BitsFor(table.Thumbnails.Max(item => item.Group.Length) - minLength);
        int bitsObjects = BitsFor(table.Thumbnails.Max(item => item.Group.Count) - minObjects);
        HintGroup first = table.Thumbnails[0].Group;
        HintGroup shared = table.SharedObjects ?? default;
        writer.Write((ulong)first.FirstObject, 32); // 1
        writer.Write((ulong)first.Offset, 32); // 2
        writer.Write((ulong)table.Thumbnails.Count, 32); // 3
        writer.Write((ulong)bitsSkipped, 16); // 4
        writer.Write((ulong)minLength, 32); // 5
        writer.Write((ulong)bitsLength, 16); // 6
        writer.Write((ulong)minObjects, 32); // 7
        writer.Write((ulong)bitsObjects, 16); // 8
        writer.Write((ulong)shared.FirstObject, 32); // 9
        writer.Write((ulong)shared.Offset, 32); // 10
        writer.Write((ulong)shared.Count, 32); // 11
        writer.Write((ulong)shared.Length, 32); // 12
        foreach (long count in skipped)
        {
            writer.Write((ulong)count, bitsSkipped);
        }

        writer.Align();
        foreach ((int _, HintGroup group) in table.Thumbnails)
        {
            writer.Write((ulong)(group.Count - minObjects), bitsObjects);
        }

        writer.Align();
        foreach ((int _, HintGroup group) in table.Thumbnails)
        {
            writer.Write((ulong)(group.Length - minLength), bitsLength);
        }

        writer.Align();
    }

    /// <summary>Writes the page offset hint table (F.4.2, Tables F.3 and F.4).</summary>
    private static void WritePageOffsetTable(BitWriter writer, LinearizationHints hints)
    {
        int pages = hints.PageObjectCounts.Count;
        int minObjects = hints.PageObjectCounts.Min();
        int maxObjects = hints.PageObjectCounts.Max();
        long minLength = hints.PageLengths.Min();
        long maxLength = hints.PageLengths.Max();
        int maxShared = hints.SharedIdentifiers.Max(identifiers => identifiers.Length);
        int bitsObjects = BitsFor(maxObjects - minObjects);
        int bitsLength = BitsFor(maxLength - minLength);
        int bitsShared = BitsFor(maxShared);
        int bitsIdentifier = BitsFor(hints.SharedLengths.Count);

        writer.Write((ulong)minObjects, 32); // 1
        writer.Write((ulong)hints.FirstPageOffset, 32); // 2
        writer.Write((ulong)bitsObjects, 16); // 3
        writer.Write((ulong)minLength, 32); // 4
        writer.Write((ulong)bitsLength, 16); // 5
        writer.Write(0, 32); // 6: least content stream offset
        writer.Write(0, 16); // 7
        writer.Write((ulong)minLength, 32); // 8: least content stream length (the page length, as Acrobat)
        writer.Write((ulong)bitsLength, 16); // 9
        writer.Write((ulong)bitsShared, 16); // 10
        writer.Write((ulong)bitsIdentifier, 16); // 11
        writer.Write(0, 16); // 12: numerator width
        writer.Write(4, 16); // 13: denominator

        for (int page = 0; page < pages; page++)
        {
            writer.Write((ulong)(hints.PageObjectCounts[page] - minObjects), bitsObjects);
        }

        writer.Align();
        for (int page = 0; page < pages; page++)
        {
            writer.Write((ulong)(hints.PageLengths[page] - minLength), bitsLength);
        }

        writer.Align();
        for (int page = 0; page < pages; page++)
        {
            writer.Write((ulong)hints.SharedIdentifiers[page].Length, bitsShared);
        }

        writer.Align();
        foreach (int[] identifiers in hints.SharedIdentifiers)
        {
            foreach (int identifier in identifiers)
            {
                writer.Write((ulong)identifier, bitsIdentifier);
            }
        }

        writer.Align();

        // Items 5 (numerators, 0 bits wide) and 6 (content offsets, 0 bits wide) take no space; item 7 repeats item 2.
        for (int page = 0; page < pages; page++)
        {
            writer.Write((ulong)(hints.PageLengths[page] - minLength), bitsLength);
        }

        writer.Align();
    }

    /// <summary>Writes the shared object hint table (F.4.3, Tables F.5 and F.6), one object per group.</summary>
    private static void WriteSharedObjectTable(BitWriter writer, LinearizationHints hints)
    {
        long minLength = hints.SharedLengths.Min();
        int bitsLength = BitsFor(hints.SharedLengths.Max() - minLength);
        writer.Write((ulong)hints.FirstSharedObject, 32); // 1
        writer.Write((ulong)hints.FirstSharedOffset, 32); // 2
        writer.Write((ulong)hints.FirstPageSharedCount, 32); // 3
        writer.Write((ulong)hints.SharedLengths.Count, 32); // 4
        writer.Write(0, 16); // 5: every group holds one object
        writer.Write((ulong)minLength, 32); // 6
        writer.Write((ulong)bitsLength, 16); // 7
        foreach (long length in hints.SharedLengths)
        {
            writer.Write((ulong)(length - minLength), bitsLength);
        }

        writer.Align();
        foreach (long _ in hints.SharedLengths)
        {
            writer.Write(0, 1); // item 2: no signature
        }

        writer.Align();
    }

    /// <summary>The number of bits that hold <paramref name="value"/>: 0 for 0.</summary>
    private static int BitsFor(long value) => value <= 0 ? 0 : 64 - BitOperations.LeadingZeroCount((ulong)value);

    /// <summary>Writes values of any width up to 64 bits, most significant bit first.</summary>
    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private int _current;
        private int _bits;

        /// <summary>Gets the number of whole bytes written; call <see cref="Align"/> first for a table position.</summary>
        public int Length => _bytes.Count;

        public void Write(ulong value, int bits)
        {
            for (int bit = bits - 1; bit >= 0; bit--)
            {
                _current = (_current << 1) | (int)((value >> bit) & 1);
                if (++_bits == 8)
                {
                    _bytes.Add((byte)_current);
                    _current = 0;
                    _bits = 0;
                }
            }
        }

        /// <summary>Pads the last byte with zero bits.</summary>
        public void Align()
        {
            if (_bits > 0)
            {
                Write(0, 8 - _bits);
            }
        }

        public byte[] ToArray()
        {
            Align();
            return [.. _bytes];
        }
    }
}
