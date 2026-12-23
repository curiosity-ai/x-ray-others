using System.Text;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Content;
using XRay.Pdf.TestSupport;
using XRay.Pdf.Text;

namespace XRay.Pdf.Tests.Text;

/// <summary>
/// Sanitizing invisible text: text-showing operators drawn in rendering mode 3 are removed when
/// <see cref="PdfSanitizeOptions.RemoveInvisibleText"/> asks, each replaced by a move of the same length so the text after it stays
/// where it was; mode 7 adds to the clip and stays; by default an OCR layer is kept. ISO 32000-2 §9.3.6, Table 104; §9.4.4.
/// </summary>
public sealed class SanitizeInvisibleTextTests
{
    [Fact]
    public void Mode_3_text_is_removed_and_the_text_after_it_does_not_move()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("text-render-modes.pdf"));
        TextGlyph[] before = [.. document.Pages[0].ExtractText().Glyphs];
        TextGlyph last = before[^1];
        Assert.Equal(TextRenderingMode.Fill, last.RenderingMode);

        PdfSanitization result = document.Sanitize(new PdfSanitizeOptions().WithRemoveInvisibleText(true));

        Assert.Contains("invisible text operators (rendering mode 3): 1", result.Removed);
        using PdfDocument reopened = PdfDocument.Open(Save(document, result.CreateSaveOptions()));
        TextGlyph[] after = [.. reopened.Pages[0].ExtractText().Glyphs];
        Assert.Equal(before.Length - 2, after.Length);
        Assert.DoesNotContain(after, glyph => glyph.RenderingMode == TextRenderingMode.Invisible);
        Assert.Equal(last.Origin.X, after[^1].Origin.X, 6);
        Assert.Equal(last.Origin.Y, after[^1].Origin.Y, 6);
        Assert.Equal(97.6, after[^1].Origin.X, 6);
    }

    [Fact]
    public void Mode_7_text_adds_to_the_clip_and_is_kept()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("text-render-modes.pdf"));
        int clipping = document.Pages[4].ExtractText().Glyphs.Count;
        Assert.All(document.Pages[4].ExtractText().Glyphs, glyph => Assert.Equal(TextRenderingMode.Clip, glyph.RenderingMode));

        document.Sanitize(new PdfSanitizeOptions().WithRemoveInvisibleText(true));

        Assert.Equal(clipping, document.Pages[4].ExtractText().Glyphs.Count);
    }

    [Fact]
    public void An_ocr_layer_is_kept_by_default()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("text-render-modes.pdf"));
        int invisible = document.Pages[0].ExtractText().Glyphs.Count(glyph => glyph.RenderingMode == TextRenderingMode.Invisible);
        Assert.Equal(2, invisible);

        PdfSanitization result = document.Sanitize();

        Assert.DoesNotContain(result.Removed, line => line.StartsWith("invisible text", StringComparison.Ordinal));
        Assert.Equal(invisible, document.Pages[0].ExtractText().Glyphs.Count(glyph => glyph.RenderingMode == TextRenderingMode.Invisible));
    }

    /// <summary>
    /// The latent form of the <c>redact</c> fuzz finding of run 48985340419 in sanitizing. At a font size of 0 a <c>TJ</c> number
    /// moves nothing (§9.4.3, Table 107), but the character and word spacing still advance each glyph (§9.4.4), so the <c>[0] TJ</c>
    /// that replaced a removed operator let everything after it on the line move back by the removed text's advance. The move is
    /// now written at a size of 1.
    /// </summary>
    [Theory]
    [InlineData("BT /F1 0 Tf 20 Tc 72 700 Td 3 Tr (AB) Tj 0 Tr (CD) Tj ET")]
    [InlineData("BT /F1 0 Tf 20 Tc 72 700 Td 3 Tr (AB) Tj 0 Tr /F1 12 Tf 0 Tc (CD) Tj ET")]
    [InlineData("BT /F1 0 Tf 20 Tc 50 Tz 72 700 Td 3 Tr (AB) Tj 0 Tr (CD) Tj ET")]
    [InlineData("BT /F1 0 Tf 20 Tc 30 Tw 72 700 Td 3 Tr ( B) Tj 0 Tr (CD) Tj ET")]
    [InlineData("BT /F1 0 Tf 20 Tc 72 700 Td 3 Tr [(A) 500 (B)] TJ 0 Tr (CD) Tj ET")]
    [InlineData("BT /F1 0 Tf 14 TL 20 Tc 72 714 Td 3 Tr (AB) ' 0 Tr (CD) Tj ET")]
    [InlineData("BT /F1 0 Tf 14 TL 72 714 Td 3 Tr 0 20 (AB) \" 0 Tr (CD) Tj ET")]
    [InlineData("BT /V 0 Tf 20 Tc 72 700 Td 3 Tr <00410042> Tj 0 Tr <00430044> Tj ET")]
    [InlineData("BT /G0 gs 20 Tc 72 700 Td 3 Tr (AB) Tj 0 Tr (CD) Tj ET")]
    [InlineData("BT 20 Tc 72 700 Td 3 Tr (AB) Tj 0 Tr (CD) Tj ET")]
    [InlineData("BT /F1 0 Tf 20 Tc 72 700 Td /OC /Off BDC (AB) Tj EMC (CD) Tj ET")]
    [InlineData("BT /F1 0 Tf 20 Tc 72 700 Td /OC /Off BDC (AB) Tj EMC /F1 12 Tf 0 Tc (CD) Tj ET")]
    public void Text_removed_at_a_font_size_of_0_does_not_move_the_glyphs_after_it(string content)
    {
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(Encoding.Latin1.GetBytes(content), SizeZeroResources, RedactionSamples.Helvetica, VerticalFont, "<< /Type /OCG /Name (Off) >>"));
        HideGroup(document, 7);
        PdfPage page = document.Pages[0];
        List<(uint Code, double X, double Y)> before = RedactionEditorTests.Origins(page);
        (uint Code, double X, double Y)[] kept = before.ToArray()[^2..];
        Assert.Equal((67u, 68u), (kept[0].Code, kept[1].Code));
        Assert.NotEqual((72d, 700d), (kept[0].X, kept[0].Y));

        PdfSanitization result = document.Sanitize(new PdfSanitizeOptions().WithRemoveInvisibleText(true));

        Assert.Contains(result.Removed, line => line is "invisible text operators (rendering mode 3): 1" or "hidden content operators (optional content): 1");
        AssertOrigins(kept, RedactionEditorTests.Origins(page));
        using PdfDocument reopened = PdfDocument.Open(Save(document, result.CreateSaveOptions()));
        AssertOrigins(kept, RedactionEditorTests.Origins(reopened.Pages[0]));
    }

    [Fact]
    public void Text_removed_at_a_font_size_of_0_in_a_form_whose_resources_do_not_name_the_font_does_not_move_the_glyphs_after_it()
    {
        // The form's font comes from its graphics state parameter dictionary, so its resources have no name for it: one is added.
        string form = ContentSamples.Stream(
            "BT /G0 gs 20 Tc 72 700 Td 3 Tr (AB) Tj 0 Tr (CD) Tj ET",
            "/Type /XObject /Subtype /Form /BBox [0 0 612 792] /Resources << /ExtGState << /G0 << /Font [5 0 R 0] >> >> >>");
        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage("/Fm Do"u8.ToArray(), "/XObject << /Fm 6 0 R >>", RedactionSamples.Helvetica, form));
        PdfPage page = document.Pages[0];
        (uint Code, double X, double Y)[] kept = RedactionEditorTests.Origins(page).ToArray()[^2..];
        Assert.Equal((67u, 112d, 700d), kept[0]);

        PdfSanitization result = document.Sanitize(new PdfSanitizeOptions().WithRemoveInvisibleText(true));

        Assert.Contains("invisible text operators (rendering mode 3): 1", result.Removed);
        AssertOrigins(kept, RedactionEditorTests.Origins(page));
        using PdfDocument reopened = PdfDocument.Open(Save(document, result.CreateSaveOptions()));
        AssertOrigins(kept, RedactionEditorTests.Origins(reopened.Pages[0]));
    }

    /// <summary>Page resources: Helvetica as <c>/F1</c> (object 5), a vertical font as <c>/V</c> (6), a group as <c>/Off</c> (7) and a graphics state that sets Helvetica at 0.</summary>
    private const string SizeZeroResources = "/Font << /F1 5 0 R /V 6 0 R >> /Properties << /Off 7 0 R >> /ExtGState << /G0 << /Font [5 0 R 0] >> >>";

    /// <summary>A Type 0 font with <c>Identity-V</c>: two-byte codes, written down the page (§9.7.4.3).</summary>
    private const string VerticalFont =
        "<< /Type /Font /Subtype /Type0 /BaseFont /Sample /Encoding /Identity-V /DescendantFonts [<< /Type /Font /Subtype /CIDFontType2 /BaseFont /Sample "
        + "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /DW 1000 >>] >>";

    /// <summary>Makes the group in object <paramref name="number"/> off in the default configuration (§8.11.4.3).</summary>
    private static void HideGroup(PdfDocument document, int number) => document.Catalog[new CosName("OCProperties")] = new CosDictionary
    {
        [new CosName("OCGs")] = new CosArray { new CosReference(number, 0) },
        [new CosName("D")] = new CosDictionary { [new CosName("OFF")] = new CosArray { new CosReference(number, 0) } },
    };

    private static void AssertOrigins((uint Code, double X, double Y)[] wanted, List<(uint Code, double X, double Y)> found)
    {
        Assert.Equal(wanted.Length, found.Count);
        for (int index = 0; index < wanted.Length; index++)
        {
            Assert.Equal(wanted[index].Code, found[index].Code);
            Assert.Equal(wanted[index].X, found[index].X, 3);
            Assert.Equal(wanted[index].Y, found[index].Y, 3);
        }
    }

    private static byte[] Save(PdfDocument document, PdfSaveOptions options)
    {
        using var output = new MemoryStream();
        document.Save(output, options);
        return output.ToArray();
    }
}
