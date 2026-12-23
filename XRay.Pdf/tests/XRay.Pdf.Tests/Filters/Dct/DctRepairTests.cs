using XRay.Pdf.Diagnostics;
using static XRay.Pdf.Tests.Filters.Dct.DctVectors;

namespace XRay.Pdf.Tests.Filters.Dct;

/// <summary>
/// Damaged and unusual DCT data through the filter contract: lenient mode decodes what it can and reports each deviation once
/// (ADR 0005), strict mode throws at the first; unsupported processes decode nothing.
/// </summary>
public sealed class DctRepairTests
{
    [Fact]
    public void A_frame_with_zero_lines_takes_its_height_from_the_DNL_segment()
    {
        (byte[] samples, XRay.Pdf.Filters.FilterContext context) = DecodeBytes(Jpeg("dnl"));

        AssertWithinOne(Golden("sampling-420"), samples);
        Assert.Equal(["DctLinesFromDnl"], Codes(context));
    }

    [Fact]
    public void A_frame_with_zero_lines_and_no_DNL_segment_takes_the_image_dictionary_height()
    {
        byte[] jpeg = WithoutDnl(Jpeg("dnl"));
        var context = new XRay.Pdf.Filters.FilterContext { StreamDictionary = new XRay.Pdf.Objects.CosDictionary { [new("Height")] = new XRay.Pdf.Objects.CosInteger(43) } };
        var output = new System.Buffers.ArrayBufferWriter<byte>();

        new XRay.Pdf.Filters.DctDecodeFilter().Decode(jpeg, output, context);

        AssertWithinOne(Golden("sampling-420"), output.WrittenSpan);
        Assert.Equal(["DctLinesFromDnl"], Codes(context));
    }

    [Fact]
    public void Scans_without_Huffman_tables_use_the_typical_tables_of_Annex_K()
    {
        (byte[] samples, XRay.Pdf.Filters.FilterContext context) = DecodeBytes(Jpeg("no-dht"));

        AssertWithinOne(Golden("sampling-420"), samples);
        Assert.Equal(["DctTableMissing"], Codes(context));
    }

    [Fact]
    public void Bytes_before_SOI_are_skipped()
    {
        (byte[] samples, XRay.Pdf.Filters.FilterContext context) = DecodeBytes([(byte)'\n', 0, .. Jpeg("testorig")]);

        AssertWithinOne(Golden("testorig"), samples);
        Assert.Equal(["DctLeadingJunk"], Codes(context));
    }

    [Fact]
    public void Data_without_EOI_decodes_completely_and_is_reported()
    {
        byte[] jpeg = Jpeg("testorig");

        (byte[] samples, XRay.Pdf.Filters.FilterContext context) = DecodeBytes(jpeg[..^2]);

        AssertWithinOne(Golden("testorig"), samples);
        Assert.Equal(["DctEndMissing"], Codes(context));
    }

    [Fact]
    public void Truncated_data_keeps_every_row_and_leaves_the_missing_blocks_mid_grey()
    {
        byte[] jpeg = Jpeg("testorig");
        DctGolden golden = Golden("testorig");

        (byte[] samples, XRay.Pdf.Filters.FilterContext context) = DecodeBytes(jpeg[..(jpeg.Length / 2)]);

        Assert.Equal(golden.Samples.Length, samples.Length);
        int stride = golden.Width * 3;
        AssertWithinOne(golden with { Samples = golden.Samples[..(16 * stride)] }, samples.AsSpan(0, 16 * stride));
        Assert.All(samples[^stride..], sample => Assert.Equal(128, sample));
        Assert.Equal(["DctTruncated"], Codes(context));
    }

    [Fact]
    public void Strict_mode_throws_at_the_first_deviation()
    {
        byte[] jpeg = Jpeg("testorig");

        DiagnosticException error = Assert.Throws<DiagnosticException>(() => DecodeBytes(jpeg[..(jpeg.Length / 2)], mode: PdfReadingMode.Strict));

        Assert.Equal("DctTruncated", error.Diagnostic.Code);
    }

    [Fact]
    public void A_restart_marker_out_of_sequence_is_resynchronized()
    {
        byte[] jpeg = Jpeg("restart-blocks");
        int rst1 = FindMarker(jpeg, 0xD1);
        jpeg[rst1 + 1] = 0xD5;

        (byte[] samples, XRay.Pdf.Filters.FilterContext context) = DecodeBytes(jpeg);

        Assert.Equal(Golden("testorig").Samples.Length, samples.Length);
        Assert.Contains("DctRestartInvalid", Codes(context));
    }

    [Fact]
    public void A_lost_restart_marker_leaves_one_interval_empty_and_the_rest_decodes()
    {
        byte[] jpeg = Jpeg("restart-blocks");
        int rst1 = FindMarker(jpeg, 0xD1);
        jpeg[rst1 + 1] = 0xD2;
        DctGolden golden = Golden("testorig");

        (byte[] samples, XRay.Pdf.Filters.FilterContext context) = DecodeBytes(jpeg);

        // The bottom MCU row comes after the damage and resynchronizes to exactly the reference.
        int stride = golden.Width * 3;
        AssertWithinOne(golden with { Samples = golden.Samples[^(5 * stride)..] }, samples.AsSpan(samples.Length - (5 * stride)));
        Assert.Contains("DctRestartInvalid", Codes(context));
    }

    [Fact]
    public void A_missing_quantization_table_decodes_nothing()
    {
        byte[] jpeg = Jpeg("testorig");
        int dqt = FindMarker(jpeg, 0xDB);
        jpeg[dqt + 1] = 0xFE; // the DQT segment becomes a comment

        (byte[] samples, XRay.Pdf.Filters.FilterContext context) = DecodeBytes(jpeg);

        Assert.Empty(samples);
        Diagnostic diagnostic = Assert.Single(context.Diagnostics);
        Assert.Equal(("DctTableMissing", DiagnosticSeverity.Error), (diagnostic.Code, diagnostic.Severity));
    }

    [Fact]
    public void Data_whose_every_scan_is_skipped_decodes_nothing_with_an_error()
    {
        // Fuzz run 48928970216 (tiff): a scan naming a component the frame does not have is skipped with a warning; when no scan is
        // left, the decode failed with nothing but that warning.
        byte[] jpeg = Jpeg("testorig");
        int sos = FindMarker(jpeg, 0xDA);
        jpeg[sos + 5] = 0xEE; // the scan's first component selector names no frame component

        (byte[] samples, XRay.Pdf.Filters.FilterContext context) = DecodeBytes(jpeg);

        Assert.Empty(samples);
        Assert.Equal(
            [("DctScanInvalid", DiagnosticSeverity.Warning), ("DctScanInvalid", DiagnosticSeverity.Error)],
            context.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Severity)));
    }

    [Fact]
    public void A_missing_quantization_table_is_reported_as_an_error_after_a_missing_Huffman_table_was_repaired()
    {
        // Fuzz run 48654281359 (tiff): the Annex K warning for the Huffman table took the code's one report, so the error that left
        // the image undecoded was dropped and the decode failed with nothing but a warning.
        byte[] jpeg = Jpeg("no-dht");
        int dqt = FindMarker(jpeg, 0xDB);
        jpeg[dqt + 1] = 0xFE; // the DQT segment becomes a comment

        (byte[] samples, XRay.Pdf.Filters.FilterContext context) = DecodeBytes(jpeg);

        Assert.Empty(samples);
        Assert.Equal(
            [("DctTableMissing", DiagnosticSeverity.Warning), ("DctTableMissing", DiagnosticSeverity.Error)],
            context.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Severity)));
    }

    [Theory]
    [InlineData(0xC3, "lossless")]
    [InlineData(0xC5, "differential sequential (hierarchical)")]
    [InlineData(0xCB, "lossless, arithmetic-coded")]
    [InlineData(0xCD, "differential sequential, arithmetic-coded")]
    public void The_lossless_and_hierarchical_processes_decode_nothing_and_say_why(int marker, string process)
    {
        byte[] jpeg = Jpeg("testorig");
        jpeg[FindMarker(jpeg, 0xC0) + 1] = (byte)marker;

        (byte[] samples, XRay.Pdf.Filters.FilterContext context) = DecodeBytes(jpeg);

        Assert.Empty(samples);
        Diagnostic diagnostic = Assert.Single(context.Diagnostics);
        Assert.True((diagnostic.Code, diagnostic.Severity) == ("DctProcessUnsupported", DiagnosticSeverity.Error), process);
    }

    [Theory]
    [InlineData(0x00, "a zero sampling factor")]
    [InlineData(0x51, "a horizontal sampling factor of 5")]
    public void An_unusable_frame_header_decodes_nothing(int samplingFactors, string defect)
    {
        byte[] jpeg = Jpeg("testorig");
        int sof = FindMarker(jpeg, 0xC0);
        jpeg[sof + 11] = (byte)samplingFactors; // the first component's Hi/Vi

        (byte[] samples, XRay.Pdf.Filters.FilterContext context) = DecodeBytes(jpeg);

        Assert.Empty(samples);
        Assert.True(Codes(context) is ["DctFrameInvalid"], defect);
    }

    [Fact]
    public void Data_that_is_not_JPEG_decodes_nothing()
    {
        (byte[] samples, XRay.Pdf.Filters.FilterContext context) = DecodeBytes("not a JPEG"u8.ToArray());

        Assert.Empty(samples);
        Assert.Equal(["DctFrameInvalid"], Codes(context));
    }

    [Fact]
    public void An_image_larger_than_the_decoded_length_limit_is_not_decoded()
    {
        var context = new XRay.Pdf.Filters.FilterContext { MaxDecodedLength = 1000 };
        var output = new System.Buffers.ArrayBufferWriter<byte>();

        new XRay.Pdf.Filters.DctDecodeFilter().Decode(Jpeg("testorig"), output, context);

        Assert.Equal(0, output.WrittenCount);
        Assert.Equal(["ImageTooLarge"], Codes(context));
    }

    [Fact]
    public void An_image_with_more_pixels_than_the_image_limit_is_not_decoded_as_a_plain_filter()
    {
        // Issue 620 upstream (encrypted-document and first-page-first OOM): a DCT content or object stream was checked against the
        // decoded-length limit alone, so frames of 280 to 353 million pixels, over the 2^28 image limit, were decoded to 1 GB.
        var context = new XRay.Pdf.Filters.FilterContext { MaxImagePixels = 100 };
        var output = new System.Buffers.ArrayBufferWriter<byte>();

        new XRay.Pdf.Filters.DctDecodeFilter().Decode(Jpeg("testorig"), output, context);

        Assert.Equal(0, output.WrittenCount);
        Assert.Equal(["ImageTooLarge"], Codes(context));
    }

    [Fact]
    public void A_document_decodes_a_dct_stream_within_the_engines_image_limit()
    {
        // The engine's MaxImagePixels reaches the filter context of a stream decoded through the document, not only the image layer.
        byte[] jpeg = Jpeg("testorig");
        var dictionary = new XRay.Pdf.Objects.CosDictionary { [new XRay.Pdf.Objects.CosName("Filter")] = new XRay.Pdf.Objects.CosName("DCTDecode") };
        using PdfDocument small = new PdfEngine(new PdfOptions().WithMaxImagePixels(1000)).Create();
        using PdfDocument large = new PdfEngine(new PdfOptions()).Create();

        Assert.True(small.DecodeStream(new XRay.Pdf.Objects.CosStream(dictionary, jpeg)).IsEmpty);
        Assert.Contains(small.Diagnostics, diagnostic => diagnostic.Code == "ImageTooLarge");
        Assert.False(large.DecodeStream(new XRay.Pdf.Objects.CosStream(dictionary, jpeg)).IsEmpty);
    }

    /// <summary>The offset of the first <c>FF</c> <paramref name="code"/> marker.</summary>
    internal static int FindMarker(byte[] jpeg, byte code)
    {
        int found = jpeg.AsSpan().IndexOf([(byte)0xFF, code]);
        Assert.True(found >= 0);
        return found;
    }

    private static byte[] WithoutDnl(byte[] jpeg)
    {
        int dnl = FindMarker(jpeg, 0xDC);
        return [.. jpeg[..dnl], .. jpeg[(dnl + 6)..]];
    }
}
