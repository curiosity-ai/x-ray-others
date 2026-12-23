using XRay.Pdf.Graphics;
using XRay.Pdf.Tests.Content;
using XRay.Pdf.TestSupport;
using XRay.Pdf.Text;

namespace XRay.Pdf.Tests.Text;

/// <summary>Positioned glyphs extracted through <see cref="PdfPage.ExtractText()"/>. ISO 32000-2 §9.4.4, §9.10, §14.9.4.</summary>
public sealed class TextExtractionTests
{
    private const int Precision = 6;

    [Fact]
    public void A_line_of_Helvetica_extracts_its_text_and_each_glyph_quad_spans_the_advance_and_the_font_ascent_and_descent()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("text-standard14.pdf"));

        TextPage text = document.Pages[0].ExtractText();

        Assert.Equal("Hello, Broadside", text.Text);
        Assert.Equal(16, text.Glyphs.Count);

        // BT /F1 24 Tf 72 700 Td (Hello, X-Ray.Pdf) Tj: Helvetica's AFM gives H 722 wide, Ascender 718, Descender -207.
        TextGlyph h = text.Glyphs[0];
        Assert.Equal("H", text.GetGlyphText(h).ToString());
        Assert.Equal(24, h.FontSize);
        Assert.Equal("Helvetica", h.Font.BaseFont);
        AssertPoint(72, 700 - (0.207 * 24), h.Quad.BottomLeft);
        AssertPoint(72 + (0.722 * 24), 700 - (0.207 * 24), h.Quad.BottomRight);
        AssertPoint(72 + (0.722 * 24), 700 + (0.718 * 24), h.Quad.TopRight);
        AssertPoint(72, 700 + (0.718 * 24), h.Quad.TopLeft);
        AssertPoint(72, 700, h.Origin);
        AssertPoint(72 + (0.722 * 24), 700, text.Glyphs[1].Origin);
        Assert.Equal(TextGlyphFlags.None, h.Flags);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void Marked_content_extracts_its_ActualText_replacement_instead_of_the_underlying_glyph()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("marked-content.pdf"));

        TextPage text = document.Pages[0].ExtractText();

        // "/P <</MCID 0>> BDC ... (a) Tj ... EMC" then "/Span <</ActualText (x)>> BDC ... (y) Tj ... EMC"; pdftotext prints "a" and "x".
        Assert.Equal("ax", text.Text);
        Assert.Equal(2, text.Glyphs.Count);
        Assert.Equal(TextGlyphFlags.None, text.Glyphs[0].Flags);
        TextGlyph y = text.Glyphs[1];
        Assert.Equal((uint)'y', y.CharacterCode);
        Assert.Equal("x", text.GetGlyphText(y).ToString());
        Assert.Equal(TextGlyphFlags.ActualText, y.Flags);
        AssertPoint(72, 680, y.Origin);
    }

    [Fact]
    public void ActualText_from_a_named_property_list_replaces_every_glyph_of_its_sequence_and_the_first_glyph_carries_it()
    {
        using PdfDocument document = PdfDocument.Open(ContentPdf.BuildWith(
            "/Font << /F1 5 0 R >> /Properties << /P1 6 0 R >>",
            "BT /F1 10 Tf (A) Tj /Span /P1 BDC (ffi) Tj EMC (B) Tj ET",
            ContentPdf.Helvetica,
            "<< /ActualText <FEFF FB03> >>"));

        TextPage text = document.Pages[0].ExtractText();

        Assert.Equal("AﬃB", text.Text);
        Assert.Equal(5, text.Glyphs.Count);
        Assert.Equal(["A", "ﬃ", string.Empty, string.Empty, "B"], text.Glyphs.Select(glyph => text.GetGlyphText(glyph).ToString()));
        Assert.Equal(
            [TextGlyphFlags.None, TextGlyphFlags.ActualText, TextGlyphFlags.ActualText, TextGlyphFlags.ActualText, TextGlyphFlags.None],
            text.Glyphs.Select(glyph => glyph.Flags));
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void Nested_ActualText_is_covered_by_the_outermost_replacement()
    {
        using PdfDocument document = PdfDocument.Open(ContentPdf.BuildWith(
            ContentPdf.HelveticaResources,
            "BT /F1 10 Tf /Span << /ActualText (outer) >> BDC (a) Tj /Span << /ActualText (inner) >> BDC (b) Tj EMC (c) Tj EMC ET",
            ContentPdf.Helvetica));

        TextPage text = document.Pages[0].ExtractText();

        Assert.Equal("outer", text.Text);
        Assert.Equal(3, text.Glyphs.Count);
        Assert.All(text.Glyphs, glyph => Assert.Equal(TextGlyphFlags.ActualText, glyph.Flags));
    }

    [Fact]
    public void Invisible_text_in_rendering_modes_3_and_7_is_extracted_and_flagged()
    {
        using PdfDocument document = PdfDocument.Open(ContentPdf.BuildWith(
            ContentPdf.HelveticaResources,
            "BT /F1 10 Tf (a) Tj 3 Tr (b) Tj 7 Tr (c) Tj 0 Tr (d) Tj ET",
            ContentPdf.Helvetica));

        TextPage text = document.Pages[0].ExtractText();

        Assert.Equal("abcd", text.Text);
        Assert.Equal(
            [TextGlyphFlags.None, TextGlyphFlags.Invisible, TextGlyphFlags.Invisible, TextGlyphFlags.None],
            text.Glyphs.Select(glyph => glyph.Flags));
        Assert.Equal(
            [TextRenderingMode.Fill, TextRenderingMode.Invisible, TextRenderingMode.Clip, TextRenderingMode.Fill],
            text.Glyphs.Select(glyph => glyph.RenderingMode));
    }

    [Fact]
    public void Matrices_that_overflow_past_the_largest_number_never_give_a_glyph_geometry_that_is_not_finite()
    {
        // Fuzz finding (1.1.0-rc.1, text-extraction): finite numbers whose products overflow made the CTM infinite, and every glyph
        // origin, advance and quad NaN. Now a cm or Td that would overflow is ignored, and a glyph whose own matrix overflows is not
        // shown, each with a diagnostic.
        string big = "1" + new string('0', 200);
        using PdfDocument document = PdfDocument.Open(ContentPdf.BuildWith(
            ContentPdf.HelveticaResources,
            $"q {big} 0 0 {big} 0 0 cm {big} 0 0 {big} 0 0 cm BT /F1 12 Tf (a) Tj ET Q "
            + $"BT /F1 12 Tf {big} 0 0 {big} 0 0 Tm {big} {big} Td (b) Tj ET "
            + $"BT /F1 {big} Tf {big} 0 0 {big} 0 0 Tm (c) Tj ET "
            + "BT /F1 12 Tf 72 700 Td (d) Tj ET",
            ContentPdf.Helvetica));

        TextPage text = document.Pages[0].ExtractText();

        Assert.Equal("abd", string.Concat(text.Glyphs.Select(glyph => text.Text.Substring(glyph.TextStart, glyph.TextLength))));
        Assert.All(text.Glyphs, glyph =>
        {
            Assert.True(double.IsFinite(glyph.Origin.X) && double.IsFinite(glyph.Origin.Y), $"origin {glyph.Origin}");
            Assert.True(double.IsFinite(glyph.Advance.X) && double.IsFinite(glyph.Advance.Y), $"advance {glyph.Advance}");
            Assert.True(double.IsFinite(glyph.Quad.TopRight.X) && double.IsFinite(glyph.Quad.BottomLeft.Y), $"quad {glyph.Quad}");
        });

        // a: the second cm is ignored, so the CTM scales by 10^200; b: the Td is ignored, so b is where the Tm puts it.
        Assert.Equal(1e200 * 12 * 0.556, text.Glyphs[0].Advance.X, 1e188);
        AssertPoint(0, 0, text.Glyphs[1].Origin);
        AssertPoint(72, 700, text.Glyphs[2].Origin);
        Assert.Equal(["ContentGraphicsStateRange"], ContentPdf.Codes(document.Diagnostics));
    }

    [Fact]
    public void A_glyph_whose_end_or_extent_overflows_past_the_largest_number_never_gives_a_geometry_that_is_not_finite()
    {
        // Fuzz finding (1.1.0-rc.1 run 48928970216, text-extraction): an origin near 1.78E+308 and a finite advance whose sum
        // overflows gave a quad corner at Infinity. Now such a glyph has no place on the page and is not shown, with a diagnostic;
        // and a glyph whose end is finite but whose ascent carries the quad past the largest number keeps the line along its advance.
        string origin = "89" + new string('0', 306);
        string spacing = "1" + new string('0', 306);
        string size = "1" + new string('0', 307);
        string top = "179" + new string('0', 306);
        using PdfDocument document = PdfDocument.Open(ContentPdf.BuildWith(
            ContentPdf.HelveticaResources,
            $"q 2 0 0 2 0 0 cm BT /F1 12 Tf {spacing} Tc 1 0 0 1 {origin} 0 Tm (a) Tj ET Q "
            + "BT /F1 12 Tf 72 700 Td (d) Tj ET "
            + $"BT /F1 {size} Tf 1 0 0 1 0 {top} Tm (e) Tj ET",
            ContentPdf.Helvetica));

        TextPage text = document.Pages[0].ExtractText();

        Assert.Equal("de", string.Concat(text.Glyphs.Select(glyph => text.Text.Substring(glyph.TextStart, glyph.TextLength))));
        Assert.All(text.Glyphs, glyph =>
        {
            Quad quad = glyph.Quad;
            Assert.True(double.IsFinite(glyph.Origin.X) && double.IsFinite(glyph.Origin.Y), $"origin {glyph.Origin}");
            Assert.True(double.IsFinite(glyph.Advance.X) && double.IsFinite(glyph.Advance.Y), $"advance {glyph.Advance}");
            Assert.True(
                new[] { quad.BottomLeft, quad.BottomRight, quad.TopRight, quad.TopLeft }.All(point => double.IsFinite(point.X) && double.IsFinite(point.Y)),
                $"quad {quad}");
        });

        // e: the quad runs along the advance from the origin, with no height.
        Quad e = text.Glyphs[1].Quad;
        Assert.Equal(text.Glyphs[1].Origin, e.BottomLeft);
        Assert.Equal(e.BottomLeft, e.TopLeft);
        Assert.Equal(e.BottomRight, e.TopRight);
        Assert.Equal(1.79e308, e.TopLeft.Y, 1e295);
        Assert.Equal(0.556e307, e.TopRight.X, 1e295);
        Assert.Equal(["ContentGraphicsStateRange"], ContentPdf.Codes(document.Diagnostics));
    }

    [Fact]
    public void A_word_whose_glyph_corners_lie_more_than_the_largest_number_apart_keeps_a_finite_quad_that_holds_them()
    {
        // Fuzz finding (1.1.0-rc.1 run 49326226119, text-extraction): a skewed text matrix near 1.8E+308 gave a glyph whose quad
        // corners were each finite but more than the largest number apart. The word and line bounds squared the matrix's x axis to
        // infinity (so its direction became zero) and measured corner to corner (Infinity), and Infinity times zero made the word
        // quad NaN. Now the direction is scaled before squaring, and a box whose corners still overflow falls back to the box along
        // the page axes, which is finite because the glyph corners are.
        string a = "9" + new string('0', 307);
        string c = "17" + new string('0', 307);
        using PdfDocument document = PdfDocument.Open(ContentPdf.BuildWith(
            ContentPdf.HelveticaResources,
            $"BT /F1 1 Tf {a} 0 {c} 1 0 0 Tm (a) Tj ET BT /F1 12 Tf 72 700 Td (d) Tj ET",
            ContentPdf.Helvetica));

        TextPage text = document.Pages[0].ExtractText();

        Assert.Equal("a\nd", text.PlainText);
        Quad glyph = text.Glyphs[0].Quad;
        PathPoint[] corners = [glyph.BottomLeft, glyph.BottomRight, glyph.TopRight, glyph.TopLeft];
        Assert.All(corners, point => Assert.True(double.IsFinite(point.X) && double.IsFinite(point.Y), $"glyph quad {glyph}"));
        Assert.True(corners.Max(point => point.X) - corners.Min(point => point.X) > double.MaxValue, $"glyph quad {glyph}");
        foreach (Quad quad in new[] { text.Words[0].Quad, text.Lines[0].Quad })
        {
            Assert.Equal(new PathPoint(corners.Min(point => point.X), corners.Min(point => point.Y)), quad.BottomLeft);
            Assert.Equal(new PathPoint(corners.Max(point => point.X), corners.Max(point => point.Y)), quad.TopRight);
        }

        // The ordinary word after it keeps its box on the baseline: d's advance and Helvetica's ascent and descent.
        AssertPoint(72, 700 - (0.207 * 12), text.Words[1].Quad.BottomLeft);
        AssertPoint(72 + (0.556 * 12), 700 + (0.718 * 12), text.Words[1].Quad.TopRight);
    }

    [Fact]
    public void Glyphs_of_a_form_xobject_shown_inside_an_artifact_are_artifacts_and_lie_where_the_form_matrix_puts_them()
    {
        string form = ContentPdf.Stream("BT /F1 10 Tf (f) Tj ET", "/Type /XObject /Subtype /Form /BBox [0 0 100 100] /Matrix [2 0 0 2 10 20] /Resources << /Font << /F1 5 0 R >> >>");
        using PdfDocument document = PdfDocument.Open(ContentPdf.BuildWith(
            "/Font << /F1 5 0 R >> /XObject << /Fm 6 0 R >>",
            "1 0 0 1 100 200 cm /Fm Do /Artifact BMC /Fm Do EMC",
            ContentPdf.Helvetica,
            form));

        TextPage text = document.Pages[0].ExtractText(new TextExtractionOptions().WithArtifacts());

        Assert.Equal("ff", text.Text);
        Assert.Equal("f", document.Pages[0].ExtractText().Text);
        Assert.Equal([TextGlyphFlags.None, TextGlyphFlags.Artifact], text.Glyphs.Select(glyph => glyph.Flags));

        // Form space (0, 0) -> Matrix [2 0 0 2 10 20] -> cm [1 0 0 1 100 200]: (110, 220); f is 278 wide at 10 pt, doubled.
        AssertPoint(110, 220, text.Glyphs[0].Origin);
        AssertPoint(110 + (2 * 2.78), 220, text.Glyphs[0].Quad.BottomRight with { Y = 220 });
        Assert.Equal(10, text.Glyphs[0].FontSize);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void Text_hidden_by_optional_content_is_left_out_unless_requested_and_then_flagged()
    {
        using PdfDocument document = PdfDocument.Open(ContentPdf.BuildWithCatalog(
            "/OCProperties << /OCGs [6 0 R] /D << /OFF [6 0 R] >> >>",
            "/Font << /F1 5 0 R >> /Properties << /oc1 6 0 R >>",
            "BT /F1 10 Tf (a) Tj /OC /oc1 BDC (b) Tj EMC (c) Tj ET",
            ContentPdf.Helvetica,
            "<< /Type /OCG /Name (Hidden layer) >>"));
        PdfPage page = document.Pages[0];

        TextPage visible = page.ExtractText();
        TextPage all = page.ExtractText(new TextExtractionOptions().WithHiddenContent());

        Assert.Equal("ac", visible.Text);
        Assert.Equal("abc", all.Text);
        Assert.Equal([TextGlyphFlags.None, TextGlyphFlags.Hidden, TextGlyphFlags.None], all.Glyphs.Select(glyph => glyph.Flags));
        AssertPoint(visible.Glyphs[1].Origin.X, visible.Glyphs[1].Origin.Y, all.Glyphs[2].Origin);
    }

    [Fact]
    public void Extractions_one_after_another_each_follow_their_own_options_and_keep_their_own_glyphs()
    {
        using PdfDocument document = PdfDocument.Open(ContentPdf.BuildWithCatalog(
            "/OCProperties << /OCGs [6 0 R] /D << /OFF [6 0 R] >> >>",
            "/Font << /F1 5 0 R >> /Properties << /oc1 6 0 R >>",
            "BT /F1 10 Tf (a) Tj /OC /oc1 BDC (b) Tj EMC (c) Tj ET",
            ContentPdf.Helvetica,
            "<< /Type /OCG /Name (Hidden layer) >>"));
        PdfPage page = document.Pages[0];

        TextPage all = page.ExtractText(new TextExtractionOptions().WithHiddenContent());
        TextPage visible = page.ExtractText();
        TextPage allAgain = page.ExtractText(new TextExtractionOptions().WithHiddenContent());

        Assert.Equal("abc", all.Text);
        Assert.Equal("ac", visible.Text);
        Assert.Equal("abc", allAgain.Text);
        Assert.Equal([TextGlyphFlags.None, TextGlyphFlags.Hidden, TextGlyphFlags.None], all.Glyphs.Select(glyph => glyph.Flags));
        Assert.Equal([TextGlyphFlags.None, TextGlyphFlags.None], visible.Glyphs.Select(glyph => glyph.Flags));
        Assert.Equal(["a", "b", "c"], all.Glyphs.Select(glyph => all.GetGlyphText(glyph).ToString()));
        Assert.Equal("abc", all.PlainText);
    }

    [Fact]
    public void Type3_glyphs_are_extracted_with_their_box_from_the_font_bbox_through_the_font_matrix()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("text-type3.pdf"));

        TextPage text = document.Pages[0].ExtractText();

        Assert.Equal("■▲●■▲●", text.Text);
        Assert.All(text.Glyphs, glyph => Assert.IsType<XRay.Pdf.Fonts.PdfType3Font>(glyph.Font));

        // T3a: FontMatrix 0.001, FontBBox [0 0 750 750], Widths 1000: the box is 1 x 0.75 text space units, scaled by the font size.
        TextGlyph square = text.Glyphs[0];
        PdfRectangle box = square.Quad.Bounds;
        Assert.Equal(square.FontSize, box.Width, Precision);
        Assert.Equal(0.75 * square.FontSize, box.Height, Precision);
        Assert.Equal(square.Origin.Y, box.Bottom, Precision);
    }

    [Fact]
    public void Extraction_keeps_at_most_its_glyph_limit_and_reports_the_rest_once()
    {
        // A 4,096-glyph form painted 300 times shows 1,228,800 glyphs from a 6 KB file, within the nested content limit; the
        // layout-detection inputs of the fifth 1.1.0-rc.1 fuzz run showed 2.9 million glyphs this way and ran out of memory.
        string form = ContentPdf.Stream(
            $"BT /F1 1 Tf ({new string('x', 4096)}) Tj ET", "/Type /XObject /Subtype /Form /BBox [0 0 10 10] /Resources << /Font << /F1 6 0 R >> >>");
        using PdfDocument document = PdfDocument.Open(ContentPdf.BuildWith(
            "/XObject << /F 5 0 R >>", string.Concat(Enumerable.Repeat("/F Do ", 300)), form, ContentPdf.Helvetica));

        TextPage text = document.Pages[0].ExtractText();

        Assert.Equal(1 << 20, text.Glyphs.Count);
        Assert.Equal(1 << 20, text.Text.Length);
        Assert.Single(document.Diagnostics, diagnostic => diagnostic.Code == "TextGlyphLimitExceeded");
    }

    private static void AssertPoint(double x, double y, PathPoint actual)
    {
        Assert.Equal(x, actual.X, Precision);
        Assert.Equal(y, actual.Y, Precision);
    }
}
