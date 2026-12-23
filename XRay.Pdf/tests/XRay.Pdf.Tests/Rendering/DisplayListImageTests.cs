using System.Buffers;
using System.IO.Compression;
using System.Text;
using XRay.Pdf.Content;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;
using XRay.Pdf.Rendering;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Rendering;

/// <summary>
/// Images in the display list (ISO 32000-2 §8.9.4, §8.9.5, §8.9.7; ADR 0006): image XObjects and inline images reach the backend
/// decoded, with their colour space, Decode mapping and Interpolate flag, under the CTM that maps the unit square; an image XObject
/// painted several times is decoded once.
/// </summary>
public sealed class DisplayListImageTests
{
    [Theory]
    [InlineData("image-1bpc.pdf", "image 10x3 DeviceGray bpc 1 interpolate")]
    [InlineData("image-2bpc.pdf", "image 5x2 DeviceGray bpc 2")]
    [InlineData("image-4bpc-indexed.pdf", "image 3x2 Indexed bpc 4")]
    [InlineData("image-16bpc.pdf", "image 3x2 DeviceRgb bpc 16")]
    [InlineData("image-decode-inverted.pdf", "image 4x1 DeviceGray bpc 8")]
    [InlineData("inline-image.pdf", "image 2x2 DeviceGray bpc 8")]
    [InlineData("inline-image-filters.pdf", "image 4x4 DeviceRgb bpc 8 interpolate")]
    [InlineData("dct-progressive.pdf", "image 51x35 DeviceRgb bpc 8", 204, 140)]
    [InlineData("jpx-lossless.pdf", "image 17x13 DeviceRgb bpc 8")]
    [InlineData("jbig2-generic.pdf", "image 150x48 DeviceGray bpc 1")]
    [InlineData("ccitt-g4.pdf", "image 1728x40 DeviceGray bpc 1")]
    public void An_image_is_drawn_into_the_unit_square_under_the_ctm(string fileName, string expected, double width = 100, double height = 100)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(fileName));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // Every one of these files paints its image with "q w 0 0 h 72 600 cm ... Q": a save, the CTM, the image, a restore.
        Assert.Equal(["save", "transform " + new Matrix(width, 0, 0, height, 72, 600), expected, "restore"], recorder.Operations);
    }

    [Theory]
    [InlineData(DisplayIntent.View, "FF0000 0000FF 00FFFF 808080")]
    [InlineData(DisplayIntent.Print, "00FF00 0000FF 00FFFF")]
    public void Image_alternates_pdf_paints_the_image_the_alternate_selection_rules_choose(DisplayIntent intent, string expected)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("image-alternates.pdf"));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList(DisplayLayers.Content, intent, new ContentOptions()).Replay(recorder);

        // §8.9.5.4: Im1 (no OC) prints its DefaultForPrinting alternate; Im2's visible OC keeps the base and ignores
        // DefaultForPrinting; Im3's hidden OC selects the first visible alternate; Im4's print alternate is hidden, so nothing prints.
        Assert.Equal(expected, string.Join(' ', recorder.Images.Select(paint => Convert.ToHexString(paint.Image.Samples))));
    }

    [Fact]
    public void An_explicit_state_decides_between_base_images_and_alternates()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("image-alternates.pdf"));
        PdfOptionalContentProperties properties = document.OptionalContent!;
        PdfOptionalContentState hiddenOn = properties.GetDefaultStates().With(properties.Groups[1], on: true);
        PdfOptionalContentState screenOff = properties.GetDefaultStates().With(properties.Groups[0], on: false);
        var shown = new RecordingBackend();
        var printed = new RecordingBackend();
        var fallback = new RecordingBackend();

        document.Pages[0].CreateDisplayList(DisplayLayers.Content, DisplayIntent.View, new ContentOptions().WithOptionalContentState(hiddenOn)).Replay(shown);
        document.Pages[0].CreateDisplayList(DisplayLayers.Content, DisplayIntent.Print, new ContentOptions().WithOptionalContentState(hiddenOn)).Replay(printed);
        document.Pages[0].CreateDisplayList(DisplayLayers.Content, DisplayIntent.View, new ContentOptions().WithOptionalContentState(screenOff)).Replay(fallback);

        // Hidden ON: Im3's base is visible (red); when printing, Im4's alternate (black) is visible too.
        Assert.Equal(["FF0000", "0000FF", "FF0000", "808080"], shown.Images.Select(paint => Convert.ToHexString(paint.Image.Samples)));
        Assert.Equal(["00FF00", "0000FF", "FF0000", "000000"], printed.Images.Select(paint => Convert.ToHexString(paint.Image.Samples)));

        // Screen OFF: Im2's base is hidden and its only alternate has no OC, so it is selected (yellow), DefaultForPrinting or not.
        Assert.Equal(["FF0000", "FFFF00", "00FFFF", "808080"], fallback.Images.Select(paint => Convert.ToHexString(paint.Image.Samples)));
    }

    [Fact]
    public void The_samples_decode_mapping_and_colour_space_reach_the_backend_unconverted()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("image-4bpc-indexed.pdf"));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        DisplayImage image = Assert.Single(recorder.Images).Image;
        PdfIndexedColorSpace indexed = Assert.IsType<PdfIndexedColorSpace>(image.ColorSpace);
        Assert.Equal(15, indexed.HighValue);

        // Indices 0 5 15 / 9 1 14 at 4 bits, rows padded to a byte (§8.9.3; the generator sets the padding bits).
        Assert.Equal([0x05, 0xFF, 0x91, 0xEF], image.Samples.ToArray());
        Assert.Equal(2, image.Stride);
        Assert.Equal(4, image.StorageBits);
        Assert.Equal(1, image.Geometry.Components);
        Assert.Equal(5f, image.DecodeMap.Map(0, 5));
    }

    [Fact]
    public void A_decode_array_travels_with_the_image()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("image-decode-inverted.pdf"));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        DisplayImage image = Assert.Single(recorder.Images).Image;
        Assert.Equal([0, 85, 170, 255], image.Samples.ToArray());
        Assert.True(image.DecodeMap.IsInverted);
        Assert.Equal(1f, image.DecodeMap.Map(0, 0));
        Assert.Equal(0f, image.DecodeMap.Map(0, 255));
    }

    [Fact]
    public void The_image_intent_replaces_the_graphics_state_intent_for_that_image()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("image-1bpc.pdf"));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // /Intent /Perceptual on the image; the graphics state keeps its initial RelativeColorimetric (§8.6.5.8).
        (DisplayImage image, PdfDefaultColorSpaces defaults, ColorConversion conversion) = Assert.Single(recorder.Images);
        Assert.Equal(RenderingIntent.Perceptual, conversion.Intent);
        Assert.Equal(DeviceColorModel.Rgb, conversion.Target);
        Assert.True(defaults.IsEmpty);
        Assert.True(image.Interpolate);
    }

    [Fact]
    public void An_image_xobject_painted_twice_is_decoded_once_and_shared_by_both_paints()
    {
        var counting = new CountingFlateFilter();
        byte[] file = ContentSamples.OnePage(
            Encoding.ASCII.GetBytes("q 100 0 0 100 72 600 cm /Im0 Do Q q 50 0 0 50 300 600 cm /Im0 Do Q"),
            "/XObject << /Im0 5 0 R >>",
            Checkerboard("/Filter /FlateDecode"));
        using PdfDocument document = PdfDocument.Open(file, new PdfOptions().UseFilter(counting));

        var recorder = new RecordingBackend();
        document.Pages[0].CreateDisplayList().Replay(recorder);

        Assert.Equal(1, counting.Calls);
        Assert.Equal(2, recorder.Images.Count);
        Assert.Same(recorder.Images[0].Image, recorder.Images[1].Image);
        Assert.Equal(
            [
                "save", "transform " + new Matrix(100, 0, 0, 100, 72, 600), "image 2x2 DeviceGray bpc 8", "restore",
                "save", "transform " + new Matrix(50, 0, 0, 50, 300, 600), "image 2x2 DeviceGray bpc 8", "restore",
            ],
            recorder.Operations);
    }

    [Fact]
    public void With_the_image_and_display_list_caches_off_each_list_decodes_its_images_afresh()
    {
        byte[] file = ContentSamples.OnePage(Encoding.ASCII.GetBytes("/Im0 Do"), "/XObject << /Im0 5 0 R >>", Checkerboard());
        using PdfDocument document = PdfDocument.Open(file, new PdfOptions().WithImageCacheBudget(0).WithDisplayListCacheBudget(0));
        var first = new RecordingBackend();
        var second = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(first);
        document.Pages[0].CreateDisplayList().Replay(second);

        Assert.NotSame(first.Images[0].Image, second.Images[0].Image);
        Assert.Equal(first.Images[0].Image.Samples.ToArray(), second.Images[0].Image.Samples.ToArray());
    }

    [Fact]
    public void An_image_that_cannot_be_decoded_paints_nothing_and_says_why()
    {
        // No ColorSpace on an image that is not a mask (§8.9.5.1, Table 87).
        byte[] file = ContentSamples.OnePage(
            Encoding.ASCII.GetBytes("q 100 0 0 100 72 600 cm /Im0 Do Q 0 g 0 0 10 10 re f"),
            "/XObject << /Im0 5 0 R >>",
            ContentSamples.Stream("\0\0\0\0", "/Type /XObject /Subtype /Image /Width 2 /Height 2 /BitsPerComponent 8"));
        using PdfDocument document = PdfDocument.Open(file);
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        Assert.Empty(recorder.Images);
        Assert.Equal(["fill nonzero M 0 0 L 10 0 L 10 10 L 0 10 Z | DeviceGray 0"], recorder.Operations);
        Assert.Contains(document.Diagnostics, static d => d.Kind == ImageDiagnostics.ImageColorSpaceMissing);
    }

    [Fact]
    public void A_stencil_mask_is_filled_with_the_nonstroking_colour()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("image-stencil-mask.pdf"));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // "1 0 0 rg q 100 0 0 100 72 600 cm /Im0 Do Q": an 8 x 8 image mask with Decode [1 0] (§8.9.6.2), painted in red.
        Assert.Empty(recorder.Images);
        Assert.Equal(
            ["save", "transform " + new Matrix(100, 0, 0, 100, 72, 600), "imagemask 8x8 inverted | DeviceRgb 1 0 0", "restore"],
            recorder.Operations);
        DisplayImageMask mask = Assert.Single(recorder.ImageMasks).Mask;
        Assert.Equal(1, mask.Stride);

        // The arrow's third row, 1 1 1 1 1 1 0 0, as packed by the generator.
        Assert.Equal(0xFC, mask.GetRow(2)[0]);
    }

    [Fact]
    public void Stencil_masks_with_either_polarity_paint_the_same_samples()
    {
        // ccitt-blackis1-mask.pdf: the same bitmap with BlackIs1 true and Decode [1 0], and with the defaults (§7.4.6, §8.9.6.2).
        using PdfDocument document = PdfDocument.Open(Corpus.Path("ccitt-blackis1-mask.pdf"));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        Assert.Equal(2, recorder.ImageMasks.Count);
        Assert.Equal(["DeviceRgb 1 0 0", "DeviceRgb 0 0 1"], recorder.ImageMasks.Select(static m => m.ColorSpace.Family + " " + string.Join(' ', m.Components)));
        byte[] painted = Painted(recorder.ImageMasks[0].Mask);
        Assert.Equal(painted, Painted(recorder.ImageMasks[1].Mask));
        Assert.Contains((byte)255, painted);
        Assert.Contains((byte)0, painted);
    }

    private const string AxialPattern =
        "/P0 << /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 1 0] "
        + "/Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >> >> >>";

    [Fact]
    public void A_stencil_mask_in_a_shading_pattern_paints_the_shading_over_the_unit_square_through_the_mask_s_shape()
    {
        byte[] file = ContentSamples.OnePage(
            Encoding.Latin1.GetBytes("/Pattern cs /P0 scn q 100 0 0 100 72 600 cm BI /W 1 /H 1 /IM true ID \u0000 EI Q 0 g 0 0 10 10 re f"),
            "/Pattern << " + AxialPattern + " >>");
        using PdfDocument document = PdfDocument.Open(file);
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // §8.9.6.2 and §8.7.4.1: the pattern (in pattern space, not the image's) fills the unit square (§8.9.4) through a mask whose
        // space is the image's and whose values are shape; Q ends the mask with the rest of the state, so the next paint is unmasked.
        var image = new Matrix(100, 0, 0, 100, 72, 600);
        Assert.Equal(
            [
                "save",
                "softmask Alpha " + image + " shape bbox [0 0 1 1]",
                "transform " + image,
                "fill nonzero M 0 0 L 1 0 L 1 1 L 0 1 Z | shading Axial " + Matrix.Identity + " background",
                "restore",
                "fill nonzero M 0 0 L 10 0 L 10 10 L 0 10 Z | DeviceGray 0",
            ],
            recorder.Operations);
        Assert.Empty(recorder.ImageMasks);

        // The mask's group: the stencil itself, painted over the unit square in mask space.
        var group = new RecordingBackend();
        recorder.SoftMasks[0].Content!.Replay(group);
        Assert.Equal(["group Transparency isolated bbox [0 0 1 1] " + Matrix.Identity, "imagemask 1x1 | DeviceGray 0", "end group"], group.Operations);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void The_mask_of_a_stencil_in_a_pattern_ends_with_the_stencil_when_no_Q_ends_it()
    {
        byte[] file = ContentSamples.OnePage(
            Encoding.Latin1.GetBytes("/Pattern cs /P0 scn 100 0 0 100 72 600 cm BI /W 1 /H 1 /IM true ID \u0000 EI 0 g 0 0 1 1 re f"),
            "/Pattern << " + AxialPattern + " >>");
        using PdfDocument document = PdfDocument.Open(file);
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // The stencil's mask is not the graphics state's (§11.6.4.3): the next paint gets the state's own, here none.
        var image = new Matrix(100, 0, 0, 100, 72, 600);
        Assert.Equal(
            [
                "softmask Alpha " + image + " shape bbox [0 0 1 1]",
                "transform " + image,
                "fill nonzero M 0 0 L 1 0 L 1 1 L 0 1 Z | shading Axial " + Matrix.Identity + " background",
                "softmask None",
                "fill nonzero M 0 0 L 1 0 L 1 1 L 0 1 Z | DeviceGray 0",
            ],
            recorder.Operations);
    }

    [Fact]
    public void A_stencil_mask_in_a_tiling_pattern_tiles_the_cell_through_the_mask_and_one_mask_xobject_builds_one_stencil_list()
    {
        byte[] file = ContentSamples.OnePage(
            "/Pattern cs /P0 scn q 100 0 0 100 72 600 cm /Im0 Do Q q 50 0 0 50 300 600 cm /Im0 Do Q"u8.ToArray(),
            "/Pattern << /P0 6 0 R >> /XObject << /Im0 5 0 R >>",
            "<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ImageMask true /BitsPerComponent 1 /Length 1 >>\nstream\n\u0000\nendstream",
            "<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 4 4] /XStep 4 /YStep 4 /Resources << >> /Length 21 >>\nstream\n0 0 1 rg 0 0 2 2 re f\nendstream");
        using PdfDocument document = PdfDocument.Open(file);
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // §8.7.3.1: "use the designated pattern to tile the areas to be painted".
        string tiling = "tiling Colored ConstantSpacing " + Matrix.Identity + " bbox [0 0 4 4] step 4 4";
        var first = new Matrix(100, 0, 0, 100, 72, 600);
        var second = new Matrix(50, 0, 0, 50, 300, 600);
        Assert.Equal(
            [
                "save",
                "softmask Alpha " + first + " shape bbox [0 0 1 1]",
                "transform " + first,
                "fill nonzero M 0 0 L 1 0 L 1 1 L 0 1 Z | " + tiling,
                "restore",
                "save",
                "softmask Alpha " + second + " shape bbox [0 0 1 1]",
                "transform " + second,
                "fill nonzero M 0 0 L 1 0 L 1 1 L 0 1 Z | " + tiling,
                "restore",
            ],
            recorder.Operations);
        Assert.Same(recorder.SoftMasks[0].Content, recorder.SoftMasks[1].Content);
        Assert.Same(recorder.Tilings[0].Cell, recorder.Tilings[1].Cell);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_stencil_mask_in_a_pattern_under_a_soft_mask_goes_through_both_masks()
    {
        byte[] file = ContentSamples.OnePage(
            Encoding.Latin1.GetBytes("/GS gs /Pattern cs /P0 scn q 100 0 0 100 72 600 cm BI /W 1 /H 1 /IM true ID \u0000 EI Q"),
            "/Pattern << " + AxialPattern + " >> /ExtGState << /GS << /ca 0.5 /BM /Multiply /SMask << /S /Alpha /G 5 0 R >> >> >>",
            "<< /Type /XObject /Subtype /Form /BBox [0 0 612 792] /Group << /S /Transparency >> /Length 16 >>\nstream\n0 0 300 700 re f\nendstream");
        using PdfDocument document = PdfDocument.Open(file);
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // §11.6.4.3: the state's mask composites the paint, here as a group of that one object (§11.4.4 NOTE 5) with the paint's
        // alpha and blend mode; inside it the stencil's shape masks the pattern, painted with the group's initial alpha and mode.
        var image = new Matrix(100, 0, 0, 100, 72, 600);
        Assert.Equal(
            [
                "save",
                "group Transparency opacity 0.5 Multiply bbox [0 0 1 1] " + image + " softmask Alpha " + Matrix.Identity + " bbox [0 0 612 792]",
                "save",
                "softmask Alpha " + image + " shape bbox [0 0 1 1]",
                "transform " + image,
                "fill nonzero M 0 0 L 1 0 L 1 1 L 0 1 Z | shading Axial " + Matrix.Identity + " background",
                "restore",
                "end group",
                "restore",
            ],
            recorder.Operations);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_stencil_mask_in_a_pattern_that_cannot_be_painted_adds_nothing()
    {
        // The pattern has no shading (§8.7.4.1, Table 75): it is recorded as invalid and nothing is painted with it.
        byte[] file = ContentSamples.OnePage(
            Encoding.Latin1.GetBytes("/Pattern cs /P0 scn q 100 0 0 100 72 600 cm BI /W 1 /H 1 /IM true ID \u0000 EI Q"),
            "/Pattern << /P0 << /PatternType 2 >> >>");
        using PdfDocument document = PdfDocument.Open(file);
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        Assert.Empty(recorder.Operations);
    }

    [Theory]
    [InlineData("image-explicit-mask.pdf", "image 4x4 DeviceRgb bpc 8 mask 16x16")]
    [InlineData("image-smask.pdf", "image 4x4 DeviceRgb bpc 8 smask 2x8 DeviceGray bpc 8")]
    [InlineData("image-smask-matte.pdf", "image 2x2 DeviceRgb bpc 8 smask 2x2 DeviceGray bpc 8 matte 1 1 1")]
    [InlineData("image-color-key-mask.pdf", "image 4x4 DeviceRgb bpc 8 colorkey 250 255 0 5 0 5")]
    [InlineData("jpx-smask-in-data.pdf", "image 15x11 DeviceRgb bpc 8 smask 15x11 DeviceGray bpc 8")]
    public void A_masked_image_carries_its_mask_at_the_mask_s_own_resolution(string fileName, string expected)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(fileName));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // §8.9.6.3 and §11.6.5.2: a mask and its image both map onto the unit square, so the mask keeps its own size.
        Assert.Contains(expected, recorder.Operations);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void An_explicit_mask_keeps_its_own_samples()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("image-explicit-mask.pdf"));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // The 16 x 16 disc of radius 7 about (7.5, 7.5), sample 0 inside (§8.9.6.3: 0 shows the image with the default Decode).
        DisplayImageMask mask = Assert.Single(recorder.Images).Image.Mask!;
        Assert.False(mask.IsInverted);
        byte[] painted = Painted(mask);
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                bool inside = ((x - 7.5) * (x - 7.5)) + ((y - 7.5) * (y - 7.5)) <= 49;
                Assert.Equal(inside ? 255 : 0, painted[(y * 16) + x]);
            }
        }
    }

    [Fact]
    public void Opacity_in_JPEG_2000_data_is_the_image_s_soft_mask()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("jpx-smask-in-data.pdf"));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // SMaskInData 1 (§8.9.5.1 Table 87, §7.4.9): the codestream's opacity channel, not premultiplied, so no Matte.
        DisplayImage image = Assert.Single(recorder.Images).Image;
        DisplayImage alpha = image.SoftMask!;
        Assert.True(image.Matte.IsEmpty);
        Assert.Equal(
            Enumerable.Range(0, 11).SelectMany(y => Enumerable.Range(0, 15).Select(x => (byte)JpxSamples.Sample(x, y, 3, 8))),
            alpha.Samples.ToArray());
    }

    /// <summary>Returns 255 for each sample of the mask that paints and 0 for each that does not.</summary>
    private static byte[] Painted(DisplayImageMask mask)
    {
        byte[] painted = new byte[mask.Width * mask.Height];
        for (int y = 0; y < mask.Height; y++)
        {
            XRay.Pdf.Images.ImageRows.ImageMask(mask.GetRow(y), mask.Width, mask.IsInverted, painted.AsSpan(y * mask.Width, mask.Width));
        }

        return painted;
    }

    /// <summary>A 2 x 2 8-bit DeviceGray checkerboard image XObject (black top left), its data compressed when a filter is named.</summary>
    internal static string Checkerboard(string entries = "")
    {
        byte[] samples = [0, 255, 255, 0];
        if (entries.Contains("FlateDecode", StringComparison.Ordinal))
        {
            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal))
            {
                zlib.Write(samples);
            }

            samples = compressed.ToArray();
        }

        return ContentSamples.Stream(
            Encoding.Latin1.GetString(samples),
            "/Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceGray /BitsPerComponent 8 " + entries);
    }

    /// <summary>FlateDecode that counts how often it runs.</summary>
    private sealed class CountingFlateFilter : IStreamFilter
    {
        private readonly FlateDecodeFilter _inner = new();
        private int _calls;

        public int Calls => _calls;

        public CosName Name => _inner.Name;

        public void Decode(ReadOnlyMemory<byte> encoded, IBufferWriter<byte> output, FilterContext context)
        {
            Interlocked.Increment(ref _calls);
            _inner.Decode(encoded, output, context);
        }
    }
}
