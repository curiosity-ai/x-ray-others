using System.Buffers.Binary;
using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts;
using XRay.Pdf.Fonts.TrueType;
using XRay.Pdf.Fonts.WebFonts;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Fonts;

/// <summary>
/// WOFF 1.0 and WOFF2 decoding to sfnt: the corpus web fonts against the fonts they were made from, the WOFF2 integer
/// encodings, the glyf, loca and hmtx transforms, collections, and every repair and limit on malformed or hostile files. WOFF File
/// Format 1.0 and WOFF File Format 2.0.
/// </summary>
public sealed class WebFontTests
{
    private static readonly byte[] CompositeTtf = Corpus.Bytes("web-font-composite.ttf");
    private static readonly byte[] MinimalTtf = Corpus.Bytes("web-font-minimal.ttf");

    [Fact]
    public void A_WOFF_file_decodes_to_its_source_font_byte_for_byte()
    {
        var context = new FontProgramContext();

        byte[]? sfnt = WebFont.Decode(Corpus.Bytes("web-font-composite.woff"), context);

        Assert.Empty(context.Diagnostics);
        Assert.Equal(CompositeTtf, sfnt);
    }

    [Fact]
    public void A_WOFF2_file_with_the_glyf_transform_decodes_to_its_source_font_byte_for_byte()
    {
        var context = new FontProgramContext();

        byte[]? sfnt = WebFont.Decode(Corpus.Bytes("web-font-composite.woff2"), context);

        Assert.Empty(context.Diagnostics);
        Assert.NotNull(sfnt);
        Assert.Equal(Tags(CompositeTtf), Tags(sfnt));
        foreach ((string tag, byte[] data) in WebFontBuilder.Tables(CompositeTtf))
        {
            Assert.True(data.AsSpan().SequenceEqual(Table(sfnt, tag)), $"Table {tag} differs from the source font's.");
        }

        Assert.Equal(CompositeTtf, sfnt);
    }

    [Fact]
    public void A_WOFF2_file_with_the_glyf_and_hmtx_transforms_rebuilds_the_source_font_s_tables_outlines_and_metrics()
    {
        var context = new FontProgramContext();

        byte[]? sfnt = WebFont.Decode(Corpus.Bytes("web-font-minimal.woff2"), context);

        Assert.Empty(context.Diagnostics);
        Assert.NotNull(sfnt);
        Assert.Equal(Tags(MinimalTtf), Tags(sfnt));
        foreach ((string tag, byte[] data) in WebFontBuilder.Tables(MinimalTtf))
        {
            if (tag is not ("glyf" or "loca" or "head"))
            {
                Assert.True(data.AsSpan().SequenceEqual(Table(sfnt, tag)), $"Table {tag} differs from the source font's.");
            }
        }

        Assert.True(Table(MinimalTtf, "head")[12..].SequenceEqual(Table(sfnt, "head")[12..]));
        AssertSameGlyphs(MinimalTtf, sfnt);
        Assert.Equal(0xB1B0AFBAu, SfntWriter.Checksum(sfnt));
    }

    [Fact]
    public void A_WOFF2_file_with_null_transforms_compressed_with_Brotli_decodes_to_its_source_font_byte_for_byte()
    {
        var context = new FontProgramContext();

        byte[]? sfnt = WebFont.Decode(WebFontBuilder.Woff2(CompositeTtf), context);

        Assert.Empty(context.Diagnostics);
        Assert.Equal(CompositeTtf, sfnt);
    }

    [Theory]
    [InlineData("web-font-composite.woff", WebFontFormat.Woff)]
    [InlineData("web-font-composite.woff2", WebFontFormat.Woff2)]
    [InlineData("web-font-composite.ttf", null)]
    public void Detect_reads_the_signature(string file, WebFontFormat? expected) => Assert.Equal(expected, WebFont.Detect(Corpus.Bytes(file)));

    [Fact]
    public void Data_that_is_not_a_web_font_decodes_to_nothing_with_a_diagnostic()
    {
        var context = new FontProgramContext();

        Assert.Null(WebFont.Decode(CompositeTtf, context));
        Assert.Null(WebFont.Decode("wOF2"u8, context));

        Assert.Equal(WebFontDiagnostics.WebFontInvalid, Assert.Single(context.Diagnostics).Kind);
    }

    [Fact]
    public void A_decoded_web_font_is_read_by_the_TrueType_parser()
    {
        FontProgram? program = new TrueTypeFontProgramParser().Parse(WebFont.Decode(Corpus.Bytes("web-font-composite.woff2"))!, new FontProgramContext());

        Assert.NotNull(program);
        Assert.Equal(16, program.GlyphCount);
        Assert.Equal("BroadsideComposite", program.PostScriptName);
    }

    [Fact]
    public void A_decoded_web_font_embeds_and_shows_text()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCanvasFont font = document.EmbedFont(WebFont.Decode(Corpus.Bytes("web-font-minimal.woff2"))!);

        Assert.True(font.CanEncode("HI"));
        Assert.Equal(12, font.MeasureWidth("HI", 10), 6);
    }

    [Fact]
    public void A_WOFF2_collection_decodes_to_a_TrueType_collection_whose_fonts_share_their_common_tables()
    {
        byte[] first = new TrueTypeBuilder { Glyphs = { Array.Empty<byte>(), TrueTypeBuilder.Rectangle(0, 0, 100, 100) }, Name = "First" }.Build();
        byte[] second = new TrueTypeBuilder { Glyphs = { Array.Empty<byte>(), TrueTypeBuilder.Rectangle(0, 0, 200, 50) }, Name = "Second" }.Build();
        var tables = new List<Woff2Table>();
        var indexes = new List<int>[] { [], [] };
        foreach ((byte[] font, int f) in new[] { (first, 0), (second, 1) })
        {
            foreach ((string tag, byte[] data) in WebFontBuilder.Tables(font))
            {
                int shared = tables.FindIndex(t => t.Tag == tag && t.Data.AsSpan().SequenceEqual(data));
                if (shared < 0)
                {
                    tables.Add(new Woff2Table(tag, data, tag is "glyf" or "loca" ? 3 : 0));
                    shared = tables.Count - 1;
                }

                indexes[f].Add(shared);
            }
        }

        Assert.True(tables.Count < 2 * WebFontBuilder.Tables(first).Count);
        var context = new FontProgramContext();

        byte[]? ttc = WebFont.Decode(WebFontBuilder.Woff2(0x74746366, tables, [(0x00010000, [.. indexes[0]]), (0x00010000, [.. indexes[1]])]), context);

        Assert.Empty(context.Diagnostics);
        Assert.NotNull(ttc);
        Assert.Equal("ttcf"u8.ToArray(), ttc[..4]);
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(ttc.AsSpan(8)));
        var parser = new TrueTypeFontProgramParser();
        FontProgram? one = parser.Parse(ttc, new FontProgramContext { FaceIndex = 0 });
        FontProgram? two = parser.Parse(ttc, new FontProgramContext { FaceIndex = 1 });
        Assert.Equal("First", one?.PostScriptName);
        Assert.Equal("Second", two?.PostScriptName);
        Assert.Equal("M 0,0 L 0,100 L 100,100 L 100,0 Z", OutlineText.Of(one!, 1));
        Assert.Equal("M 0,0 L 0,50 L 200,50 L 200,0 Z", OutlineText.Of(two!, 1));
        int sharedOffset = Offset(ttc, BinaryPrimitives.ReadInt32BigEndian(ttc.AsSpan(12)), "maxp");
        Assert.Equal(sharedOffset, Offset(ttc, BinaryPrimitives.ReadInt32BigEndian(ttc.AsSpan(16)), "maxp"));
    }

    [Fact]
    public void A_collection_index_past_the_table_directory_is_ignored_with_a_diagnostic()
    {
        List<Woff2Table> tables = [.. WebFontBuilder.Tables(MinimalTtf).Select(static t => new Woff2Table(t.Tag, t.Data, t.Tag is "glyf" or "loca" ? 3 : 0))];
        var context = new FontProgramContext();

        byte[]? ttc = WebFont.Decode(WebFontBuilder.Woff2(0x74746366, tables, [(0x00010000, [.. Enumerable.Range(0, tables.Count), 200])]), context);

        Assert.NotNull(ttc);
        Assert.Equal(WebFontDiagnostics.WebFontDirectoryInvalid, Assert.Single(context.Diagnostics).Kind);
        Assert.Equal(MinimalTtf, ttc);
    }

    [Theory]
    [InlineData("3F", 63u)]
    [InlineData("FF7F", 0x3FFFu)]
    [InlineData("8FFFFFFF7F", 0xFFFFFFFFu)]
    public void UIntBase128_reads_seven_bits_per_byte(string hex, uint expected)
    {
        var reader = new Woff2Reader(Convert.FromHexString(hex));

        Assert.True(reader.TryReadUIntBase128(out uint value));
        Assert.Equal(expected, value);
        Assert.Equal(0, reader.Remaining);
    }

    [Theory]
    [InlineData("8001")]
    [InlineData("9080808000")]
    [InlineData("818181818101")]
    [InlineData("81")]
    public void UIntBase128_rejects_a_leading_zero_an_overflow_a_sixth_byte_and_a_cut(string hex)
    {
        var reader = new Woff2Reader(Convert.FromHexString(hex));

        Assert.False(reader.TryReadUIntBase128(out _));
        Assert.Equal(0, reader.Position);
    }

    [Theory]
    [InlineData("FC", 252)]
    [InlineData("FFFD", 506)]
    [InlineData("FE00", 506)]
    [InlineData("FD01FA", 506)]
    [InlineData("FDFFFF", 65535)]
    public void A_255UInt16_reads_each_of_its_forms(string hex, int expected)
    {
        var reader = new Woff2Reader(Convert.FromHexString(hex));

        Assert.True(reader.TryRead255UInt16(out ushort value));
        Assert.Equal(expected, value);
    }

    [Fact]
    public void Every_triplet_row_decodes_the_coordinate_step_it_encodes()
    {
        (int Dx, int Dy, bool On)[] steps =
        [
            (0, 0, true), (0, 5, true), (0, -300, false), (0, 1279, true), (7, 0, true), (-1000, 0, false),
            (1, 1, true), (-64, 64, true), (17, -33, false), (65, 1, true), (-768, 768, true), (300, -2, false),
            (769, 4, true), (-4095, 4095, true), (2000, -100, false), (4096, 0, true), (-30000, -30000, true), (5, 20000, false),
        ];
        var flags = new List<byte>();
        var glyphs = new List<byte>();
        foreach ((int dx, int dy, bool on) in steps)
        {
            (byte flag, byte[] data) = Triplet(dx, dy, on);
            flags.Add(flag);
            glyphs.AddRange(data);
        }

        glyphs.Add(0);
        byte[] glyf = WebFontBuilder.TransformedGlyf(1, 1, [0, 1], WebFontBuilder.UInt255((ushort)steps.Length), [.. flags], [.. glyphs], [], new byte[4], []);
        var context = new FontProgramContext();

        Woff2GlyfTransform.Result? result = Woff2GlyfTransform.Reconstruct(glyf, 1, context, out _);

        Assert.Empty(context.Diagnostics);
        Assert.NotNull(result);
        Assert.Equal(steps, ReadSimpleGlyph(result.Glyf));
    }

    [Fact]
    public void A_transformed_glyph_whose_stream_ends_early_is_left_empty_and_the_rest_rebuilt()
    {
        byte[] glyf = WebFontBuilder.TransformedGlyf(3, 0, [0, 1, 0, 1, 0, 1], [4, 4, 4], [1, 1, 1, 1, 1, 1, 1, 1], [10, 11, 10, 11, 0, 10, 11, 10, 11, 0], [], new byte[4], []);
        var context = new FontProgramContext();

        Woff2GlyfTransform.Result? result = Woff2GlyfTransform.Reconstruct(glyf, 0, context, out _);

        Assert.NotNull(result);
        Assert.Equal(WebFontDiagnostics.WebFontTransformInvalid, Assert.Single(context.Diagnostics).Kind);
        Assert.Equal([0, 20, 40, 40], LocaOffsets(result.Loca, longOffsets: false));
    }

    [Fact]
    public void A_composite_glyph_without_a_bounding_box_is_left_empty()
    {
        byte[] component = [0x00, 0x02, 0x00, 0x00, 0x00, 0x00];
        byte[] glyf = WebFontBuilder.TransformedGlyf(1, 0, [0xFF, 0xFF], [], [], [], component, new byte[4], []);
        var context = new FontProgramContext();

        Woff2GlyfTransform.Result? result = Woff2GlyfTransform.Reconstruct(glyf, 0, context, out _);

        Assert.Empty(result!.Glyf);
        Assert.Contains("without an explicit bounding box", Assert.Single(context.Diagnostics).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_glyph_with_more_points_than_the_limit_is_left_empty()
    {
        byte[] glyf = WebFontBuilder.TransformedGlyf(1, 0, [0, 1], WebFontBuilder.UInt255(1000), new byte[1000], new byte[1001], [], new byte[4], []);
        var context = new FontProgramContext { MaxGlyphPoints = 100 };

        Woff2GlyfTransform.Result? result = Woff2GlyfTransform.Reconstruct(glyf, 0, context, out _);

        Assert.Empty(result!.Glyf);
        Assert.Equal(WebFontDiagnostics.WebFontTransformInvalid, Assert.Single(context.Diagnostics).Kind);
    }

    [Fact]
    public void A_transformed_hmtx_with_stored_side_bearings_keeps_them_and_takes_the_rest_from_xMin()
    {
        byte[] sfnt = new TrueTypeBuilder
        {
            Glyphs = { Array.Empty<byte>(), TrueTypeBuilder.Rectangle(30, 0, 100, 100), TrueTypeBuilder.Rectangle(40, 0, 100, 100) },
            Metrics = [(500, 0), (600, 7), (600, 40)],
            HorizontalMetricCount = 2,
        }.Build();
        byte[] hmtx = [0x02, 0x01, 0xF4, 0x02, 0x58, 0x00, 0x00, 0x00, 0x07];
        List<Woff2Table> tables = [.. WebFontBuilder.Tables(sfnt).Select(t => t.Tag switch
        {
            "glyf" or "loca" => new Woff2Table(t.Tag, t.Data, 3),
            "hmtx" => new Woff2Table(t.Tag, hmtx, 1, t.Data),
            _ => new Woff2Table(t.Tag, t.Data),
        })];
        var context = new FontProgramContext();

        byte[]? decoded = WebFont.Decode(WebFontBuilder.Woff2(0x00010000, tables), context);

        Assert.Empty(context.Diagnostics);
        Assert.Equal(Table(sfnt, "hmtx").ToArray(), Table(decoded!, "hmtx").ToArray());
    }

    [Fact]
    public void WOFF_header_deviations_are_repaired_with_diagnostics_and_throw_in_strict_mode()
    {
        byte[] woff = WebFontBuilder.Woff(MinimalTtf);
        BinaryPrimitives.WriteUInt16BigEndian(woff.AsSpan(14), 7);
        BinaryPrimitives.WriteUInt32BigEndian(woff.AsSpan(16), 12);
        byte[] longer = [.. woff, 0, 0, 0, 0];
        var context = new FontProgramContext();

        byte[]? sfnt = WebFont.Decode(longer, context);

        Assert.Equal(MinimalTtf, sfnt);
        Assert.Equal([WebFontDiagnostics.WebFontHeaderInvalid], context.Diagnostics.Select(static d => d.Kind));
        Assert.Throws<DiagnosticException>(() => WebFont.Decode(longer, new FontProgramContext { ReadingMode = PdfReadingMode.Strict }));
    }

    [Fact]
    public void WOFF_entries_outside_the_file_or_compressed_to_more_than_their_length_are_left_out()
    {
        List<WoffTable> tables = [.. WebFontBuilder.Tables(MinimalTtf).Select(static t => new WoffTable(t.Tag, t.Data))];
        int post = tables.FindIndex(static t => t.Tag == "post");
        tables[post] = tables[post] with { Stored = [.. tables[post].Data, 1, 2, 3] };
        byte[] woff = WebFontBuilder.Woff(0x00010000, tables, edit: file => BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(44 + 4), 0xFFFFFF00));
        var context = new FontProgramContext();

        byte[]? sfnt = WebFont.Decode(woff, context);

        Assert.NotNull(sfnt);
        Assert.DoesNotContain("OS/2", Tags(sfnt));
        Assert.DoesNotContain("post", Tags(sfnt));
        Assert.Contains(context.Diagnostics, static d => d.Kind == WebFontDiagnostics.WebFontDirectoryInvalid);
        Assert.NotNull(new TrueTypeFontProgramParser().Parse(sfnt, new FontProgramContext()));
    }

    [Fact]
    public void A_damaged_zlib_table_is_left_out()
    {
        List<WoffTable> tables = [.. WebFontBuilder.Tables(MinimalTtf).Select(static t => new WoffTable(t.Tag, t.Data))];
        int name = tables.FindIndex(static t => t.Tag == "name");
        byte[] packed = WebFontBuilder.Compress(tables[name].Data);
        packed[packed.Length / 2] ^= 0xFF;
        tables[name] = tables[name] with { Stored = packed };
        var context = new FontProgramContext();

        byte[]? sfnt = WebFont.Decode(WebFontBuilder.Woff(0x00010000, tables), context);

        Assert.DoesNotContain("name", Tags(sfnt!));
        Assert.Equal(WebFontDiagnostics.WebFontTableInvalid, Assert.Single(context.Diagnostics).Kind);
    }

    [Fact]
    public void A_zlib_table_that_needs_a_preset_dictionary_is_left_out()
    {
        List<WoffTable> tables = [.. WebFontBuilder.Tables(MinimalTtf).Select(static t => new WoffTable(t.Tag, t.Data))];
        int name = tables.FindIndex(static t => t.Tag == "name");
        byte[] packed = WebFontBuilder.Compress(tables[name].Data);
        packed[1] = 0xBB;
        tables[name] = tables[name] with { Stored = [packed[0], packed[1], 0, 0, 0, 1, .. packed[2..]] };
        var context = new FontProgramContext();

        byte[]? sfnt = WebFont.Decode(WebFontBuilder.Woff(0x00010000, tables), context);

        Assert.DoesNotContain("name", Tags(sfnt!));
        Assert.Equal(WebFontDiagnostics.WebFontTableInvalid, Assert.Single(context.Diagnostics).Kind);
    }

    [Fact]
    public void A_WOFF_table_declaring_more_than_its_zlib_data_can_hold_is_not_inflated()
    {
        List<WoffTable> tables = [new("glyf", new byte[100_000]), new("head", Table(MinimalTtf, "head").ToArray())];
        tables[0] = tables[0] with { OrigLength = 60_000_000 };
        var context = new FontProgramContext();
        long before = GC.GetAllocatedBytesForCurrentThread();

        byte[]? sfnt = WebFont.Decode(WebFontBuilder.Woff(0x00010000, tables), context);

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 4_000_000);
        Assert.Equal(["head"], Tags(sfnt!));
        Assert.Contains(context.Diagnostics, static d => d.Kind == WebFontDiagnostics.WebFontTableInvalid);
    }

    [Fact]
    public void A_web_font_declaring_more_than_the_limit_is_not_decoded()
    {
        var context = new FontProgramContext { MaxDecodedWebFontLength = 1000 };

        Assert.Null(WebFont.Decode(Corpus.Bytes("web-font-composite.woff"), context));
        Assert.Null(WebFont.Decode(Corpus.Bytes("web-font-composite.woff2"), context));

        Assert.Equal(WebFontDiagnostics.WebFontTooLarge, Assert.Single(context.Diagnostics).Kind);
    }

    [Fact]
    public void A_short_Brotli_stream_declaring_large_tables_never_allocates_their_declared_length()
    {
        List<Woff2Table> tables = [new("head", Table(MinimalTtf, "head").ToArray()), new("zzzz", new byte[1000], OrigLength: 60_000_000)];
        byte[] woff2 = WebFontBuilder.Woff2(0x00010000, tables);
        var context = new FontProgramContext();
        long before = GC.GetAllocatedBytesForCurrentThread();

        byte[]? sfnt = WebFont.Decode(woff2, context);

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 4_000_000);
        Assert.Equal(["head"], Tags(sfnt!));
        Assert.Contains(context.Diagnostics, static d => d.Kind == WebFontDiagnostics.WebFontTableInvalid);
    }

    [Fact]
    public void A_Brotli_bomb_decompresses_no_further_than_the_lengths_its_directory_declares()
    {
        byte[] bomb = WebFontBuilder.Brotli(new byte[50_000_000]);
        List<Woff2Table> tables = [new("head", Table(MinimalTtf, "head").ToArray()), new("zzzz", new byte[1000])];
        var context = new FontProgramContext();
        long before = GC.GetAllocatedBytesForCurrentThread();

        byte[]? sfnt = WebFont.Decode(WebFontBuilder.Woff2(0x00010000, tables, stream: _ => bomb), context);

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 4_000_000);
        Assert.Equal(["head", "zzzz"], Tags(sfnt!));
        Assert.Contains(context.Diagnostics, static d => d.Kind == WebFontDiagnostics.WebFontTableInvalid);
        tables[1] = tables[1] with { OrigLength = 50_000_000 };
        var limited = new FontProgramContext { MaxDecodedWebFontLength = 1_000_000 };
        Assert.Null(WebFont.Decode(WebFontBuilder.Woff2(0x00010000, tables, stream: _ => bomb), limited));
        Assert.Equal(WebFontDiagnostics.WebFontTooLarge, Assert.Single(limited.Diagnostics).Kind);
    }

    [Fact]
    public void A_Brotli_stream_cut_short_keeps_the_tables_before_the_cut()
    {
        byte[] woff2 = WebFontBuilder.Woff2(MinimalTtf);
        int compressed = BinaryPrimitives.ReadInt32BigEndian(woff2.AsSpan(20));
        byte[] cut = woff2[..^(compressed / 2)];
        var context = new FontProgramContext();

        byte[]? sfnt = WebFont.Decode(cut, context);

        Assert.NotNull(sfnt);
        Assert.Contains("OS/2", Tags(sfnt));
        Assert.True(Tags(sfnt).Count < Tags(MinimalTtf).Count);
        Assert.Contains(context.Diagnostics, static d => d.Kind == WebFontDiagnostics.WebFontTableInvalid);
    }

    [Fact]
    public void A_WOFF2_entry_with_an_unknown_transform_is_left_out()
    {
        List<Woff2Table> tables = [.. WebFontBuilder.Tables(MinimalTtf).Select(static t => new Woff2Table(t.Tag, t.Data, t.Tag switch { "glyf" or "loca" => 3, "post" => 2, _ => 0 }))];
        var context = new FontProgramContext();

        byte[]? sfnt = WebFont.Decode(WebFontBuilder.Woff2(0x00010000, tables), context);

        Assert.DoesNotContain("post", Tags(sfnt!));
        Assert.Equal(WebFontDiagnostics.WebFontDirectoryInvalid, Assert.Single(context.Diagnostics).Kind);
    }

    [Fact]
    public void A_WOFF2_directory_with_an_invalid_UIntBase128_has_no_font()
    {
        byte[] woff2 = WebFontBuilder.Woff2(MinimalTtf);
        woff2[49] = 0x80;
        var context = new FontProgramContext();

        Assert.Null(WebFont.Decode(woff2, context));
        Assert.Equal(WebFontDiagnostics.WebFontInvalid, Assert.Single(context.Diagnostics).Kind);
    }

    [Fact]
    public void Every_truncation_of_the_corpus_web_fonts_decodes_without_throwing()
    {
        foreach (string file in (string[])["web-font-composite.woff", "web-font-composite.woff2", "web-font-minimal.woff2"])
        {
            byte[] data = Corpus.Bytes(file);
            for (int length = 0; length < data.Length; length += 7)
            {
                _ = WebFont.Decode(data.AsSpan(0, length), new FontProgramContext());
            }
        }
    }

    private static void AssertSameGlyphs(byte[] expected, byte[] actual)
    {
        var parser = new TrueTypeFontProgramParser();
        FontProgram source = parser.Parse(expected, new FontProgramContext())!;
        FontProgram decoded = parser.Parse(actual, new FontProgramContext())!;
        Assert.Equal(source.GlyphCount, decoded.GlyphCount);
        for (int glyph = 0; glyph < source.GlyphCount; glyph++)
        {
            Assert.Equal(OutlineText.Of(source, glyph), OutlineText.Of(decoded, glyph));
            Assert.Equal(source.GetMetrics(glyph), decoded.GetMetrics(glyph));
        }
    }

    private static List<string> Tags(byte[] sfnt) => [.. WebFontBuilder.Tables(sfnt).Select(static t => t.Tag)];

    private static ReadOnlySpan<byte> Table(byte[] sfnt, string tag) => WebFontBuilder.Tables(sfnt).Single(t => t.Tag == tag).Data;

    private static int Offset(byte[] ttc, int font, string tag)
    {
        int count = BinaryPrimitives.ReadUInt16BigEndian(ttc.AsSpan(font + 4));
        for (int i = 0; i < count; i++)
        {
            if (Encoding.Latin1.GetString(ttc, font + 12 + (16 * i), 4) == tag)
            {
                return BinaryPrimitives.ReadInt32BigEndian(ttc.AsSpan(font + 12 + (16 * i) + 8));
            }
        }

        return -1;
    }

    private static int[] LocaOffsets(byte[] loca, bool longOffsets) =>
        [.. Enumerable.Range(0, loca.Length / (longOffsets ? 4 : 2)).Select(i => longOffsets ? BinaryPrimitives.ReadInt32BigEndian(loca.AsSpan(4 * i)) : 2 * BinaryPrimitives.ReadUInt16BigEndian(loca.AsSpan(2 * i)))];

    /// <summary>The steps of the one simple glyph of a "glyf" table: flags with REPEAT expanded, then the x and y steps.</summary>
    private static (int Dx, int Dy, bool On)[] ReadSimpleGlyph(byte[] glyf)
    {
        int contours = BinaryPrimitives.ReadInt16BigEndian(glyf);
        int count = BinaryPrimitives.ReadUInt16BigEndian(glyf.AsSpan(10 + (2 * (contours - 1)))) + 1;
        int position = 10 + (2 * contours);
        position += 2 + BinaryPrimitives.ReadUInt16BigEndian(glyf.AsSpan(position));
        var flags = new List<byte>();
        while (flags.Count < count)
        {
            byte flag = glyf[position++];
            int repeat = (flag & 0x08) != 0 ? glyf[position++] : 0;
            flags.AddRange(Enumerable.Repeat(flag, repeat + 1));
        }

        int[] Steps(byte shortBit, byte sameBit)
        {
            var steps = new int[count];
            for (int i = 0; i < count; i++)
            {
                byte f = flags[i];
                if ((f & shortBit) != 0)
                {
                    steps[i] = (f & sameBit) != 0 ? glyf[position] : -glyf[position];
                    position++;
                }
                else if ((f & sameBit) == 0)
                {
                    steps[i] = BinaryPrimitives.ReadInt16BigEndian(glyf.AsSpan(position));
                    position += 2;
                }
            }

            return steps;
        }

        int[] xs = Steps(0x02, 0x10);
        int[] ys = Steps(0x04, 0x20);
        return [.. Enumerable.Range(0, count).Select(i => (xs[i], ys[i], (flags[i] & 1) != 0))];
    }

    /// <summary>The WOFF2 triplet encoding of a step (§5.2), the shortest row, as the reference encoder writes it.</summary>
    private static (byte Flag, byte[] Data) Triplet(int dx, int dy, bool on)
    {
        int flag = on ? 0 : 128;
        int adx = Math.Abs(dx), ady = Math.Abs(dy);
        int xsign = dx < 0 ? 0 : 1, ysign = dy < 0 ? 0 : 1;
        int xysign = xsign + (2 * ysign);
        if (dx == 0 && ady < 1280)
        {
            return ((byte)(flag + ((ady & 0xF00) >> 7) + ysign), [(byte)ady]);
        }

        if (dy == 0 && adx < 1280)
        {
            return ((byte)(flag + 10 + ((adx & 0xF00) >> 7) + xsign), [(byte)adx]);
        }

        if (adx < 65 && ady < 65)
        {
            return ((byte)(flag + 20 + ((adx - 1) & 0x30) + (((ady - 1) & 0x30) >> 2) + xysign), [(byte)((((adx - 1) & 0xF) << 4) | ((ady - 1) & 0xF))]);
        }

        if (adx < 769 && ady < 769)
        {
            return ((byte)(flag + 84 + (12 * (((adx - 1) & 0x300) >> 8)) + (((ady - 1) & 0x300) >> 6) + xysign), [(byte)(adx - 1), (byte)(ady - 1)]);
        }

        if (adx < 4096 && ady < 4096)
        {
            return ((byte)(flag + 120 + xysign), [(byte)(adx >> 4), (byte)(((adx & 0xF) << 4) | (ady >> 8)), (byte)ady]);
        }

        return ((byte)(flag + 124 + xysign), [(byte)(adx >> 8), (byte)adx, (byte)(ady >> 8), (byte)ady]);
    }
}
