using XRay.Pdf.Filters.Codecs;
using XRay.Pdf.Filters.Jbig2;
using XRay.Pdf.Images;
using XRay.Pdf.TestSupport;
using static XRay.Pdf.TestSupport.Jbig2Encoder;

namespace XRay.Pdf.Tests.Filters;

/// <summary>
/// The work an arithmetic-coded JBIG2 generic region may do once its data has run out (ITU-T T.88 §6.2.5, the MQ decoder feeding
/// 1-bits past the end, Annex E.3.4): <see cref="Jbig2GenericRegion.MaxPixelsPastEnd"/> pixels, shared by every region of one
/// decoder, so a few bytes cannot make a symbol dictionary or a pattern dictionary decode millions of pixels. Issue 967 upstream (the
/// color-convert timeouts of the sixth 1.1.0-rc.1 fuzz run): 247 bytes decoded symbol bitmaps up to the image limit and 34 bytes
/// decoded a collective bitmap of hundreds of millions of pixels, each in over a second.
/// </summary>
public sealed class Jbig2PastEndBudgetTests
{
    [Fact]
    public void A_region_whose_data_ran_out_stops_after_the_budget_of_pixels_past_the_end()
    {
        // 4096 x 4096 is four times the budget. Two bytes of data run out at once; the region stops a row after the budget is spent.
        var bitmap = new Jbig2Image(4096, 4096);
        byte[] contexts = new byte[Jbig2GenericRegion.ContextCount];
        var decoder = new MqDecoder([0x00, 0x00]);

        bool complete = Jbig2GenericRegion.Decode(ref decoder, contexts, Jbig2GenericParameters.Nominal(0), bitmap.View, default);

        Assert.False(complete);
        Assert.InRange(decoder.WorkPastEnd, Jbig2GenericRegion.MaxPixelsPastEnd, Jbig2GenericRegion.MaxPixelsPastEnd + 4096);
    }

    [Fact]
    public void A_region_decoded_from_complete_data_spends_no_budget()
    {
        // The data the encoder wrote covers every pixel: no 1-bits are fed and nothing counts against the budget.
        bool[][] rows = CcittEncoder.SampleBitmap(64, 48);
        byte[] coded = EncodeGeneric(rows, 0, typicalPrediction: false);
        var bitmap = new Jbig2Image(64, 48);
        byte[] contexts = new byte[Jbig2GenericRegion.ContextCount];
        var decoder = new MqDecoder(coded);

        Assert.True(Jbig2GenericRegion.Decode(ref decoder, contexts, Jbig2GenericParameters.Nominal(0), bitmap.View, default));
        Assert.Equal(0, decoder.WorkPastEnd);
    }

    [Fact]
    public void A_pattern_dictionary_with_almost_no_data_stops_with_a_diagnostic()
    {
        // 2,048 patterns of 64 x 64: a collective bitmap of 8.4 million pixels coded in two bytes.
        byte[] dictionary = [0x00, 64, 64, .. BigEndian(2047), 0x00, 0x00];
        byte[] page = [.. Segment(0, 48, 1, PageInformation(40, 16)), .. Segment(1, 16, 0, dictionary)];

        using DecodedImage? image = Jbig2Testing.TryDecodeImage(page, 40, 16, out string[] codes);

        Assert.Contains("Jbig2RegionDataTruncated", codes);
    }

    [Fact]
    public void An_immediate_region_with_almost_no_data_stops_with_a_diagnostic()
    {
        // A 4096 x 2048 region on a page of that size, its data two bytes long: the rows past the budget are 0 (white).
        byte[] region = GenericRegion(CcittEncoder.SampleBitmap(40, 16), 0, 0, 0, mmr: false);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(region, 4096);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(region.AsSpan(4), 2048);
        byte[] page = [.. Segment(0, 48, 1, PageInformation(4096, 2048)), .. Segment(1, 38, 1, [.. region.AsSpan(0, 26), 0x00, 0x00])];

        using DecodedImage image = Jbig2Testing.DecodeImage(page, 4096, 2048, out string[] codes);

        Assert.Contains("Jbig2RegionDataTruncated", codes);
        Assert.Equal(0xFF, image.Samples[^1]);
    }

    [Theory]
    [InlineData("symbol-dictionary-data-ends-early.pdf")]
    [InlineData("pattern-dictionary-data-ends-early.pdf")]
    public void The_fuzz_findings_convert_with_the_truncation_reported(string name)
    {
        byte[] file = File.ReadAllBytes(Path.Combine(CorpusLocator.CorpusDirectory, "fuzz-findings", "color-convert", name));
        using PdfDocument document = new PdfEngine(new PdfOptions().UseSystemFontResolver(null)).Open(file);

        _ = document.ConvertColors((XRay.Pdf.Graphics.DeviceColorModel)(file[^1] % 3), new PdfColorConversionOptions().WithConvertSpotColors((file[^1] & 1) != 0));

        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == "Jbig2RegionDataTruncated");
    }
}
