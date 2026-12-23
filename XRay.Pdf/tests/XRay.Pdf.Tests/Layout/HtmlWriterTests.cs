using XRay.Pdf.Images;
using XRay.Pdf.Layout;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Layout;

/// <summary>
/// The layout tree written as semantic HTML: one test per node kind, table headers and spans, escaping and languages.
/// ISO 32000-2 §14.8.4 (the structure types), §14.8.4.8.3 (tables), §14.9.2 (languages), §14.9.3 (alternate descriptions); WHATWG HTML.
/// </summary>
public sealed class HtmlWriterTests
{
    private static readonly HtmlSaveOptions Plain = new HtmlSaveOptions().WithFragment(true).WithInlineEmphasis(false);

    [Fact]
    public void Headings_take_their_level_clamped_to_six_and_an_unnested_heading_is_level_one()
    {
        Element deep = new("H", new Run("Seventh level"));
        for (int level = 0; level < 7; level++)
        {
            deep = new Element("Sect", deep);
        }

        string html = Html(new Element("Document", new Element("H", new Run("The title")), new Element("H1", new Run("One")), new Element("H3", new Run("Three")), deep));

        Assert.StartsWith("<h1>The title</h1>\n<h1>One</h1>\n<h3>Three</h3>\n<section>\n<section>\n", html, StringComparison.Ordinal);
        Assert.Contains("<h6>Seventh level</h6>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Paragraphs_are_p_and_sections_are_section()
    {
        string html = Html(new Element(
            "Document",
            new Element("Sect", new Element("P", new Run("First paragraph.")), new Element("P", new Run("Second "), new Run("paragraph."))),
            new Element("P", new Run("Third."))));

        Assert.Equal("<section>\n<p>First paragraph.</p>\n<p>Second paragraph.</p>\n</section>\n<p>Third.</p>\n", html);
    }

    [Fact]
    public void Lists_are_ul_or_ol_without_their_labels_and_nest_inside_their_item()
    {
        string html = Html(new Element(
            "Document",
            new Element(
                "L",
                Item("1.", "First"),
                new Element("LI", new Element("Lbl", new Run("2.")), new Element("LBody", new Run("Second"), new Element(
                    "L",
                    Item("-", "Nested a"),
                    Item("-", "Nested b"))
                { Entries = "/A << /O /List /ListNumbering /Disc >>" })),
                Item("3.", "Third"))
            { Entries = "/A << /O /List /ListNumbering /Decimal >>" },
            new Element("L", Item("*", "Bullet")) { Entries = "/A << /O /List /ListNumbering /Unordered >>" }));

        Assert.Equal(
            "<ol>\n<li>First</li>\n<li>\n<p>Second</p>\n<ul>\n<li>Nested a</li>\n<li>Nested b</li>\n</ul>\n</li>\n<li>Third</li>\n</ol>\n"
            + "<ul>\n<li>Bullet</li>\n</ul>\n",
            html);
    }

    [Fact]
    public void An_ordered_list_takes_its_type_and_start_from_its_numbering_and_first_label()
    {
        string lettered = Html(new Element("Document", new Element("L", Item("c)", "Third letter"), Item("d)", "Fourth"))));
        string roman = Html(new Element("Document", new Element("L", Item("i.", "One")) { Entries = "/A << /O /List /ListNumbering /LowerRoman >>" }));
        string numbered = Html(new Element("Document", new Element("L", Item("4.", "Four"), Item("5.", "Five"))));

        Assert.StartsWith("<ol type=\"a\" start=\"3\">\n<li>Third letter</li>", lettered, StringComparison.Ordinal);
        Assert.StartsWith("<ol type=\"i\">\n<li>One</li>", roman, StringComparison.Ordinal);
        Assert.StartsWith("<ol start=\"4\">\n<li>Four</li>", numbered, StringComparison.Ordinal);
    }

    [Fact]
    public void A_description_list_is_dl_with_its_labels_as_terms()
    {
        string html = Html(new Element(
            "Document",
            new Element("L", Item("Term", "Its meaning"), Item("Other", "Another meaning")) { Entries = "/A << /O /List /ListNumbering /Description >>" }));

        Assert.Equal("<dl>\n<dt>Term</dt>\n<dd>Its meaning</dd>\n<dt>Other</dt>\n<dd>Another meaning</dd>\n</dl>\n", html);
    }

    [Fact]
    public void A_table_with_a_header_row_has_a_thead_of_column_headers()
    {
        string html = Html(new Element("Document", Table(
            Row(Cell("TH", "Name"), Cell("TH", "Qty")),
            Row(Cell("TD", "Apple"), Cell("TD", "3")))));

        Assert.Equal(
            "<table>\n<thead>\n<tr><th scope=\"col\">Name</th><th scope=\"col\">Qty</th></tr>\n</thead>\n"
            + "<tbody>\n<tr><td>Apple</td><td>3</td></tr>\n</tbody>\n</table>\n",
            html);
    }

    [Fact]
    public void Spans_are_rowspan_and_colspan_and_the_header_rows_they_cross_stay_in_the_thead()
    {
        string html = Html(new Element("Document", Table(
            Row(Cell("TH", "Name", "/A << /O /Table /RowSpan 2 >>"), Cell("TH", "Half", "/A << /O /Table /ColSpan 2 >>")),
            Row(Cell("TH", "Q1"), Cell("TH", "Q2")),
            Row(Cell("TH", "Alpha"), Cell("TD", "1"), Cell("TD", "2")))));

        Assert.Equal(
            "<table>\n<thead>\n<tr><th scope=\"col\" rowspan=\"2\">Name</th><th scope=\"col\" colspan=\"2\">Half</th></tr>\n"
            + "<tr><th scope=\"col\">Q1</th><th scope=\"col\">Q2</th></tr>\n</thead>\n"
            + "<tbody>\n<tr><th scope=\"row\">Alpha</th><td>1</td><td>2</td></tr>\n</tbody>\n</table>\n",
            html);
    }

    [Fact]
    public void A_table_without_a_header_row_has_no_thead()
    {
        string html = Html(new Element("Document", Table(Row(Cell("TD", "a"), Cell("TD", "b")))));

        Assert.Equal("<table>\n<tbody>\n<tr><td>a</td><td>b</td></tr>\n</tbody>\n</table>\n", html);
    }

    [Fact]
    public void A_cells_headers_attribute_names_the_ids_of_its_header_cells()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("layout-tagged.pdf"));

        string html = document.ExtractLayout().ToHtml(Plain);

        Assert.Contains("<th id=\"h2\" scope=\"col\" colspan=\"2\">First half</th>", html, StringComparison.Ordinal);
        Assert.Contains("<th id=\"h1\" scope=\"col\">Q1</th>", html, StringComparison.Ordinal);
        Assert.Contains("<td headers=\"h1 h2\">1</td><td headers=\"h3 h2\">2</td>", html, StringComparison.Ordinal);
        Assert.Contains("<td></td><td headers=\"h3\">4</td>", html, StringComparison.Ordinal);
        Assert.Empty(HtmlConformance.Check(html, fragment: true));
    }

    [Fact]
    public void A_table_split_over_pages_is_one_table()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("layout-tables.pdf"));

        string html = document.ExtractLayout().ToHtml(Plain);

        int first = html.IndexOf(">Part 01</td>", StringComparison.Ordinal);
        int last = html.IndexOf(">Part 12</td>", StringComparison.Ordinal);
        Assert.True(first > 0 && last > first, html);
        Assert.DoesNotContain("</table>", html[first..last], StringComparison.Ordinal);
        Assert.Equal(1, html.Split(" scope=\"col\">Item</th>").Length - 1);
        Assert.Empty(HtmlConformance.Check(html, fragment: true));
    }

    [Fact]
    public void A_figure_without_an_image_it_can_write_is_its_alternate_description_with_its_caption()
    {
        string html = Html(new Element(
            "Document",
            new Element("Figure", new Element("Caption", new Run("Figure 1. Sales"))) { Entries = "/Alt (A bar chart <Q1>)" }));

        Assert.Equal("<figure>\n<p>A bar chart &lt;Q1&gt;</p>\n<figcaption>Figure 1. Sales</figcaption>\n</figure>\n", html);
    }

    [Fact]
    public void A_single_upright_jpeg_is_passed_through_as_an_embedded_image()
    {
        byte[] jpeg = BaselineJpeg();
        using PdfDocument document = PdfDocument.Open(FigureSamples.Image(FigureSamples.ImageObject(jpeg, "/Width 45 /Height 29 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode")));

        string html = document.ExtractHtml(Plain);

        string expected = $"<figure>\n<img src=\"data:image/jpeg;base64,{Convert.ToBase64String(jpeg)}\" alt=\"A photo\" width=\"160\" height=\"120\">\n"
            + "<figcaption>Figure 1. A sample.</figcaption>\n</figure>\n";
        Assert.Equal("<p>Before the figure.</p>\n" + expected, html);
        Assert.Empty(HtmlConformance.Check(html, fragment: true));
    }

    [Fact]
    public void External_images_go_to_the_sink_and_are_named_by_page_and_figure()
    {
        byte[] jpeg = BaselineJpeg();
        using PdfDocument document = PdfDocument.Open(FigureSamples.Image(FigureSamples.ImageObject(jpeg, "/Width 45 /Height 29 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode"), alt: null));
        var files = new Dictionary<string, MemoryStream>();
        HtmlImage? seen = null;

        string html = document.ExtractHtml(Plain.WithImages(HtmlImageMode.External).WithImageSink(image =>
        {
            seen = image;
            var stream = new MemoryStream();
            files.Add(image.FileName, stream);
            return stream;
        }));

        Assert.Contains("<img src=\"page-1-figure-1.jpg\" alt=\"\" data-missing-alt=\"\" width=\"160\" height=\"120\">", html, StringComparison.Ordinal);
        Assert.Equal(("page-1-figure-1.jpg", "image/jpeg", 0), (seen!.FileName, seen.MediaType, seen.PageIndex));
        Assert.Equal(jpeg, files["page-1-figure-1.jpg"].ToArray());
        Assert.Throws<ObjectDisposedException>(() => files["page-1-figure-1.jpg"].WriteByte(0));
    }

    [Fact]
    public void No_images_writes_the_alternate_description_and_a_rotated_or_cmyk_jpeg_is_not_passed_through()
    {
        byte[] jpeg = BaselineJpeg();
        string image = FigureSamples.ImageObject(jpeg, "/Width 45 /Height 29 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode");
        using PdfDocument upright = PdfDocument.Open(FigureSamples.Image(image));
        using PdfDocument rotated = PdfDocument.Open(FigureSamples.Image(image, "0 90 -120 0 192 500"));

        Assert.Contains("<figure>\n<p>A photo</p>\n<figcaption>", upright.ExtractHtml(Plain.WithImages(HtmlImageMode.None)), StringComparison.Ordinal);
        Assert.DoesNotContain("<img", rotated.ExtractHtml(Plain), StringComparison.Ordinal);
    }

    [Fact]
    public void The_figure_renderer_is_asked_for_what_the_core_cannot_pass_through()
    {
        using PdfDocument document = PdfDocument.Open(FigureSamples.Vector());
        HtmlFigure? asked = null;

        string html = document.ExtractHtml(Plain.UseFigureRenderer((figure, stream) =>
        {
            asked = figure;
            stream.Write([1, 2, 3]);
            return true;
        }));

        Assert.Contains("<img src=\"data:image/png;base64,AQID\" alt=\"A bar chart\" width=\"267\" height=\"133\">", html, StringComparison.Ordinal);
        Assert.NotNull(asked);
        Assert.Null(asked.Image);
        Assert.Equal(new PdfRectangle(72, 500, 272, 600), asked.Region);
        Assert.Same(document.Pages[0], asked.Page);
        Assert.DoesNotContain("<img", document.ExtractHtml(Plain.UseFigureRenderer(static (_, _) => false)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_link_with_a_safe_uri_is_an_anchor_and_any_other_scheme_is_text()
    {
        string html = Html(new Element(
            "Document",
            new Element("P", new Run("See "), new Element("Link", new Run("the site")) { LinkAction = "<< /S /URI /URI (https://example.com/a b?q=1&r=\"2\") >>" }, new Run(" now.")),
            new Element("P", new Run("Run "), new Element("Link", new Run("this")) { LinkAction = "<< /S /URI /URI (java\tscript:alert\\(1\\)) >>" }, new Run(".")),
            new Element("P", new Element("Link", new Run("Mail")) { LinkAction = "<< /S /URI /URI (mailto:a@example.com) >>" })));

        Assert.Equal(
            "<p>See <a href=\"https://example.com/a%20b?q=1&amp;r=%222%22\">the site</a> now.</p>\n<p>Run this.</p>\n"
            + "<p><a href=\"mailto:a@example.com\">Mail</a></p>\n",
            html);
        Assert.Empty(HtmlConformance.Check(html, fragment: true));
    }

    [Fact]
    public void A_link_to_a_destination_in_the_document_goes_to_the_block_it_lands_on()
    {
        string html = Html(new Element(
            "Document",
            new Element("P", new Run("Go to "), new Element("Link", new Run("page two")) { LinkAction = "<< /S /GoTo /D [6 0 R /XYZ 0 792 0] >>" }, new Run(".")),
            TaggedSample.PageBreak,
            new Element("H1", new Run("Second page"))));

        Assert.Equal("<p>Go to <a href=\"#n1\">page two</a>.</p>\n<h1 id=\"n1\">Second page</h1>\n", html);
    }

    [Fact]
    public void A_note_in_a_paragraph_is_a_reference_to_an_aside_at_the_end_and_one_between_blocks_is_an_aside()
    {
        string html = Html(new Element(
            "Document",
            new Element("P", new Run("A claim"), new Element("Note", new Run("Source: a survey.")), new Run(" holds.")),
            new Element("Note", new Run("A standalone note."))));

        Assert.Equal(
            "<p>A claim<sup><a href=\"#note-1\" id=\"note-ref-1\">1</a></sup> holds.</p>\n<aside role=\"note\">\n<p>A standalone note.</p>\n</aside>\n"
            + "<aside role=\"note\" id=\"note-1\">\n<p><a href=\"#note-ref-1\">1</a> Source: a survey.</p>\n</aside>\n",
            html);
        Assert.Empty(HtmlConformance.Check(html, fragment: true));
    }

    [Fact]
    public void Languages_are_lang_on_blocks_and_spans_that_differ_from_their_parent()
    {
        string html = Html(new Element(
            "Document",
            new Element("P", new Run("English and "), new Element("Span", new Run("du français")) { Entries = "/Lang (fr)" }, new Run(" again.")),
            new Element("P", new Run("Deutsch.")) { Entries = "/Lang (de)" }));

        Assert.Equal("<p>English and <span lang=\"fr\">du français</span> again.</p>\n<p lang=\"de\">Deutsch.</p>\n", html);
        Assert.StartsWith("<!DOCTYPE html>\n<html lang=\"en\">\n", Html(new Element("Document", new Element("P", new Run("x"))), new HtmlSaveOptions()), StringComparison.Ordinal);
    }

    [Fact]
    public void Emphasis_is_strong_and_em_and_headings_carry_none()
    {
        string html = Html(
            new Element(
                "Document",
                new Element("H1", new Run("Bold title", "F2")),
                new Element("P", new Run("Plain "), new Run("bold words", "F2"), new Run(" then "), new Run("italic", "F3"), new Run(" and "), new Run("both", "F4"), new Run("."))),
            new HtmlSaveOptions().WithFragment(true));

        Assert.Equal("<h1>Bold title</h1>\n<p>Plain <strong>bold words</strong> then <em>italic</em> and <strong><em>both.</em></strong></p>\n", html);
    }

    [Fact]
    public void Text_and_attributes_are_escaped_and_no_markup_from_the_file_survives()
    {
        string html = Html(new Element(
            "Document",
            new Element("P", new Run("<script>alert(\"x\")</script> & 'q'")),
            new Element("Figure") { Entries = "/Alt (\" onerror=\"alert\\(1\\)\" <b>)" }));

        Assert.Equal(
            "<p>&lt;script&gt;alert(\"x\")&lt;/script&gt; &amp; 'q'</p>\n",
            html);
        Assert.DoesNotContain("<script", html, StringComparison.Ordinal);

        using PdfDocument document = PdfDocument.Open(FigureSamples.Vector(alt: "\" onerror=\"alert(1)\" <b>"));
        string figure = document.ExtractHtml(Plain.UseFigureRenderer(static (_, stream) =>
        {
            stream.WriteByte(1);
            return true;
        }));
        Assert.Contains("alt=\"&quot; onerror=&quot;alert(1)&quot; &lt;b&gt;\"", figure, StringComparison.Ordinal);
        Assert.Empty(HtmlConformance.Check(figure, fragment: true));
    }

    [Fact]
    public void A_form_field_is_its_current_value_as_text()
    {
        string html = Html(new Element(
            "Document",
            new Element("P", new Run("Name: "), new Element("Form") { Widget = "/FT /Tx /T (name) /V (Ada <Lovelace>)" }),
            new Element("P", new Run("Agreed: "), new Element("Form") { Widget = "/FT /Btn /T (ok) /V /Yes /AS /Yes" })));

        Assert.Equal("<p>Name: Ada &lt;Lovelace&gt;</p>\n<p>Agreed: ☑</p>\n", html);
    }

    [Fact]
    public void A_whole_document_has_a_head_with_title_and_styles_and_a_fragment_has_only_the_body()
    {
        Element root = new("Document", new Element("H1", new Run("Heading as title")), new Element("P", new Run("Body.")));

        string document = Html(root, new HtmlSaveOptions());
        string bare = Html(root, new HtmlSaveOptions().WithStyles(false));

        Assert.StartsWith(
            "<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n"
            + "<title>Heading as title</title>\n<style>",
            document,
            StringComparison.Ordinal);
        Assert.EndsWith("</head>\n<body>\n<h1>Heading as title</h1>\n<p>Body.</p>\n</body>\n</html>\n", document, StringComparison.Ordinal);
        Assert.DoesNotContain("<style>", bare, StringComparison.Ordinal);
        Assert.Empty(HtmlConformance.Check(document));
        Assert.Equal("<h1>Heading as title</h1>\n<p>Body.</p>\n", Html(root));
    }

    [Fact]
    public void Page_anchors_stand_before_the_first_block_of_each_page()
    {
        string html = Html(
            new Element("Document", new Element("P", new Run("On one.")), TaggedSample.PageBreak, new Element("P", new Run("On two."))),
            Plain.WithPageAnchors(true));

        Assert.Equal("<span id=\"page-1\"></span>\n<p>On one.</p>\n<span id=\"page-2\"></span>\n<p>On two.</p>\n", html);
    }

    [Fact]
    public void An_empty_tree_writes_an_empty_document_or_nothing()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("text-standard14.pdf"));

        LayoutTree tree = document.ExtractLayout(new LayoutOptions().WithDetection(LayoutDetection.None));

        Assert.Equal("\n", tree.ToHtml(Plain).Length == 0 ? "\n" : tree.ToHtml(Plain));
        string whole = tree.ToHtml();
        Assert.EndsWith("<body>\n</body>\n</html>\n", whole, StringComparison.Ordinal);
        Assert.Empty(HtmlConformance.Check(whole));
    }

    [Fact]
    public void The_document_and_page_conveniences_write_their_layout_trees()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("layout-tagged.pdf"));

        Assert.Equal(document.ExtractLayout().ToHtml(), document.ExtractHtml());
        Assert.Equal(document.Pages[0].ExtractLayout().ToHtml(Plain), document.Pages[0].ExtractHtml(Plain));
        using var writer = new StringWriter();
        document.ExtractLayout().SaveHtml(writer, Plain);
        Assert.Equal(document.ExtractHtml(Plain), writer.ToString());
    }

    [Fact]
    public void Serializing_is_the_same_from_several_threads()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("layout-headings-lists.pdf"));
        LayoutTree tree = document.ExtractLayout();
        int before = document.Diagnostics.Count;

        string[] results = new string[8];
        Parallel.For(0, results.Length, index => results[index] = tree.ToHtml());

        Assert.All(results, result => Assert.Equal(results[0], result));
        Assert.Equal(before, document.Diagnostics.Count);
    }

    [Fact]
    public void Options_are_immutable_copies_and_external_images_need_a_sink()
    {
        var options = new HtmlSaveOptions();

        HtmlSaveOptions changed = options.WithImages(HtmlImageMode.None).WithStyles(false).WithFragment(true).WithPageAnchors(true).WithInlineEmphasis(false);

        Assert.Equal((HtmlImageMode.Embedded, true, false, false, true), (options.Images, options.IncludeStyles, options.Fragment, options.PageAnchors, options.InlineEmphasis));
        Assert.Equal((HtmlImageMode.None, false, true, true, false), (changed.Images, changed.IncludeStyles, changed.Fragment, changed.PageAnchors, changed.InlineEmphasis));
        Assert.Null(options.ImageSink);
        Assert.Null(options.FigureRenderer);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WithImages((HtmlImageMode)9));
        Assert.Throws<ArgumentNullException>(() => options.WithImageSink(null!));
        Assert.Throws<ArgumentNullException>(() => options.UseFigureRenderer(null!));
        using PdfDocument document = PdfDocument.Open(Corpus.Path("layout-tagged.pdf"));
        LayoutTree tree = document.ExtractLayout();
        Assert.Throws<ArgumentNullException>(() => tree.SaveHtml(null!));
        Assert.Throws<InvalidOperationException>(() => tree.ToHtml(options.WithImages(HtmlImageMode.External)));
    }

    [Theory]
    [InlineData("layout-tagged.pdf")]
    [InlineData("layout-two-column-tagged.pdf")]
    [InlineData("tagged-structure.pdf")]
    public void Corpus_files_write_conforming_html(string fileName)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(fileName));

        string html = document.ExtractHtml(new HtmlSaveOptions().WithPageAnchors(true));

        Assert.Empty(HtmlConformance.Check(html));
    }

    [Fact]
    public void The_conformance_check_finds_what_breaks_the_rules()
    {
        Assert.NotEmpty(HtmlConformance.Check("<p><ul><li>x</li></ul></p>", fragment: true));
        Assert.NotEmpty(HtmlConformance.Check("<p>a & b</p>", fragment: true));
        Assert.NotEmpty(HtmlConformance.Check("<p><a href=\"javascript:x\">x</a></p>", fragment: true));
        Assert.NotEmpty(HtmlConformance.Check("<p><a href=\"#missing\">x</a></p>", fragment: true));
        Assert.NotEmpty(HtmlConformance.Check("<script></script>", fragment: true));
        Assert.NotEmpty(HtmlConformance.Check("<p onclick=\"x\">x</p>", fragment: true));
        Assert.NotEmpty(HtmlConformance.Check("<img src=\"a.png\">", fragment: true));
        Assert.Empty(HtmlConformance.Check("<p id=\"a\"><a href=\"#a\">x</a> &amp; <img src=\"a.png\" alt=\"\"></p>", fragment: true));
    }

    private static string Html(Element root, HtmlSaveOptions? options = null)
    {
        using PdfDocument document = PdfDocument.Open(TaggedSample.Build(root));
        LayoutTree tree = document.ExtractLayout();
        Assert.Empty(document.Diagnostics);
        return tree.ToHtml(options ?? Plain);
    }

    private static byte[] BaselineJpeg()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("dct-baseline.pdf"));
        ExtractedImage image = document.Pages[0].ExtractImages().First(static image => image.Image.Width == 45);
        Assert.True(image.Image.TryGetJpegData(out ReadOnlyMemory<byte> jpeg));
        return jpeg.ToArray();
    }

    private static Element Item(string label, string body) => new("LI", new Element("Lbl", new Run(label)), new Element("LBody", new Run(body)));

    private static Element Table(params Element[] rows) => new("Table", rows);

    private static Element Row(params Element[] cells) => new("TR", cells);

    private static Element Cell(string type, string text, string entries = "") => new(type, new Run(text)) { Entries = entries };
}
