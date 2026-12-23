using System.Text;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Content;

/// <summary>
/// <see cref="PdfPage.UsesTransparency()"/>: the method of ISO 32000-2 Annex Q for telling whether a page involves transparency,
/// one case per condition of Q.2 to Q.5.
/// </summary>
public sealed class PageTransparencyTests
{
    private const string States =
        "/ExtGState << /Half << /ca 0.5 >> /HalfStroke << /CA 0.5 >> /Multiply << /BM /Multiply >> /Masked << /SMask << /S /Alpha /G 9 0 R >> >> "
        + "/Plain << /ca 1 /CA 1 /BM /Normal /SMask /None /AIS true /TK false >> >>";

    private const string Square = "0 0 10 10 re f";

    [Theory]
    [InlineData("/Half gs 0 0 10 10 re f")]
    [InlineData("/HalfStroke gs 0 0 10 10 re f")]
    [InlineData("/HalfStroke gs 0 0 10 10 re S")]
    [InlineData("/Multiply gs 0 0 10 10 re f")]
    [InlineData("/Half gs /Sh0 sh")]
    public void An_element_whose_graphics_state_has_an_alpha_below_one_or_a_blend_mode_involves_transparency(string content)
    {
        // Q.2: ca below 1, CA below 1 (for any element, as the annex lists them), or BM other than Normal.
        Assert.True(Uses(content, "/Shading << /Sh0 << /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 1 0] /Function << /FunctionType 2 /Domain [0 1] /N 1 >> >> >>"));
    }

    [Fact]
    public void An_element_painted_through_a_soft_mask_dictionary_involves_transparency()
    {
        string group = ContentSamples.Stream(Square, "/Type /XObject /Subtype /Form /BBox [0 0 10 10] /Group << /S /Transparency >>");
        byte[] file = ContentSamples.OnePage(Encoding.ASCII.GetBytes("/Masked gs 0 0 10 10 re f"), States, "null", "null", "null", "null", group);
        using PdfDocument document = PdfDocument.Open(file);

        Assert.True(document.Pages[0].UsesTransparency());
    }

    [Theory]
    [InlineData("0 0 10 10 re f 0 0 10 10 re S")]
    [InlineData("/Plain gs 0 0 10 10 re f")]
    [InlineData("/Half gs 0 0 10 10 re n")]
    [InlineData("/Half gs /Multiply gs")]
    [InlineData("q /Half gs Q 0 0 10 10 re f")]
    [InlineData("")]
    public void Opaque_elements_and_a_transparent_state_that_paints_nothing_do_not(string content)
    {
        // Q.2 checks the graphics state of each graphical element: a state no element is painted with tells nothing.
        Assert.False(Uses(content));
    }

    [Theory]
    [InlineData("/Group << /S /Transparency >>", Square, true)]
    [InlineData("/Group << /S /Transparency /I true /K true >>", Square, true)]
    [InlineData("", "/Half gs 0 0 10 10 re f", true)]
    [InlineData("", Square, false)]
    [InlineData("/Group << /S /Other >>", Square, false)]
    public void A_form_xobject_counts_by_its_transparency_group_and_by_its_content(string entries, string content, bool expected)
    {
        // Q.3: a Group whose S is Transparency; and the form's content is processed as page content.
        string form = ContentSamples.Stream(content, $"/Type /XObject /Subtype /Form /BBox [0 0 10 10] {entries} /Resources << {States} >>");

        Assert.Equal(expected, Uses("/Fm0 Do", "/XObject << /Fm0 5 0 R >>", form));
    }

    [Fact]
    public void A_form_painted_with_a_transparent_state_involves_transparency()
    {
        string form = ContentSamples.Stream(Square, "/Type /XObject /Subtype /Form /BBox [0 0 10 10]");

        Assert.True(Uses("/Half gs /Fm0 Do", "/XObject << /Fm0 5 0 R >>", form));
    }

    [Theory]
    [InlineData("/SMask 6 0 R", true)]
    [InlineData("/SMaskInData 1", true)]
    [InlineData("/SMaskInData 0", false)]
    [InlineData("/Mask 6 0 R", false)]
    [InlineData("", false)]
    public void An_image_counts_by_its_soft_mask_stream_or_its_soft_mask_in_data(string entries, bool expected)
    {
        // Q.4: an SMask whose value is a stream, or an SMaskInData above 0; explicit and color key masks are not in the method.
        string image = ContentSamples.Stream("0", $"/Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 {entries}");
        string mask = ContentSamples.Stream("0", "/Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8");

        Assert.Equal(expected, Uses("q 10 0 0 10 0 0 cm /Im0 Do Q", "/XObject << /Im0 5 0 R >>", image, mask));
    }

    [Theory]
    [InlineData("/Half gs 0 0 5 5 re f", true)]
    [InlineData("0 0 5 5 re f", false)]
    public void A_tiling_pattern_s_cell_is_processed_as_a_form_xobject(string cell, bool expected)
    {
        // Q.2: a color space that is a Type 1 pattern.
        string pattern = ContentSamples.Stream(
            cell,
            $"/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << {States} >>");

        Assert.Equal(expected, Uses("/Pattern cs /P0 scn 0 0 100 100 re f", "/Pattern << /P0 5 0 R >>", pattern));
        Assert.Equal(expected, Uses("/Pattern CS /P0 SCN 0 0 100 100 re S", "/Pattern << /P0 5 0 R >>", pattern));
    }

    [Theory]
    [InlineData("10 0 d0 /Half gs 0 0 5 5 re f", true)]
    [InlineData("10 0 d0 0 0 5 5 re f", false)]
    public void Every_glyph_description_of_a_type_3_font_in_use_is_processed_shown_or_not(string unshown, bool expected)
    {
        // Q.5: each object in CharProcs is processed as a form XObject; the text shows only /a.
        string font = "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 10 10] /FontMatrix [0.1 0 0 0.1 0 0] /CharProcs << /a 6 0 R /b 7 0 R >> "
            + "/Encoding << /Type /Encoding /Differences [97 /a /b] >> /FirstChar 97 /LastChar 98 /Widths [10 10] /Resources << " + States + " >> >>";
        string shown = ContentSamples.Stream("10 0 d0 0 0 5 5 re f");

        Assert.Equal(expected, Uses("BT /T3 10 Tf (a) Tj ET", "/Font << /T3 5 0 R >>", font, shown, ContentSamples.Stream(unshown)));
    }

    [Fact]
    public void A_type_3_font_no_text_is_drawn_with_is_not_processed()
    {
        string font = "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 10 10] /FontMatrix [0.1 0 0 0.1 0 0] /CharProcs << /a 6 0 R >> "
            + "/Encoding << /Type /Encoding /Differences [97 /a] >> /FirstChar 97 /LastChar 97 /Widths [10] /Resources << " + States + " >> >>";

        Assert.False(Uses(Square, "/Font << /T3 5 0 R >>", font, ContentSamples.Stream("10 0 d0 /Half gs 0 0 5 5 re f")));
    }

    [Theory]
    [InlineData("/N 6 0 R", "", "0 0 10 10 re f", false)]
    [InlineData("/N 6 0 R", "", "/Half gs 0 0 10 10 re f", true)]
    [InlineData("/N 6 0 R", "/Group << /S /Transparency >>", "0 0 10 10 re f", true)]
    [InlineData("/N 7 0 R /D 6 0 R", "", "/Half gs 0 0 10 10 re f", true)]
    [InlineData("/N << /On 7 0 R /Off 6 0 R >>", "", "/Half gs 0 0 10 10 re f", true)]
    public void Every_appearance_stream_of_an_annotation_is_processed_as_a_form_xobject(string appearances, string entries, string content, bool expected)
    {
        // Q.2, last paragraph: annotations are drawn on top of the page, so their appearance streams count (Q.3).
        byte[] file = ContentSamples.File(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Annots [5 0 R] >>",
            ContentSamples.Stream(Square),
            $"<< /Type /Annot /Subtype /Square /Rect [10 10 20 20] /F 4 /AS /On /AP << {appearances} >> >>",
            ContentSamples.Stream(content, $"/Type /XObject /Subtype /Form /BBox [0 0 10 10] {entries} /Resources << {States} >>"),
            ContentSamples.Stream(Square, "/Type /XObject /Subtype /Form /BBox [0 0 10 10]"),
        ]);
        using PdfDocument document = PdfDocument.Open(file);

        Assert.Equal(expected, document.Pages[0].UsesTransparency());
    }

    [Fact]
    public void Content_hidden_by_optional_content_is_checked_like_the_rest()
    {
        byte[] file = ContentSamples.File(
        [
            "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R] /D << /OFF [5 0 R] >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << " + States + " /Properties << /L 5 0 R >> >> >>",
            ContentSamples.Stream("/OC /L BDC /Half gs 0 0 10 10 re f EMC"),
            "<< /Type /OCG /Name (Layer) >>",
        ]);
        using PdfDocument document = PdfDocument.Open(file);

        Assert.True(document.Pages[0].UsesTransparency());
    }

    [Fact]
    public void The_corpus_files_answer_as_their_content_says()
    {
        using PdfDocument groups = PdfDocument.Open(Corpus.Path("transparency-groups.pdf"));
        using PdfDocument minimal = PdfDocument.Open(Corpus.Path("text-truetype-embedded.pdf"));

        Assert.True(groups.Pages[0].UsesTransparency());
        Assert.False(minimal.Pages[0].UsesTransparency());
    }

    private static bool Uses(string content, string resources = "", params string[] objects)
    {
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.ASCII.GetBytes(content), States + " " + resources, objects));
        return document.Pages[0].UsesTransparency();
    }
}
