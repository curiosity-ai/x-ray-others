using XRay.Pdf.Parsing;

namespace XRay.Pdf.Tests.Document;

/// <summary>
/// The optional hint tables (ISO 32000-2 Annex F, F.4.4 to F.4.7, Table F.2) and items 5 to 7 of the page offset hint table (F.4.2)
/// decoded from hand-made bit streams. They come from untrusted files: every count is bounded, and a table that does
/// not hold is dropped with a reason while the other tables stay.
/// </summary>
public sealed class OptionalHintTableTests
{
    private static readonly HintTableLayout Layout = new(HeaderOffset: 0, HintOffset: 5000, HintLength: 0, FirstPageObjectNumber: 7, PageCount: 3, FileLength: 10_000);

    [Fact]
    public void Every_optional_table_is_read_where_the_hint_stream_dictionary_places_it()
    {
        var data = new Bits();
        PageAndSharedTables(data);
        long thumbnails = data.Position;
        Thumbnails(data, count: 2, skipped: [0, 1]);
        long outline = data.Position;
        Generic(data, 20, 300, 2, 40);
        long form = data.Position;
        Extended(data, 30, 400, 1, 10, [0, 0]);
        long files = data.Position;
        EmbeddedFiles(data, [0]);

        var warnings = new List<string>();
        var positions = new HintTablePositions(SharedPosition, Thumbnails: thumbnails, Outline: outline, InteractiveForm: form, EmbeddedFiles: files);
        PdfLinearizationHints? hints = HintTableReader.Parse(data.ToArray(), positions, Layout, out string? error, warnings);

        Assert.Null(error);
        Assert.Empty(warnings);
        Assert.NotNull(hints);

        // Items 5 to 7 (Table F.4) and 13 (Table F.3).
        Assert.Equal(4, hints.SharedObjectPositionDenominator);
        Assert.Equal([3, 4, 5], hints.Pages.Select(page => page.ContentOffset));
        Assert.Equal([30, 31, 32], hints.Pages.Select(page => page.ContentLength));
        Assert.Equal([1], hints.Pages[1].SharedObjectPositions);

        PdfThumbnailHints thumbnailTable = hints.Thumbnails!;
        Assert.Equal([(0, 10, 1, 200L, 20L), (2, 11, 1, 220L, 21L)], thumbnailTable.Thumbnails.Select(item => (item.PageIndex, item.FirstObjectNumber, item.ObjectCount, item.Offset, item.Length)));
        Assert.Equal((12, 1, 240L, 10L), (thumbnailTable.SharedObjects!.FirstObjectNumber, thumbnailTable.SharedObjects.ObjectCount, thumbnailTable.SharedObjects.Offset, thumbnailTable.SharedObjects.Length));

        Assert.Equal((20, 2, 300L, 40L), (hints.Outline!.FirstObjectNumber, hints.Outline.ObjectCount, hints.Outline.Offset, hints.Outline.Length));
        Assert.Equal((30, 1, 400L, 10L), (hints.InteractiveForm!.FirstObjectNumber, hints.InteractiveForm.ObjectCount, hints.InteractiveForm.Offset, hints.InteractiveForm.Length));
        Assert.Equal([0, 0], hints.InteractiveForm.SharedObjects);

        Assert.Equal(
            [(40, 40, 1, 500L, 10L, 1), (41, 41, 1, 510L, 12L, 0)],
            hints.EmbeddedFiles!.Select(item => (item.StreamObjectNumber, item.FirstObjectNumber, item.ObjectCount, item.Offset, item.Length, item.SharedObjects.Count)));
        Assert.Null(hints.Threads);
        Assert.Null(hints.LogicalStructure);
    }

    [Fact]
    public void A_truncated_optional_table_is_dropped_with_a_reason_and_the_others_stay()
    {
        var data = new Bits();
        PageAndSharedTables(data);
        long outline = data.Position;
        Generic(data, 20, 300, 2, 40);
        long thumbnails = data.Position;
        data.Write(10, 32); // a thumbnail table cut short after item 1

        var warnings = new List<string>();
        PdfLinearizationHints? hints = HintTableReader.Parse(
            data.ToArray(), new HintTablePositions(SharedPosition, Thumbnails: thumbnails, Outline: outline), Layout, out string? error, warnings);

        Assert.Null(error);
        Assert.Null(hints!.Thumbnails);
        Assert.NotNull(hints.Outline);
        Assert.Equal(3, hints.Pages.Count);
        Assert.Equal("The thumbnail hint table is truncated or malformed; it is ignored.", Assert.Single(warnings));
    }

    [Theory]
    [InlineData(0L, 300L, 2L, 40L)] // object 0
    [InlineData(20L, 300L, 0L, 40L)] // no object
    [InlineData(20L, 300L, 41L, 40L)] // more objects than bytes
    [InlineData(20L, 9990L, 2L, 40L)] // past the end of the file
    [InlineData(0x7FFFFFFFL, 300L, 2L, 40L)] // object numbers past the largest
    public void A_generic_table_that_cannot_describe_the_file_is_dropped(long first, long location, long count, long length)
    {
        var data = new Bits();
        PageAndSharedTables(data);
        long outline = data.Position;
        Generic(data, first, location, count, length);

        var warnings = new List<string>();
        PdfLinearizationHints? hints = HintTableReader.Parse(data.ToArray(), new HintTablePositions(SharedPosition, Outline: outline), Layout, out string? error, warnings);

        Assert.Null(error);
        Assert.Null(hints!.Outline);
        Assert.Equal("The outline hint table is truncated or malformed; it is ignored.", Assert.Single(warnings));
    }

    [Fact]
    public void Counts_beyond_the_data_or_the_pages_drop_their_table_without_allocating_for_them()
    {
        var data = new Bits();
        PageAndSharedTables(data);
        long thumbnails = data.Position;
        Thumbnails(data, count: 0x7FFFFFFF, skipped: []);
        long form = data.Position;
        data.Write(30, 32);
        data.Write(400, 32);
        data.Write(1, 32);
        data.Write(10, 32);
        data.Write(0xFFFFFFFF, 32); // 4 billion shared object references
        data.Write(32, 16);
        long files = data.Position;
        data.Write(40, 32);
        data.Write(500, 32);
        data.Write(0x00FFFFFF, 32); // 16 million groups in a few bytes
        data.Write(8, 16);
        data.Write(8, 16);
        data.Write(8, 16);
        data.Write(8, 16);

        long before = GC.GetAllocatedBytesForCurrentThread();
        var warnings = new List<string>();
        PdfLinearizationHints? hints = HintTableReader.Parse(
            data.ToArray(), new HintTablePositions(SharedPosition, Thumbnails: thumbnails, InteractiveForm: form, EmbeddedFiles: files), Layout, out string? error, warnings);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Null(error);
        Assert.True(allocated < 1 << 20, $"Decoding allocated {allocated:N0} bytes.");
        Assert.Null(hints!.Thumbnails);
        Assert.Null(hints.InteractiveForm);
        Assert.Null(hints.EmbeddedFiles);
        Assert.Equal(3, warnings.Count);
    }

    [Fact]
    public void A_shared_object_identifier_past_the_shared_object_table_drops_the_table_that_names_it()
    {
        var data = new Bits();
        PageAndSharedTables(data);
        long form = data.Position;
        Extended(data, 30, 400, 1, 10, [1]); // the shared object table has one group, 0

        var warnings = new List<string>();
        PdfLinearizationHints? hints = HintTableReader.Parse(data.ToArray(), new HintTablePositions(SharedPosition, InteractiveForm: form), Layout, out string? error, warnings);

        Assert.Null(error);
        Assert.Null(hints!.InteractiveForm);
        Assert.Equal("The interactive form hint table is truncated or malformed; it is ignored.", Assert.Single(warnings));
    }

    [Fact]
    public void A_position_outside_the_hint_stream_drops_its_table()
    {
        var data = new Bits();
        PageAndSharedTables(data);
        byte[] bytes = data.ToArray();

        var warnings = new List<string>();
        PdfLinearizationHints? hints = HintTableReader.Parse(bytes, new HintTablePositions(SharedPosition, NamedDestinations: bytes.Length, PageLabels: -1), Layout, out string? error, warnings);

        Assert.Null(error);
        Assert.Null(hints!.NamedDestinations);
        Assert.Null(hints.PageLabels);
        Assert.Equal(2, warnings.Count);
        Assert.All(warnings, warning => Assert.Contains("does not give a position in the hint stream", warning, StringComparison.Ordinal));
    }

    [Fact]
    public void A_page_offset_table_cut_short_before_item_5_keeps_its_pages_and_drops_items_5_to_7()
    {
        var data = new Bits();
        PageTable(data, withContentItems: false);
        long shared = data.Position;
        SharedTable(data);

        var warnings = new List<string>();
        PdfLinearizationHints? hints = HintTableReader.Parse(data.ToArray(), new HintTablePositions(shared), Layout, out string? error, warnings);

        Assert.Null(error);
        Assert.Equal(3, hints!.Pages.Count);
        Assert.All(hints.Pages, page => Assert.Equal((0L, 0L, 0), (page.ContentOffset, page.ContentLength, page.SharedObjectPositions.Count)));
        Assert.Contains("Items 5 to 7 of the page offset hint table", Assert.Single(warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void A_page_that_names_a_shared_group_the_shared_object_table_lacks_makes_the_tables_invalid()
    {
        var data = new Bits();
        PageTable(data, withContentItems: true, identifier: 1);
        long shared = data.Position;
        SharedTable(data);

        Assert.Null(HintTableReader.Parse(data.ToArray(), new HintTablePositions(shared), Layout, out string? error, warnings: null));
        Assert.Equal("The page offset hint table names a shared object group the shared object hint table does not have.", error);
    }

    /// <summary>Where <see cref="PageAndSharedTables"/> puts the shared object table.</summary>
    private static long SharedPosition
    {
        get
        {
            var data = new Bits();
            PageTable(data, withContentItems: true);
            return data.Position;
        }
    }

    private static void PageAndSharedTables(Bits data)
    {
        PageTable(data, withContentItems: true);
        SharedTable(data);
    }

    /// <summary>
    /// Three pages of one object and 50 bytes each, the first at 0; page 1 references shared group <paramref name="identifier"/>
    /// with numerator 1 (Tables F.3 and F.4); content offsets 3, 4, 5 and lengths 30, 31, 32.
    /// </summary>
    private static void PageTable(Bits data, bool withContentItems, int identifier = 0)
    {
        data.Write(1, 32); // 1: least objects
        data.Write(0, 32); // 2: first page location
        data.Write(0, 16); // 3
        data.Write(50, 32); // 4: least length
        data.Write(0, 16); // 5
        // Without items 5 to 7, their widths are 32 bits, so the 25 bytes of shared object table after the page table cannot hold them.
        ulong width = withContentItems ? 2UL : 32UL;
        data.Write(3, 32); // 6: least content offset
        data.Write(width, 16); // 7
        data.Write(30, 32); // 8: least content length
        data.Write(width, 16); // 9
        data.Write(1, 16); // 10: shared reference count width
        data.Write(1, 16); // 11: identifier width
        data.Write(width, 16); // 12: numerator width
        data.Write(4, 16); // 13: denominator

        // Items 1 and 2 are 0 bits wide; item 3: page 1 has one shared reference.
        data.Write(0, 1);
        data.Write(1, 1);
        data.Write(0, 1);
        data.Align();
        data.Write((ulong)identifier, 1); // item 4
        data.Align();
        if (!withContentItems)
        {
            return;
        }

        data.Write(1, 2); // item 5
        data.Align();
        foreach (ulong offset in (ulong[])[0, 1, 2])
        {
            data.Write(offset, 2); // item 6
        }

        data.Align();
        foreach (ulong length in (ulong[])[0, 1, 2])
        {
            data.Write(length, 2); // item 7
        }

        data.Align();
    }

    /// <summary>One group: the first page's one object (Tables F.5 and F.6).</summary>
    private static void SharedTable(Bits data)
    {
        data.Write(0, 32); // 1
        data.Write(0, 32); // 2
        data.Write(1, 32); // 3
        data.Write(1, 32); // 4
        data.Write(0, 16); // 5
        data.Write(50, 32); // 6
        data.Write(0, 16); // 7
        data.Write(0, 1); // item 2: no signature
        data.Align();
    }

    /// <summary>Thumbnails of one object each, 20 and 21 bytes, from object 10 at 200; shared objects: object 12, 10 bytes at 240.</summary>
    private static void Thumbnails(Bits data, long count, long[] skipped)
    {
        data.Write(10, 32); // 1
        data.Write(200, 32); // 2
        data.Write((ulong)count, 32); // 3
        data.Write(1, 16); // 4: skipped pages width
        data.Write(20, 32); // 5: least length
        data.Write(1, 16); // 6
        data.Write(1, 32); // 7: least objects
        data.Write(0, 16); // 8
        data.Write(12, 32); // 9
        data.Write(240, 32); // 10
        data.Write(1, 32); // 11
        data.Write(10, 32); // 12
        foreach (long value in skipped)
        {
            data.Write((ulong)value, 1);
        }

        data.Align();
        for (int index = 0; index < skipped.Length; index++)
        {
            data.Write((ulong)index, 1); // item 3: 20, 21
        }

        data.Align();
    }

    private static void Generic(Bits data, long first, long location, long count, long length)
    {
        data.Write((ulong)first, 32);
        data.Write((ulong)location, 32);
        data.Write((ulong)count, 32);
        data.Write((ulong)length, 32);
    }

    private static void Extended(Bits data, long first, long location, long count, long length, int[] identifiers)
    {
        Generic(data, first, location, count, length);
        data.Write((ulong)identifiers.Length, 32);
        data.Write(1, 16);
        foreach (int identifier in identifiers)
        {
            data.Write((ulong)identifier, 1);
        }

        data.Align();
    }

    /// <summary>Two groups: streams 40 and 41, one object each, 10 and 12 bytes from 500; the first references the given groups.</summary>
    private static void EmbeddedFiles(Bits data, int[] identifiers)
    {
        data.Write(40, 32); // 1
        data.Write(500, 32); // 2
        data.Write(2, 32); // 3
        data.Write(8, 16); // 4
        data.Write(2, 16); // 5
        data.Write(8, 16); // 6
        data.Write(1, 16); // 7
        data.Write(40, 8);
        data.Write(41, 8);
        data.Align();
        data.Write(1, 2);
        data.Write(1, 2);
        data.Align();
        data.Write(10, 8);
        data.Write(12, 8);
        data.Align();
        data.Write((ulong)identifiers.Length, 1);
        data.Write(0, 1);
        data.Align();
        foreach (int identifier in identifiers)
        {
            data.Write((ulong)identifier, 1); // the page offset table's identifier width, 1
        }

        data.Align();
    }

    /// <summary>Writes fields most significant bit first (F.4.1).</summary>
    private sealed class Bits
    {
        private readonly List<byte> _bytes = [];
        private int _current;
        private int _count;

        /// <summary>Gets the position of the next table, once aligned.</summary>
        public long Position
        {
            get
            {
                Align();
                return _bytes.Count;
            }
        }

        public void Write(ulong value, int bits)
        {
            for (int bit = bits - 1; bit >= 0; bit--)
            {
                _current = (_current << 1) | (int)((value >> bit) & 1);
                if (++_count == 8)
                {
                    _bytes.Add((byte)_current);
                    _current = 0;
                    _count = 0;
                }
            }
        }

        public void Align()
        {
            if (_count > 0)
            {
                Write(0, 8 - _count);
            }
        }

        public byte[] ToArray()
        {
            Align();
            return [.. _bytes];
        }
    }
}
