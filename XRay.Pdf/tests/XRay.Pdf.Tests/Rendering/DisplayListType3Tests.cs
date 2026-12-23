using System.Buffers;
using System.Text;
using XRay.Pdf.Filters;
using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.Rendering;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Rendering;

/// <summary>
/// Type 3 glyphs in the display list (ISO 32000-2 §9.6.4, Tables 110 and 111; ADR 0006): each glyph's description paints in glyph
/// space under FontMatrix × text space × CTM, a <c>d1</c> glyph in the colours of the text it is shown with and a <c>d0</c> glyph in
/// its own, built once per font and code and replayed at every show.
/// </summary>
public sealed class DisplayListType3Tests
{
    private static readonly CosName Contents = new("Contents");

    [Fact]
    public void Each_glyph_paints_its_description_in_glyph_space_a_d1_glyph_in_the_text_colour_and_a_d0_glyph_in_its_own()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("text-type3.pdf"));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // 0 0 1 rg BT /T3a 24 Tf 72 700 Td (abc) Tj: glyph space maps to user space by FontMatrix 0.001 x 24 pt, from x = 72, 96, 120.
        // a (d1): its square and its font's form /Fm0 (clipped to the form's BBox) in the text's blue, their own colours ignored;
        // b (d0): a red triangle; c (d1): an 8x1 image mask over the 750-unit box in blue, its gray image ignored.
        const string blue = " | DeviceRgb 0 0 1";
        string[] expected =
        [
            $"transform {Glyph(72, 700)}",
            $"fill nonzero M 0 0 L 750 0 L 750 750 L 0 750 Z{blue}",
            "save",
            "clip nonzero M 0 0 L 750 0 L 750 750 L 0 750 Z",
            $"fill nonzero M 100 100 L 300 100 L 300 300 L 100 300 Z{blue}",
            "restore",
            $"transform {Glyph(96, 700)}",
            "fill nonzero M 0 0 L 375 750 L 750 0 | DeviceRgb 1 0 0",
            "save",
            $"transform {new Matrix(18, 0, 0, 18, 120, 700)}",
            $"imagemask 8x1{blue}",
            "restore",
        ];
        Assert.Equal(expected, recorder.Operations.Take(expected.Length));

        // The page's own /Fm0 (a black page-sized square) is never found from inside a glyph.
        Assert.DoesNotContain(recorder.Operations, line => line.Contains("612", StringComparison.Ordinal) || line.EndsWith("DeviceGray 0", StringComparison.Ordinal));

        static Matrix Glyph(double x, double y) => new(0.024, 0, 0, 0.024, x, y);
    }

    [Fact]
    public void A_d1_glyph_takes_the_colours_of_each_show_and_a_d0_glyph_keeps_its_own()
    {
        using PdfDocument document = OpenWithContent(
            "text-type3.pdf", "BT /T3a 24 Tf 72 700 Td 0 0 1 rg (ab) Tj 0 1 0 rg (ab) Tj ET");
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // a (d1) is blue, then green, both times with its form; b (d0) is red both times (Table 111).
        Assert.Equal(
            ["DeviceRgb 0 0 1", "DeviceRgb 0 0 1", "DeviceRgb 1 0 0", "DeviceRgb 0 1 0", "DeviceRgb 0 1 0", "DeviceRgb 1 0 0"],
            recorder.Fills.Select(static fill => $"{fill.ColorSpace.Family} {string.Join(' ', fill.Components)}"));
        Assert.Equal(
            [Glyph(72), Glyph(96), Glyph(120), Glyph(144)],
            recorder.Operations.Where(static line => line.StartsWith("transform", StringComparison.Ordinal)).Select(static line => line[10..]));

        static string Glyph(double x) => new Matrix(0.024, 0, 0, 0.024, x, 700).ToString();
    }

    [Fact]
    public void A_d1_glyph_shown_a_thousand_times_runs_its_description_once()
    {
        var hex = new CountingFilter(new AsciiHexDecodeFilter());
        string shows = string.Concat(Enumerable.Repeat("(c) Tj ", 1000));
        using PdfDocument document = OpenWithContent(
            "text-type3.pdf", "0 0 1 rg BT /T3a 24 Tf 72 700 Td " + shows + "ET", new PdfOptions().UseFilter(hex));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // c's inline image mask is decoded where its description runs: once; every show paints it, each 24 points further on.
        Assert.Equal(1, hex.Calls);
        Assert.Equal(1000, recorder.ImageMasks.Count);
        string[] transforms = [.. recorder.Operations.Where(static line => line.StartsWith("transform", StringComparison.Ordinal))];
        Assert.Equal(1000, transforms.Length);
        Assert.Equal($"transform {new Matrix(18, 0, 0, 18, 72 + (999 * 24), 700)}", transforms[^1]);
    }

    [Fact]
    public void Glyphs_in_rendering_modes_3_and_7_paint_nothing_but_advance()
    {
        using PdfDocument document = OpenWithContent(
            "text-type3.pdf", "0 0 1 rg BT /T3a 24 Tf 72 700 Td 3 Tr (a) Tj 7 Tr (a) Tj 0 Tr (b) Tj ET");
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        Assert.Equal(
            [$"transform {new Matrix(0.024, 0, 0, 0.024, 120, 700)}", "fill nonzero M 0 0 L 375 750 L 750 0 | DeviceRgb 1 0 0"],
            recorder.Operations);
    }

    [Fact]
    public void A_glyph_that_would_run_inside_itself_paints_the_rest_and_records_the_recursion()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("text-type3-recursive.pdf"));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // (arn) at 24 pt from 72: a's square; r (d0) shows (ar) in its own glyph space, so a again at 1/1000 x 24 x 0.024 scale and
        // no r inside r; n (no d0 or d1, run as d0) a 500-unit square. Every square is in the initial black.
        const string square = "fill nonzero M 0 0 L 1000 0 L 1000 1000 L 0 1000 Z | DeviceGray 0";
        Assert.Equal(
            [
                $"transform {new Matrix(0.024, 0, 0, 0.024, 72, 700)}",
                square,
                $"transform {new Matrix(0.024 * 0.024, 0, 0, 0.024 * 0.024, 96, 700)}",
                square,
                $"transform {new Matrix(0.024, 0, 0, 0.024, 120, 700)}",
                "fill nonzero M 0 0 L 500 0 L 500 500 L 0 500 Z | DeviceGray 0",
            ],
            recorder.Operations);
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == "ContentType3GlyphRecursion");
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == "ContentType3GlyphMetricsMissing");
    }

    [Fact]
    public void A_glyph_reused_under_another_inherited_state_is_built_again_for_it()
    {
        using PdfDocument document = OpenWithContent(
            "text-type3.pdf", "BT /T3a 24 Tf 72 700 Td 2 w (a) Tj 4 w (a) Tj 2 w (a) Tj ET");
        PdfType3Font font = Assert.IsType<PdfType3Font>(document.Pages[0].GetFont("T3a"));
        font.GetCharProc(97)!.EncodedData = Encoding.ASCII.GetBytes("1000 0 0 0 750 750 d1 0 0 750 750 re S");
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // §9.6.4: aside from the CTM the description inherits the state of the text, so the strokes take the line width of each show.
        Assert.Equal(
            ["2", "4", "2"],
            recorder.Operations.Where(static line => line.StartsWith("stroke", StringComparison.Ordinal)).Select(static line => line.Split(' ')[1]));
    }

    [Fact]
    public void A_list_built_after_a_glyph_description_is_edited_paints_the_edited_glyph()
    {
        using PdfDocument document = OpenWithContent("text-type3.pdf", "BT /T3a 24 Tf 72 700 Td (aa) Tj ET");
        document.Pages[0].CreateDisplayList().Replay(new RecordingBackend());
        PdfType3Font font = Assert.IsType<PdfType3Font>(document.Pages[0].GetFont("T3a"));
        font.GetCharProc(97)!.EncodedData = Encoding.ASCII.GetBytes("1000 0 d0 0 0 500 500 re f");
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        Assert.Equal(
            ["fill nonzero M 0 0 L 500 0 L 500 500 L 0 500 Z | DeviceGray 0", "fill nonzero M 0 0 L 500 0 L 500 500 L 0 500 Z | DeviceGray 0"],
            recorder.Operations.Where(static line => line.StartsWith("fill", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_glyph_shown_again_after_the_backend_changed_its_compositing_sets_the_alpha_of_its_show()
    {
        // #113: the glyph is built while the backend already holds ca 0.5, then shown again (same inherited state) after a paint at
        // ca 1 changed what the backend holds; its paint must set ca 0.5 again rather than inherit the backend's 1.
        using PdfDocument document = PdfDocument.Open(Type3Page(
            "/ExtGState << /G1 << /ca 0.5 >> /G2 << /ca 1 >> >>",
            "/G1 gs 0 0 1 1 re f BT /T3 10 Tf 10 10 Td (a) Tj ET /G2 gs 0 0 1 1 re f /G1 gs BT /T3 10 Tf 30 10 Td (a) Tj ET"));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        Assert.Equal(
            ["compositing 1 0.5 Normal", "fill", "fill", "compositing 1 1 Normal", "fill", "compositing 1 0.5 Normal", "fill"],
            recorder.Operations.Where(static line => line.StartsWith("compositing", StringComparison.Ordinal) || line.StartsWith("fill", StringComparison.Ordinal))
                .Select(static line => line.StartsWith("fill", StringComparison.Ordinal) ? "fill" : line));

        // The glyph's own save and restore are dropped: the compositing it sets is tracked like the transform.
        Assert.DoesNotContain("save", recorder.Operations);
    }

    [Fact]
    public void A_glyph_shown_in_a_tiling_cell_is_placed_in_pattern_space_at_every_show()
    {
        // #112: a cell records in pattern space (here [2 0 0 2 10 10] from the page). The glyph is built at its first show and
        // copied to the second; both must land where the same text lands on a page of its own: x = 10 and 16, scale 0.01.
        using PdfDocument document = PdfDocument.Open(Type3Page(
            "/Pattern << /P0 7 0 R >>",
            "/Pattern cs /P0 scn 0 0 300 300 re f",
            ContentSamples.Stream(
                "BT /T3 10 Tf 10 10 Td (aa) Tj ET",
                "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 100 100] /XStep 100 /YStep 100 /Matrix [2 0 0 2 10 10] /Resources << /Font << /T3 5 0 R >> >>")));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        var cell = new RecordingBackend();
        Assert.Single(recorder.Tilings).Cell.Replay(cell);
        double[][] transforms = [.. cell.Operations.Where(static line => line.StartsWith("transform", StringComparison.Ordinal)).Select(Numbers)];
        Assert.Equal(2, transforms.Length);
        double[][] expected = [[0.01, 0, 0, 0.01, 10, 10], [0.01, 0, 0, 0.01, 16, 10]];
        for (int show = 0; show < 2; show++)
        {
            for (int k = 0; k < 6; k++)
            {
                Assert.Equal(expected[show][k], transforms[show][k], 1e-9);
            }
        }

        static double[] Numbers(string line) =>
            [.. line[(line.IndexOf('[', StringComparison.Ordinal) + 1)..line.IndexOf(']', StringComparison.Ordinal)]
                .Split(' ').Select(static n => double.Parse(n, System.Globalization.CultureInfo.InvariantCulture))];
    }

    [Fact]
    public void A_glyph_built_where_its_description_was_not_running_is_not_replayed_inside_that_description()
    {
        // Fuzz finding (rasterize-page, fourth 1.1.0-rc.1 run): fonts F1 to F16 share one description, a square that shows (aa) in
        // the next font. Running it in place, the inner show is refused (the description is already running), so each top-level
        // show paints one square. F16 is shown first, then F15 and so on: F(i)'s description used to replay F(i+1)'s sub-list
        // twice, built at the top where the guard had nothing to refuse, so F1 held 2^16 - 1 squares and the list about 2^17.
        const int fonts = 16;
        using PdfDocument document = PdfDocument.Open(SharedDescriptionPage(fonts));
        var recorder = new RecordingBackend();

        DisplayList list = document.Pages[0].CreateDisplayList();
        list.Replay(recorder);

        Assert.Equal(fonts, recorder.Fills.Count);
        Assert.True(list.OperationCount < 10 * fonts, $"{list.OperationCount} operations");
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == "ContentType3GlyphRecursion");
    }

    [Fact]
    public void A_glyph_built_where_a_stream_it_runs_was_refused_is_built_again_where_that_stream_runs()
    {
        // The glyph's description paints a square and the form /Fm, and /Fm shows the glyph. Built inside /Fm, the description
        // cannot run /Fm (it is running): a square. Shown at the top of the page, running it in place runs /Fm (its rectangle, the
        // glyph inside it refused): the sub-list built inside /Fm must not stand in for that.
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(
            "/Fm Do BT /T3 10 Tf 100 100 Td (a) Tj ET"u8.ToArray(),
            "/Font << /T3 5 0 R >> /XObject << /Fm 7 0 R >>",
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 600 600] /FontMatrix [0.001 0 0 0.001 0 0] /CharProcs << /a 6 0 R >>"
                + " /Encoding << /Type /Encoding /Differences [97 /a] >> /FirstChar 97 /LastChar 97 /Widths [600] /Resources << /XObject << /Fm 7 0 R >> >> >>",
            ContentSamples.Stream("600 0 d0 0 0 600 600 re f /Fm Do"),
            ContentSamples.Stream(
                "0 0 10 10 re f BT /T3 10 Tf 0 0 Td (a) Tj ET",
                "/Type /XObject /Subtype /Form /BBox [0 0 1000 1000] /Resources << /Font << /T3 5 0 R >> >>")));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList().Replay(recorder);

        // Inside /Fm: its rectangle, then the glyph's square (/Fm refused). At the top: the glyph's square, then /Fm's rectangle
        // (the glyph inside it refused).
        Assert.Equal(
            ["M 0 0 L 10 0 L 10 10 L 0 10 Z", "M 0 0 L 600 0 L 600 600 L 0 600 Z", "M 0 0 L 600 0 L 600 600 L 0 600 Z", "M 0 0 L 10 0 L 10 10 L 0 10 Z"],
            recorder.Operations.Where(static line => line.StartsWith("fill", StringComparison.Ordinal))
                .Select(static line => line["fill nonzero ".Length..line.IndexOf(" |", StringComparison.Ordinal)]));
    }

    [Fact]
    public void A_replayed_glyph_charges_the_nested_content_its_description_ran()
    {
        // A cached glyph's replay stands for running its description again (§9.6.4), so it counts against the nested content a run
        // may execute (ContentOptions.MaxNestedContentLength) as running it would: its length plus 256 bytes. Otherwise a long
        // description shown a million times would build a list a million descriptions long from one run. Here 1,000 shows with room
        // for 100 runs of the 25-byte description: 100 squares, and the rest of the shows draw nothing.
        string description = "600 0 d0 0 0 600 600 re f";
        using PdfDocument document = PdfDocument.Open(Type3Page(string.Empty, "BT /T3 10 Tf (" + new string('a', 1000) + ") Tj ET"));
        var options = new XRay.Pdf.Content.ContentOptions().WithMaxNestedContentLength(100 * (description.Length + 256));
        var recorder = new RecordingBackend();

        document.Pages[0].CreateDisplayList(options).Replay(recorder);

        Assert.Equal(100, recorder.Operations.Count(static line => line.StartsWith("fill", StringComparison.Ordinal)));
        Assert.Contains(document.Diagnostics, static diagnostic => diagnostic.Code == "ContentNestedLengthExceeded");
    }

    /// <summary>
    /// A page showing <c>a</c> in Type 3 fonts <c>/F{fonts}</c> down to <c>/F1</c>, which share one d0 description (object 5): a
    /// 1000-unit square, then <c>(aa)</c> at 10 points in <c>/N</c>, the next font (the last font's <c>/N</c> is itself).
    /// </summary>
    private static byte[] SharedDescriptionPage(int fonts)
    {
        var content = new StringBuilder("BT ");
        for (int font = fonts; font >= 1; font--)
        {
            content.Append(System.Globalization.CultureInfo.InvariantCulture, $"/F{font} 10 Tf (a) Tj ");
        }

        content.Append("ET");
        string resources = "/Font << " + string.Concat(Enumerable.Range(1, fonts).Select(static font => $"/F{font} {font + 5} 0 R ")) + ">>";
        string[] objects =
        [
            ContentSamples.Stream("1000 0 d0 0 0 1000 1000 re f BT /N 10 Tf (aa) Tj ET"),
            .. Enumerable.Range(1, fonts).Select(font =>
                "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [0.001 0 0 0.001 0 0] /CharProcs << /a 5 0 R >>"
                + " /Encoding << /Type /Encoding /Differences [97 /a] >> /FirstChar 97 /LastChar 97 /Widths [1000]"
                + $" /Resources << /Font << /N {Math.Min(font + 1, fonts) + 5} 0 R >> >> >>"),
        ];
        return ContentSamples.OnePage(Encoding.ASCII.GetBytes(content.ToString()), resources, objects);
    }

    /// <summary>A page with Type 3 font <c>/T3</c> (object 5; FontMatrix 0.001, glyph <c>a</c> a d0 600-unit square, object 6) and more objects from 7.</summary>
    private static byte[] Type3Page(string resources, string content, params string[] objects) =>
        ContentSamples.OnePage(
            Encoding.ASCII.GetBytes(content),
            $"/Font << /T3 5 0 R >> {resources}",
            [
                "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 600 600] /FontMatrix [0.001 0 0 0.001 0 0] /CharProcs << /a 6 0 R >>"
                + " /Encoding << /Type /Encoding /Differences [97 /a] >> /FirstChar 97 /LastChar 97 /Widths [600] >>",
                ContentSamples.Stream("600 0 d0 0 0 600 600 re f"),
                .. objects,
            ]);

    private static PdfDocument OpenWithContent(string fileName, string content, PdfOptions? options = null)
    {
        PdfDocument document = new PdfEngine(options ?? new PdfOptions()).Open(Corpus.Bytes(fileName));
        document.Pages[0].Dictionary[Contents] = new CosStream(new CosDictionary(), Encoding.ASCII.GetBytes(content));
        return document;
    }

    private sealed class CountingFilter(IStreamFilter inner) : IStreamFilter
    {
        private int _calls;

        public int Calls => _calls;

        public CosName Name => inner.Name;

        public void Decode(ReadOnlyMemory<byte> encoded, IBufferWriter<byte> output, FilterContext context)
        {
            Interlocked.Increment(ref _calls);
            inner.Decode(encoded, output, context);
        }
    }
}
