using System.Text;
using System.Xml.Linq;
using XRay.Pdf.GoldenImages;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// <see cref="SvgBackend"/> call by call: each display-list operation written as the SVG element the issue maps it to. Pages
/// are 612 x 792 points, so the SVG's y is 792 minus the PDF's.
/// </summary>
public sealed class SvgBackendTests
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";

    [Fact]
    public void An_empty_page_is_a_valid_svg_with_the_page_viewbox()
    {
        XElement root = Write("");

        Assert.Equal(Svg + "svg", root.Name);
        Assert.Equal("0 0 612 792", (string?)root.Attribute("viewBox"));
        Assert.Equal("612", (string?)root.Attribute("width"));
        XElement background = Assert.Single(root.Elements());
        Assert.Equal("#fff", (string?)background.Attribute("fill"));
    }

    [Fact]
    public void A_transparent_background_writes_no_page_rectangle()
    {
        XElement root = Write("", options: new SvgOptions().WithTransparentBackground(true));

        Assert.Empty(root.Elements());
    }

    [Fact]
    public void A_fill_is_a_path_in_svg_units_with_its_colour()
    {
        XElement path = Single(Write("1 0 0 rg 10 20 100 50 re f"), "path");

        Assert.Equal("#ff0000", (string?)path.Attribute("fill"));
        Assert.Equal("M10 772h100v-50h-100z", (string?)path.Attribute("d"));
        Assert.Null(path.Attribute("fill-rule"));
        Assert.Null(path.Attribute("transform"));
    }

    [Fact]
    public void An_even_odd_fill_sets_the_fill_rule()
    {
        XElement path = Single(Write("0 g 10 20 100 50 re 20 30 10 10 re f*"), "path");

        Assert.Equal("evenodd", (string?)path.Attribute("fill-rule"));
        Assert.Equal("#000000", (string?)path.Attribute("fill"));
    }

    [Fact]
    public void Curves_are_relative_cubic_commands()
    {
        XElement path = Single(Write("0 g 10 10 m 20 30 40 30 50 10 c f"), "path");

        Assert.Equal("M10 782c10-20 30-20 40 0", (string?)path.Attribute("d"));
    }

    [Fact]
    public void A_stroke_is_a_path_under_the_ctm_with_every_line_parameter()
    {
        XElement path = Single(Write("0 0 1 RG 5 w 1 J 2 j [3 2] 1 d 10 10 m 100 100 l S"), "path");

        Assert.Equal("matrix(1 0 0 -1 0 792)", (string?)path.Attribute("transform"));
        Assert.Equal("M10 10l90 90", (string?)path.Attribute("d"));
        Assert.Equal("none", (string?)path.Attribute("fill"));
        Assert.Equal("#0000ff", (string?)path.Attribute("stroke"));
        Assert.Equal("5", (string?)path.Attribute("stroke-width"));
        Assert.Equal("round", (string?)path.Attribute("stroke-linecap"));
        Assert.Equal("bevel", (string?)path.Attribute("stroke-linejoin"));
        Assert.Equal("3 2", (string?)path.Attribute("stroke-dasharray"));
        Assert.Equal("1", (string?)path.Attribute("stroke-dashoffset"));
    }

    [Fact]
    public void A_miter_join_writes_the_miter_limit()
    {
        XElement path = Single(Write("0 G 2 w 7 M 10 10 m 100 100 l 200 10 l S"), "path");

        Assert.Equal("7", (string?)path.Attribute("stroke-miterlimit"));
        Assert.Null(path.Attribute("stroke-linejoin"));
    }

    [Fact]
    public void The_thinnest_line_is_one_pixel_whatever_the_transform()
    {
        XElement path = Single(Write("0 G 0 w 10 10 m 100 100 l S"), "path");

        Assert.Equal("1", (string?)path.Attribute("stroke-width"));
        Assert.Equal("non-scaling-stroke", (string?)path.Attribute("vector-effect"));
    }

    [Fact]
    public void A_stroke_under_a_scaled_ctm_keeps_its_user_space_width()
    {
        XElement path = Single(Write("0 G 2 0 0 1 0 0 cm 3 w 10 10 m 100 100 l S"), "path");

        Assert.Equal("matrix(2 0 0 -1 0 792)", (string?)path.Attribute("transform"));
        Assert.Equal("3", (string?)path.Attribute("stroke-width"));
    }

    [Fact]
    public void A_clip_is_a_clip_path_the_following_paints_reference()
    {
        XElement root = Write("10 10 100 100 re W n 0 g 0 0 612 792 re f");

        XElement clip = Single(root, "clipPath");
        string id = (string)clip.Attribute("id")!;
        XElement path = Assert.Single(root.Elements(Svg + "path"));
        Assert.Equal($"url(#{id})", (string?)path.Attribute("clip-path"));
        Assert.Equal("M10 782h100v-100h-100z", (string?)clip.Element(Svg + "path")!.Attribute("d"));
    }

    [Fact]
    public void A_nested_clip_chains_to_its_parent()
    {
        XElement root = Write("10 10 100 100 re W n 20 20 50 50 re W* n 0 g 0 0 612 792 re f");

        XElement[] clips = [.. root.Descendants(Svg + "clipPath")];
        Assert.Equal(2, clips.Length);
        Assert.Equal($"url(#{(string)clips[0].Attribute("id")!})", (string?)clips[1].Attribute("clip-path"));
        Assert.Equal("evenodd", (string?)clips[1].Element(Svg + "path")!.Attribute("clip-rule"));
    }

    [Fact]
    public void Equal_clips_are_written_once()
    {
        XElement root = Write("q 10 10 100 100 re W n 0 g 0 0 50 50 re f Q q 10 10 100 100 re W n 1 g 0 0 60 60 re f Q");

        Assert.Single(root.Descendants(Svg + "clipPath"));
        XElement[] paths = [.. root.Elements(Svg + "path")];
        Assert.Equal(2, paths.Length);
        Assert.Equal((string?)paths[0].Attribute("clip-path"), (string?)paths[1].Attribute("clip-path"));
    }

    [Fact]
    public void Restoring_the_state_drops_the_clip()
    {
        XElement root = Write("q 10 10 100 100 re W n Q 0 g 0 0 50 50 re f");

        XElement path = Assert.Single(root.Elements(Svg + "path"));
        Assert.Null(path.Attribute("clip-path"));
    }

    [Fact]
    public void A_stroke_under_a_clip_is_wrapped_so_the_clip_stays_in_svg_units()
    {
        XElement root = Write("10 10 100 100 re W n 0 G 10 10 m 100 100 l S");

        XElement group = Assert.Single(root.Elements(Svg + "g"));
        Assert.NotNull(group.Attribute("clip-path"));
        Assert.NotNull(Assert.Single(group.Elements(Svg + "path")).Attribute("transform"));
    }

    [Fact]
    public void Constant_alpha_and_blend_mode_become_opacities_and_mix_blend_mode()
    {
        XElement root = Write("/G gs 0 g 10 10 100 100 re f", "/ExtGState << /G << /ca 0.5 /CA 0.25 /BM /Multiply >> >>");

        XElement path = Single(root, "path");
        Assert.Equal("0.5", (string?)path.Attribute("fill-opacity"));
        Assert.Equal("mix-blend-mode:multiply", (string?)path.Attribute("style"));
    }

    [Theory]
    [InlineData("Screen", "screen")]
    [InlineData("ColorDodge", "color-dodge")]
    [InlineData("HardLight", "hard-light")]
    [InlineData("Luminosity", "luminosity")]
    public void Every_pdf_blend_mode_has_its_css_keyword(string mode, string css)
    {
        XElement path = Single(Write("/G gs 0 g 10 10 100 100 re f", $"/ExtGState << /G << /BM /{mode} >> >>"), "path");

        Assert.Equal($"mix-blend-mode:{css}", (string?)path.Attribute("style"));
    }

    [Fact]
    public void Overprint_is_ignored()
    {
        XElement path = Single(Write("/G gs 0 g 10 10 100 100 re f", "/ExtGState << /G << /OP true /op true /OPM 1 >> >>"), "path");

        Assert.Null(path.Attribute("style"));
    }

    [Fact]
    public void Cmyk_colours_convert_to_srgb()
    {
        XElement path = Single(Write("0 0 0 1 k 10 10 100 100 re f"), "path");

        Assert.Matches("^#[0-9a-f]{6}$", (string)path.Attribute("fill")!);
        Assert.NotEqual("#ffffff", (string?)path.Attribute("fill"));
    }

    [Fact]
    public void Precision_sets_the_decimals_of_coordinates()
    {
        XElement fine = Single(Write("0 g 10.123456 20 m 30 40 l 50 20 l f"), "path");
        XElement coarse = Single(Write("0 g 10.123456 20 m 30 40 l 50 20 l f", options: new SvgOptions().WithPrecision(1)), "path");

        Assert.StartsWith("M10.123 772", (string?)fine.Attribute("d"), StringComparison.Ordinal);
        Assert.StartsWith("M10.1 772", (string?)coarse.Attribute("d"), StringComparison.Ordinal);
    }

    [Fact]
    public void Glyphs_share_their_outline_through_use()
    {
        XElement root = WriteCorpus("text-standard14.pdf");

        XElement[] uses = [.. root.Descendants(Svg + "use").Where(use => ((string?)use.Attribute("href"))?.StartsWith("#g", StringComparison.Ordinal) == true)];
        Assert.NotEmpty(uses);
        int outlines = root.Descendants(Svg + "path").Count(path => ((string?)path.Attribute("id"))?.StartsWith('g') == true);
        Assert.True(outlines < uses.Length, $"{outlines} outlines for {uses.Length} glyphs: repeated glyphs must share theirs.");
        Assert.All(uses, use => Assert.StartsWith("matrix(", (string?)use.Attribute("transform"), StringComparison.Ordinal));
    }

    [Fact]
    public void Selectable_text_adds_invisible_text_over_the_glyphs()
    {
        XElement plain = WriteCorpus("text-standard14.pdf");
        XElement selectable = WriteCorpus("text-standard14.pdf", options: new SvgOptions().WithText(SvgTextMode.PathsWithSelectableText));

        Assert.Empty(plain.Descendants(Svg + "text"));
        XElement[] lines = [.. selectable.Descendants(Svg + "text")];
        Assert.NotEmpty(lines);
        Assert.Equal("0", (string?)lines[0].Parent!.Attribute("fill-opacity"));
        Assert.Contains(lines, line => line.Value.Trim().Length > 3);
    }

    [Fact]
    public void An_image_is_a_png_data_uri_placed_on_the_unit_square()
    {
        XElement root = WriteCorpus("image-smask.pdf");

        XElement image = root.Descendants(Svg + "image").First();
        Assert.StartsWith("data:image/png;base64,", (string?)image.Attribute("href"), StringComparison.Ordinal);
        Assert.Equal("1", (string?)image.Attribute("width"));
        XElement use = root.Descendants(Svg + "use").First(element => (string?)element.Attribute("href") == "#" + (string?)image.Attribute("id"));
        Assert.StartsWith("matrix(", (string?)use.Attribute("transform"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_baseline_jpeg_is_passed_through()
    {
        XElement image = WriteCorpus("dct-baseline.pdf").Descendants(Svg + "image").First();

        Assert.StartsWith("data:image/jpeg;base64,/9j/", (string?)image.Attribute("href"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_stencil_mask_is_an_image_in_the_fill_colour()
    {
        XElement image = WriteCorpus("image-stencil-mask.pdf").Descendants(Svg + "image").First();

        Assert.StartsWith("data:image/png;base64,", (string?)image.Attribute("href"), StringComparison.Ordinal);
    }

    [Fact]
    public void Images_go_to_the_sink_when_not_embedded()
    {
        var files = new Dictionary<string, MemoryStream>();
        SvgOptions options = new SvgOptions().WithImageSink(
            (number, extension) => files[$"{number}.{extension}"] = new MemoryStream(),
            (number, extension) => $"images/{number}.{extension}");

        XElement image = WriteCorpus("image-smask.pdf", options: options).Descendants(Svg + "image").First();

        Assert.Equal("images/0.png", (string?)image.Attribute("href"));
        Assert.True(files["0.png"].ToArray().AsSpan().StartsWith((byte[])[0x89, (byte)'P', (byte)'N', (byte)'G']));
    }

    [Fact]
    public void Images_are_left_out_when_neither_embedded_nor_sunk()
    {
        XElement root = WriteCorpus("image-smask.pdf", options: new SvgOptions().WithEmbeddedImages(false));

        Assert.Empty(root.Descendants(Svg + "image"));
    }

    [Fact]
    public void An_axial_shading_is_a_linear_gradient()
    {
        XElement root = WriteCorpus("shading-type2-axial.pdf", out SvgBackendDiagnostics diagnostics);

        XElement gradient = root.Descendants(Svg + "linearGradient").First();
        Assert.Equal("userSpaceOnUse", (string?)gradient.Attribute("gradientUnits"));
        Assert.InRange(gradient.Elements(Svg + "stop").Count(), 2, 66);
        Assert.Contains(root.Descendants(), element => (string?)element.Attribute("fill") == $"url(#{(string)gradient.Attribute("id")!})");
        Assert.False(diagnostics.Rasterized);
    }

    [Fact]
    public void A_radial_shading_is_a_radial_gradient()
    {
        XElement gradient = WriteCorpus("shading-radial-cases.pdf").Descendants(Svg + "radialGradient").First();

        Assert.NotNull(gradient.Attribute("fr"));
        Assert.NotNull(gradient.Attribute("gradientTransform"));
    }

    [Theory]
    [InlineData("shading-type4-freeform.pdf")]
    [InlineData("shading-type1-function.pdf")]
    [InlineData("pattern-tiling-colored.pdf")]
    public void What_svg_cannot_express_is_rasterized_and_reported(string fileName)
    {
        XElement root = WriteCorpus(fileName, out SvgBackendDiagnostics diagnostics);

        Assert.Contains(root.Descendants(Svg + "image"), image => (string?)image.Attribute("x") is not null);
        Assert.True(diagnostics.Rasterized);
    }

    [Fact]
    public void Soft_masks_are_masks_the_paints_reference()
    {
        XElement root = WriteCorpus("transparency-soft-masks.pdf");

        XElement[] masks = [.. root.Descendants(Svg + "mask")];
        Assert.NotEmpty(masks);
        Assert.Contains(root.Descendants(), element => ((string?)element.Attribute("mask"))?.StartsWith("url(#m", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void Isolated_groups_are_isolated_svg_groups()
    {
        XElement root = WriteCorpus("transparency-groups.pdf");

        Assert.Contains(root.Descendants(Svg + "g"), group => ((string?)group.Attribute("style"))?.Contains("isolation:isolate", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void Annotations_follow_the_layers()
    {
        string all = WriteCorpus("annotations-appearance.pdf").ToString();
        string content = WriteCorpus("annotations-appearance.pdf", options: new SvgOptions().WithLayers(DisplayLayers.Content)).ToString();

        Assert.True(all.Length > content.Length);
    }

    [Fact]
    public void A_rotated_page_swaps_its_size()
    {
        using PdfDocument document = GoldenCorpus.Open("page-rotation.pdf");
        for (int i = 0; i < document.Pages.Count; i++)
        {
            PdfPage page = document.Pages[i];
            XElement root = Save(page, new SvgOptions());
            PixelSize size = new RenderOptions().GetPixelSize(page);
            Assert.Equal(size.Width, Math.Ceiling(double.Parse((string)root.Attribute("width")!, System.Globalization.CultureInfo.InvariantCulture)));
            Assert.Equal(size.Height, Math.Ceiling(double.Parse((string)root.Attribute("height")!, System.Globalization.CultureInfo.InvariantCulture)));
        }
    }

    [Fact]
    public void The_backend_replays_a_list_into_a_writer()
    {
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.ASCII.GetBytes("0 g 0 0 10 10 re f")));
        var text = new StringWriter();
        using (var backend = new SvgBackend(text, document, new PdfRectangle(0, 0, 100, 100)))
        {
            document.Pages[0].CreateDisplayList().Replay(backend);
            backend.Complete();
        }

        XElement path = Single(XElement.Parse(text.ToString()), "path");
        Assert.Equal("M0 100h10v-10h-10z", (string?)path.Attribute("d"));
    }

    [Fact]
    public void Saving_to_a_file_writes_the_same_document()
    {
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.ASCII.GetBytes("0 g 0 0 10 10 re f")));
        string path = Path.Combine(Path.GetTempPath(), $"svg-backend-{Guid.NewGuid():N}.svg");
        try
        {
            document.Pages[0].SaveSvg(path);
            using var stream = new MemoryStream();
            document.Pages[0].SaveSvg(stream);
            Assert.Equal(stream.ToArray(), File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [MemberData(nameof(GoldenCorpus.Pages), MemberType = typeof(GoldenCorpus))]
    public void Every_corpus_page_is_well_formed_svg(string fileName, int page)
    {
        using PdfDocument document = GoldenCorpus.Open(fileName);
        XElement root = Save(document.Pages[page], new SvgOptions().WithText(SvgTextMode.PathsWithSelectableText));

        Assert.Equal(Svg + "svg", root.Name);
        HashSet<string> ids = [.. root.Descendants().Select(element => (string?)element.Attribute("id")).OfType<string>()];
        foreach (XAttribute reference in root.Descendants().Attributes().Where(attribute => attribute.Value.StartsWith("url(#", StringComparison.Ordinal)))
        {
            Assert.Contains(reference.Value[5..^1], ids);
        }

        foreach (XAttribute reference in root.Descendants().Attributes("href").Where(attribute => attribute.Value.StartsWith('#')))
        {
            Assert.Contains(reference.Value[1..], ids);
        }
    }

    [Fact]
    public void An_svg_export_runs_no_more_nested_content_than_its_options_allow()
    {
        // ISO 32000-2 §8.10.1: a limit of 10 runs of the form writes 10 of its 100 bars, with one diagnostic; the default
        // writes all of them, in the same document right after.
        using PdfDocument document = PdfDocument.Open(ContentSamples.RepeatedForm());
        SvgOptions limited = new SvgOptions().WithTransparentBackground(true).WithMaxNestedContentLength(10 * ContentSamples.RepeatedFormRunCost);

        XElement bounded = Save(document.Pages[0], limited);
        XElement all = Save(document.Pages[0], new SvgOptions().WithTransparentBackground(true));

        // Each run writes the same elements (the bar and the clip of the form's BBox).
        int perRun = all.Descendants(Svg + "path").Count() / 100;
        Assert.InRange(perRun, 1, 2);
        Assert.Equal(100 * perRun, all.Descendants(Svg + "path").Count());
        Assert.Equal(10 * perRun, bounded.Descendants(Svg + "path").Count());
        Assert.Single(document.Diagnostics, static diagnostic => diagnostic.Code == "ContentNestedLengthExceeded");
        Assert.Equal(Content.ContentOptions.DefaultMaxNestedContentLength, new SvgOptions().MaxNestedContentLength);
        Assert.Throws<ArgumentOutOfRangeException>(() => new SvgOptions().WithMaxNestedContentLength(0));
    }

    private static XElement Single(XElement root, string name) => Assert.Single(root.Descendants(Svg + name));

    private static XElement Write(string content, string resources = "", SvgOptions? options = null)
    {
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.ASCII.GetBytes(content), resources));
        return Save(document.Pages[0], options ?? new SvgOptions());
    }

    private static XElement WriteCorpus(string fileName, SvgOptions? options = null) => WriteCorpus(fileName, out _, options);

    private static XElement WriteCorpus(string fileName, out SvgBackendDiagnostics diagnostics, SvgOptions? options = null)
    {
        using PdfDocument document = GoldenCorpus.Open(fileName);
        XElement root = Save(document.Pages[0], options ?? new SvgOptions());
        diagnostics = new SvgBackendDiagnostics(document.Diagnostics.Any(diagnostic => diagnostic.Code == SvgBackend.RasterFallbackCode));
        return root;
    }

    private static XElement Save(PdfPage page, SvgOptions options)
    {
        using var stream = new MemoryStream();
        page.SaveSvg(stream, options);
        return XElement.Parse(Encoding.UTF8.GetString(stream.ToArray()));
    }

    private readonly record struct SvgBackendDiagnostics(bool Rasterized);
}
