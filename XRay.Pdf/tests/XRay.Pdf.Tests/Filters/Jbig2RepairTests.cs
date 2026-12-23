using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.TestSupport;
using static XRay.Pdf.TestSupport.Jbig2Encoder;

namespace XRay.Pdf.Tests.Filters;

/// <summary>
/// JBIG2Decode on streams that break ISO 32000-2 §7.4.7 or ITU-T T.88 the ways real producers do: lenient mode decodes what it can
/// and records each deviation once; strict mode throws on the first; features not decoded (extended templates, colour) decline the image with Information.
/// </summary>
public sealed class Jbig2RepairTests
{
    private static readonly bool[][] Bitmap = CcittEncoder.SampleBitmap(40, 16);

    private static byte[] Info(uint page = 1, uint width = 40, uint height = 16) => Segment(0, 48, page, PageInformation(width, height));

    private static byte[] Region(uint number = 1, uint page = 1, int type = 39, int op = 0, bool mmr = false) =>
        Segment(number, type, page, GenericRegion(Bitmap, 0, 0, op, mmr));

    [Fact]
    public void A_file_header_is_skipped_with_a_diagnostic_in_either_organisation()
    {
        byte[] sequential = [.. FileHeader(sequential: true), .. Info(), .. Region()];
        byte[] info = Info();
        byte[] region = Region();
        byte[] randomAccess = [.. FileHeader(sequential: false), .. info[..^19], .. region[..11], .. Segment(2, 51, 0, []), .. info[^19..], .. region[11..]];

        foreach ((byte[] page, string[] expected) in new[] { (sequential, new[] { "Jbig2FileHeaderPresent" }), (randomAccess, ["Jbig2FileHeaderPresent", "Jbig2EndOfPagePresent"]) })
        {
            using DecodedImage image = Jbig2Testing.DecodeImage(page, 40, 16, out string[] codes);
            Assert.Equal(PackPdf(Bitmap, 40), image.Samples.ToArray());
            Assert.Equal(expected, codes);
        }
    }

    [Fact]
    public void Decoding_stops_at_an_end_of_page_segment()
    {
        byte[] page = [.. Info(), .. Segment(1, 49, 1, []), .. Region(2)];

        using DecodedImage image = Jbig2Testing.DecodeImage(page, 40, 16, out string[] codes);

        Assert.All(image.Samples.ToArray(), value => Assert.Equal(0xFF, value));
        Assert.Equal(["Jbig2EndOfPagePresent"], codes);
    }

    [Fact]
    public void A_page_other_than_1_is_decoded_and_segments_of_further_pages_are_ignored()
    {
        byte[] page = [.. Info(page: 3), .. Region(page: 3), .. Segment(2, 39, 4, GenericRegion(Bitmap, 0, 0, 2, mmr: true))];

        using DecodedImage image = Jbig2Testing.DecodeImage(page, 40, 16, out string[] codes);

        Assert.Equal(PackPdf(Bitmap, 40), image.Samples.ToArray());
        Assert.Equal(["Jbig2PageNumberNotOne", "Jbig2PageNumberNotOne"], codes);
    }

    [Fact]
    public void A_truncated_region_keeps_what_its_data_decodes()
    {
        byte[] whole = [.. Info(), .. Region(mmr: true)];

        using DecodedImage image = Jbig2Testing.DecodeImage(whole[..^20], 40, 16, out string[] codes);

        Assert.Equal(PackPdf(Bitmap, 40)[..20], image.Samples[..20].ToArray());
        Assert.Contains("Jbig2SegmentTruncated", codes);
    }

    [Fact]
    public void A_reserved_segment_type_such_as_the_colour_palette_is_skipped()
    {
        byte[] page = [.. Info(), .. Segment(1, 54, 1, [1, 2, 3]), .. Region(2)];

        using DecodedImage image = Jbig2Testing.DecodeImage(page, 40, 16, out string[] codes);

        Assert.Equal(PackPdf(Bitmap, 40), image.Samples.ToArray());
        Assert.Equal(["Jbig2SegmentTypeReserved"], codes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(16)]
    [InlineData(22)]
    [InlineData(42)]
    public void A_dictionary_or_region_shorter_than_its_data_header_is_skipped_with_a_diagnostic(int type)
    {
        byte[] page = [.. Info(), .. Region(), .. Segment(2, type, type is 0 or 16 ? 0u : 1u, new byte[type is 0 or 16 ? 1 : 18])];

        using DecodedImage image = Jbig2Testing.DecodeImage(page, 40, 16, out string[] codes);

        Assert.Equal(PackPdf(Bitmap, 40), image.Samples.ToArray());
        Assert.Equal(["Jbig2SegmentInvalid"], codes);
    }

    [Fact]
    public void Extended_templates_decline_the_image_with_information()
    {
        byte[] region = GenericRegion(Bitmap, 0, 0, 0, mmr: false);
        region[17] |= 0x10;

        DecodedImage? image = Jbig2Testing.TryDecodeImage([.. Info(), .. Segment(1, 39, 1, region)], 40, 16, out string[] codes);

        Assert.Null(image);
        Assert.Equal(["Jbig2UnsupportedFeature"], codes);
    }

    [Fact]
    public void A_page_size_that_differs_from_the_image_is_reported_and_the_image_size_wins()
    {
        using DecodedImage image = Jbig2Testing.DecodeImage([.. Info(width: 80, height: 8), .. Region()], 40, 16, out string[] codes);

        Assert.Equal((40, 16), (image.Geometry.Width, image.Geometry.Height));
        Assert.Equal(PackPdf(Bitmap, 40), image.Samples.ToArray());
        Assert.Equal(["Jbig2PageSizeMismatch"], codes);
    }

    [Fact]
    public void A_region_operator_the_page_does_not_allow_is_reported_and_applied()
    {
        // The page default is OR without the override bit; the region asks for XOR over a black page (default pixel 1). T.88 §8.2
        // step 5 a) combines with the region's operator, as jbig2dec and PDFium do.
        byte[] page = [.. Segment(0, 48, 1, PageInformation(40, 16, defaultPixel: 1)), .. Region(op: 2)];

        using DecodedImage image = Jbig2Testing.DecodeImage(page, 40, 16, out string[] codes);

        Assert.Equal(PackPdf([.. Bitmap.Select(row => row.Select(black => !black).ToArray())], 40), image.Samples.ToArray());
        Assert.Equal(["Jbig2CombinationOperatorMismatch"], codes);
    }

    [Fact]
    public void An_intermediate_region_nothing_refines_is_dropped_with_a_diagnostic()
    {
        using DecodedImage image = Jbig2Testing.DecodeImage([.. Info(), .. Region(type: 36)], 40, 16, out string[] codes);

        Assert.All(image.Samples.ToArray(), value => Assert.Equal(0xFF, value));
        Assert.Equal(["Jbig2IntermediateRegionUnused"], codes);
    }

    [Fact]
    public void A_region_before_the_page_information_is_drawn_on_a_white_page()
    {
        using DecodedImage image = Jbig2Testing.DecodeImage(Region(), 40, 16, out string[] codes);

        Assert.Equal(PackPdf(Bitmap, 40), image.Samples.ToArray());
        Assert.Equal(["Jbig2PageInformationMissing"], codes);
    }

    [Fact]
    public void A_region_larger_than_the_image_limits_is_not_decoded()
    {
        byte[] region = GenericRegion(Bitmap, 0, 0, 0, mmr: false);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(region, 1_000_000);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(region.AsSpan(4), 1_000_000);

        // Only the region's 16 rows on the page are decoded; 1,000,000 x 16 pixels is still more than this limit allows.
        using DecodedImage? image = Jbig2Testing.TryDecodeImage([.. Info(), .. Segment(1, 39, 1, region)], 40, 16, out string[] codes, maxPixels: 1 << 16);

        Assert.Equal(["Jbig2LimitExceeded"], codes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_immediate_region_taller_than_the_page_decodes_only_the_rows_on_the_page(bool mmr)
    {
        // Fuzz run 49326226119 (color-convert): a 54 x 2,687,020 generic region on a 64 x 56 page took about a second to decode, and
        // the page was decoded twice per conversion. Rows below the page cannot change it (T.88 §6.2.5 decodes rows in order), so
        // decoding stops at the page's last row and the image limits apply to the rows decoded.
        byte[] region = GenericRegion(Bitmap, 0, 0, 0, mmr);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(region.AsSpan(4), 1_000_000);

        DecodedImage? image = Jbig2Testing.TryDecodeImage([.. Info(), .. Segment(1, 39, 1, region)], 40, 16, out string[] codes, maxPixels: 1 << 16);

        using (image)
        {
            Assert.NotNull(image);
            Assert.Equal(PackPdf(Bitmap, 40), image.Samples.ToArray());
            Assert.Empty(codes);
        }
    }

    [Fact]
    public void An_immediate_region_below_or_beside_the_page_is_not_decoded()
    {
        // Its data is not read: a region that cannot reach the page leaves it white, with no diagnostic for its missing data.
        byte[] below = GenericRegion(Bitmap, 0, 16, 0, mmr: true)[..18];
        byte[] beside = GenericRegion(Bitmap, 40, 0, 0, mmr: true)[..18];

        using DecodedImage image = Jbig2Testing.DecodeImage([.. Info(), .. Segment(1, 39, 1, below), .. Segment(2, 39, 1, beside)], 40, 16, out string[] codes);

        Assert.All(image.Samples.ToArray(), value => Assert.Equal(0xFF, value));
        Assert.Empty(codes);
    }

    [Fact]
    public void An_unparseable_segment_header_ends_the_stream()
    {
        byte[] bad = [0, 0, 0, 2, 39, 0xA0, 1, 0, 0, 0, 0];

        using DecodedImage image = Jbig2Testing.DecodeImage([.. Info(), .. Region(), .. bad], 40, 16, out string[] codes);

        Assert.Equal(PackPdf(Bitmap, 40), image.Samples.ToArray());
        Assert.Equal(["Jbig2SegmentHeaderInvalid"], codes);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(11)]
    [InlineData(13)]
    public void A_segment_header_cut_inside_its_page_association_or_length_ends_the_stream(int kept)
    {
        // A fuzzing finding (filter-jbig2): a segment numbered above 65536 (4-byte referred-to numbers), no referred-to segments, a
        // 4-byte page association, cut short a few bytes before the end of its data length.
        byte[] header = [0, 0x10, 0, 0, 0x40 | 39, 0, 0, 0, 0, 1, 0, 0, 0, 30];

        using DecodedImage image = Jbig2Testing.DecodeImage([.. Info(), .. header[..kept]], 40, 16, out string[] codes);

        Assert.Equal(["Jbig2SegmentTruncated"], codes);
    }

    [Fact]
    public void An_AT_pixel_below_the_current_row_reads_0()
    {
        // A fuzzing finding (filter-jbig2): A1 at (0, 100), below the last row of the region, read as 0 like any pixel outside it.
        Jbig2AtPixels at = new((0, 100), (-3, -1), (2, -2), (-2, -2));
        byte[] region = GenericRegion(Bitmap, 0, 0, 0, mmr: false, at: at);

        using DecodedImage image = Jbig2Testing.DecodeImage([.. Info(), .. Segment(1, 39, 1, region)], 40, 16, out string[] codes);

        Assert.Equal(PackPdf(Bitmap, 40), image.Samples.ToArray());
        Assert.Equal(["Jbig2SegmentInvalid"], codes);
    }

    [Fact]
    public void A_JBIG2Globals_entry_that_is_not_a_stream_is_ignored()
    {
        var context = new FilterContext { Parameters = new CosDictionary { [new CosName("JBIG2Globals")] = new CosInteger(7) } };

        using DecodedImage image = new Jbig2DecodeFilter().DecodeImage(Jbig2Samples.AnnexHMmrGeneric, new ImageFilterContext(context) { Geometry = new ImageGeometry(64, 56, 0, 0) })!;

        Assert.Equal(Jbig2Samples.AnnexHGenericPageSha256, Jbig2Testing.Sha256(image.Samples));
        Assert.Equal(["Jbig2GlobalsInvalid"], context.Diagnostics.Select(diagnostic => diagnostic.Code));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_symbol_dictionary_cut_inside_a_height_class_keeps_the_symbols_decoded_so_far(bool huffman)
    {
        bool[][][] symbols = [CcittEncoder.SampleBitmap(5, 6, seed: 1), CcittEncoder.SampleBitmap(7, 6, seed: 2), CcittEncoder.SampleBitmap(4, 9, seed: 3)];
        byte[] dictionary = huffman ? HuffmanSymbolDictionary(symbols, mmr: false, out _) : SymbolDictionary(symbols, 0, out _);
        byte[] page = [.. Info(), .. Segment(1, 0, 1, [], dictionary.AsSpan(0, dictionary.Length * 2 / 3)), .. Region(2)];

        using DecodedImage image = Jbig2Testing.DecodeImage(page, 40, 16, out string[] codes);

        Assert.Equal(PackPdf(Bitmap, 40), image.Samples.ToArray());
        Assert.Contains(codes, code => code is "Jbig2RegionDataTruncated" or "Jbig2RegionDataInvalid" or "Jbig2SymbolCountMismatch");
    }

    [Fact]
    public void A_damaged_code_table_is_reported_and_the_text_region_needing_it_is_not_decoded()
    {
        byte[] symbols = HuffmanSymbolDictionary([CcittEncoder.SampleBitmap(5, 6)], mmr: false, out _);
        byte[] region = TextRegion(40, 16, 0, 0, 0, [CcittEncoder.SampleBitmap(5, 6)], [new(0, 1, 1)], new Jbig2TextOptions { Huffman = true });
        byte[] page = [.. Info(), .. Segment(1, 53, 0, TableB1Segment.AsSpan(0, 10)), .. Segment(2, 0, 1, [], symbols), .. Segment(3, 6, 1, [1, 2], region)];

        using DecodedImage image = Jbig2Testing.DecodeImage(page, 40, 16, out string[] codes);

        Assert.All(image.Samples.ToArray(), value => Assert.Equal(0xFF, value));
        Assert.Equal(["Jbig2TableInvalid", "Jbig2ReferredSegmentMissing"], codes);
    }

    [Fact]
    public void Reusing_statistics_a_dictionary_did_not_retain_resets_them_with_a_diagnostic()
    {
        bool[][][] first = [CcittEncoder.SampleBitmap(5, 6, seed: 1)];
        bool[][][] second = [CcittEncoder.SampleBitmap(6, 6, seed: 2)];
        byte[] one = SymbolDictionary(first, 0, out _);
        byte[] two = SymbolDictionary(second, 0, out _, contextUsed: true, inputCount: 1);
        byte[] region = TextRegion(40, 16, 0, 0, 0, [.. first, .. second], [new(1, 2, 2)], new Jbig2TextOptions());
        byte[] page = [.. Info(), .. Segment(1, 0, 1, [], one), .. Segment(2, 0, 1, [1], two), .. Segment(3, 6, 1, [1, 2], region)];

        using DecodedImage image = Jbig2Testing.DecodeImage(page, 40, 16, out string[] codes);

        bool[][] expected = [.. Enumerable.Range(0, 16).Select(y => Enumerable.Range(0, 40).Select(x => x >= 2 && x < 8 && y >= 2 && y < 8 && second[0][y - 2][x - 2]).ToArray())];
        Assert.Equal(PackPdf(expected, 40), image.Samples.ToArray());
        Assert.Equal(["Jbig2ContextReuseInvalid"], codes);
    }

    [Fact]
    public void A_refinement_referring_to_no_intermediate_region_refines_the_page_with_a_diagnostic()
    {
        bool[][] inverse = [.. Bitmap.Select(row => row.Select(pixel => !pixel).ToArray())];
        byte[] page = [.. Info(), .. Region(1), .. Segment(2, 42, 1, [7], RefinementRegion(inverse, Bitmap, 0, 0, 4, 1, typicalPrediction: false))];

        using DecodedImage image = Jbig2Testing.DecodeImage(page, 40, 16, out string[] codes);

        Assert.Equal(PackPdf(inverse, 40), image.Samples.ToArray());
        Assert.Equal(["Jbig2RefinementReferenceMissing"], codes);
    }

    [Fact]
    public void Gray_values_beyond_the_pattern_dictionary_use_its_last_pattern()
    {
        bool[][][] patterns = [.. Enumerable.Range(0, 3).Select(i => CcittEncoder.SampleBitmap(4, 4, seed: 30 + i))];
        int[][] gray = [[0, 1, 2, 3], [3, 2, 1, 0]];
        byte[] page = [.. Info(), .. Segment(1, 16, 1, PatternDictionary(patterns, 4, 1, mmr: false)), .. Segment(2, 22, 1, [1], HalftoneRegion(16, 8, 0, gray, 3, 4, 0, 0, 1, mmr: false))];

        using DecodedImage image = Jbig2Testing.DecodeImage(page, 40, 16, out string[] codes);

        bool[][] expected = [.. Enumerable.Range(0, 16).Select(y => Enumerable.Range(0, 40).Select(x => y < 8 && x < 16 && patterns[Math.Min(2, gray[y / 4][x / 4])][y % 4][x % 4]).ToArray())];
        Assert.Equal(PackPdf(expected, 40), image.Samples.ToArray());
        Assert.Equal(["Jbig2GrayValueOutOfRange"], codes);
    }

    [Fact]
    public void Strict_mode_throws_on_the_first_deviation()
    {
        byte[] page = [.. FileHeader(), .. Info(), .. Region()];

        DiagnosticException exception = Assert.Throws<DiagnosticException>(() => Jbig2Testing.TryDecodeImage(page, 40, 16, out _, mode: PdfReadingMode.Strict));

        Assert.Equal("Jbig2FileHeaderPresent", exception.Diagnostic.Code);
    }

    [Fact]
    public void A_text_region_draws_no_more_instances_than_cover_it_four_times()
    {
        // Issue 620 upstream (document timeout, 1.1.0-rc.1 run): a 37 x 8 page whose text region's arithmetic-coded data, a run of FF bytes,
        // decodes to instance after instance of an empty symbol. The budget was four times the image limit (2^30 at the defaults),
        // millions of instances that took seconds; it now follows the region's area.
        byte[] page = Convert.FromHexString(
            "0000000f3000010000001300000025000000080000000000000000010000000000110021100100000020080202ffffffffff00000003000000024fe9d7d5"
            + "90c3b526b7fb6d14983fffac00000012072011010000002500000025000000080000000000000000008c12" + new string('f', 200)
            + "00000004a95c8bf4c37d966a28e5768fffac");
        byte[] globals = Convert.FromHexString(
            "0000000b1700000000000000010000000100000001e9cbf40026af04bff0782fe000400000001000010000000016080002ff00000001000000014fe78d68"
            + "1b142f3fffac");

        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        (_, string[] codes) = Jbig2Testing.Decode(page, 37, 8, globals);
        TimeSpan elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start);

        // The fixed decode takes about 20 ms where the old one took 360 ms; the bound only catches a return to seconds.
        Assert.Contains("Jbig2LimitExceeded", codes);
        Assert.True(elapsed < TimeSpan.FromSeconds(2), $"Decoding took {elapsed}.");
    }

    [Theory]
    [InlineData(37, 8, 1L << 28, 68L << 16)]
    [InlineData(1000, 1000, 1L << 28, 68_000_000)]
    [InlineData(100_000, 100_000, 1L << 28, 4L << 28)]
    [InlineData(1000, 1000, 1L << 16, 4L << 16)]
    public void A_text_regions_instance_budget_follows_its_area_within_the_image_limit(long width, long height, long maxPixels, long budget)
    {
        // Issue 620 upstream: the budget was four times the image limit whatever the region's size, 2^30 for a 37 x 8 region; it is now an
        // instance on every pixel plus four coverings, 68 times the area (at least 2^16 pixels' worth).
        Assert.Equal(budget, XRay.Pdf.Filters.Jbig2.Jbig2PageDecoder.TextWork(maxPixels, width, height));
    }
}
