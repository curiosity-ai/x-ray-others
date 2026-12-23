using System.Text;
using XRay.Pdf.Annotations;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Forms;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Writing;
using XRay.Pdf.TestSupport;
using XRay.Pdf.Text;

namespace XRay.Pdf.Tests.Forms;

/// <summary>
/// Rich text fields: the rich text value (<c>RV</c>) and default style (<c>DS</c>) laid out as rich text in the appearance
/// (ISO 32000-2 §12.7.4.3, Table 228, and §12.7.5.3, Table 231; PDF Reference 1.7 §8.6.2).
/// </summary>
public sealed class RichTextFieldTests
{
    private static readonly CosName Ff = new("Ff");
    private static readonly CosName MaxLen = new("MaxLen");
    private static readonly CosName RV = new("RV");
    private static readonly CosName DS = new("DS");
    private static readonly CosName V = new("V");
    private static readonly CosName Rect = new("Rect");

    private const string Body = "<body xmlns=\"http://www.w3.org/1999/xhtml\">";

    [Fact]
    public void A_rich_value_is_stored_with_its_flat_text_and_flag_and_each_run_is_shown_in_its_own_font_size_and_color()
    {
        const string richText = Body + "<p>Plain <b>bold</b> <i>slanted</i> <span style=\"color:#ff0000;font-size:8pt\">red</span></p></body>";
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        ((PdfTextField)document.AcroForm!.FindField("name")!).SetRichValue(richText);
        byte[] saved = TextFieldFillTests.Save(document);

        using PdfDocument reopened = PdfDocument.Open(saved);
        var field = (PdfTextField)reopened.AcroForm!.FindField("name")!;
        Assert.True(field.IsRichText);
        Assert.Equal(richText, field.RichValue);
        Assert.Equal("Plain bold slanted red", field.Value);
        Assert.True(reopened.Version >= new PdfVersion(1, 5));

        PdfWidgetAnnotation widget = Assert.Single(field.Widgets);
        TextPage text = TextFieldFillTests.AppearanceText(widget);
        Assert.Equal("Plain bold slanted red", text.Text);
        Assert.Equal("Helvetica", FontOf(text, "Plain"));
        Assert.Equal("Helvetica-Bold", FontOf(text, "bold"));
        Assert.Equal("Helvetica-Oblique", FontOf(text, "slanted"));
        Assert.Equal("Helvetica", FontOf(text, "red"));
        Assert.Equal(12, GlyphOf(text, "Plain").FontSize);
        Assert.Equal(8, GlyphOf(text, "red").FontSize);
        string content = Encoding.Latin1.GetString(widget.GetAppearance()!.Decode().Span);
        Assert.StartsWith("/Tx BMC", content, StringComparison.Ordinal);
        Assert.Contains("1 0 0 rg", content, StringComparison.Ordinal);

        // One line, in reading order, inside the widget.
        Assert.Single(text.Glyphs.Select(glyph => Math.Round(glyph.Origin.Y, 2)).Distinct());
        Assert.Equal(text.Glyphs.Select(glyph => glyph.Origin.X).Order(), text.Glyphs.Select(glyph => glyph.Origin.X));
        Assert.All(text.Glyphs, glyph => Assert.InRange(glyph.Quad.Bounds.Right, widget.Rect.Left, widget.Rect.Right));
        (int exitCode, string output) = ExternalTool.Run("qpdf", saved, "--check");
        Assert.True(exitCode == 0, output);
        Assert.DoesNotContain(reopened.Diagnostics, diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);
    }

    [Fact]
    public void Writing_appearances_lays_out_the_rich_value_a_file_already_has_with_its_default_style()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        var field = (PdfTextField)document.AcroForm!.FindField("name")!;
        field.Dictionary[Ff] = new CosInteger((long)PdfFieldFlags.RichText);
        field.Dictionary[DS] = new CosString("font: italic 10pt 'Times New Roman'; color: rgb(0,0,255)"u8);
        field.Dictionary[RV] = new CosString(Encoding.ASCII.GetBytes(Body + "<p>Dear <span style=\"font-family:Courier;font-style:normal;font-weight:bold\">Ada</span></p></body>"));
        field.Dictionary[V] = new CosString("Dear Ada"u8);

        field.WriteAppearances();

        PdfWidgetAnnotation widget = field.Widgets[0];
        TextPage text = TextFieldFillTests.AppearanceText(widget);
        Assert.Equal("Dear Ada", text.Text);
        Assert.Equal("Times-Italic", FontOf(text, "Dear"));
        Assert.Equal("Courier-Bold", FontOf(text, "Ada"));
        Assert.All(text.Glyphs, glyph => Assert.Equal(10, glyph.FontSize));
        Assert.Contains("0 0 1 rg", Encoding.Latin1.GetString(widget.GetAppearance()!.Decode().Span), StringComparison.Ordinal);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_multi_line_field_starts_each_paragraph_on_a_line_of_its_own_alignment_and_wraps_between_words()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        var field = (PdfTextField)document.AcroForm!.FindField("name")!;
        field.Dictionary[Ff] = new CosInteger((long)PdfFieldFlags.Multiline);
        field.Dictionary.Remove(MaxLen);
        field.Dictionary[Rect] = new CosArray([new CosInteger(50), new CosInteger(600), new CosInteger(250), new CosInteger(720)]);

        field.SetRichValue(Body
            + "<p style=\"text-align:right\">Right</p>"
            + "<p style=\"text-align:center\">Middle</p>"
            + "<p>The quick <b>brown fox jumps over</b> the lazy dog and keeps on running</p></body>");

        PdfWidgetAnnotation widget = field.Widgets[0];
        TextPage text = TextFieldFillTests.AppearanceText(widget);
        Assert.Equal("RightMiddleThequickbrownfoxjumpsoverthelazydogandkeepsonrunning", text.Text.Replace(" ", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal).Replace("\r", string.Empty, StringComparison.Ordinal));
        double[] baselines = [.. text.Glyphs.Select(glyph => Math.Round(glyph.Origin.Y, 2)).Distinct()];
        Assert.True(baselines.Length >= 4, $"{baselines.Length} lines");
        Assert.Equal(baselines.OrderDescending(), baselines);

        // The first line ends 2 points inside the 1-point inset of the right edge; the second is centered on the widget.
        TextGlyph[] right = [.. text.Glyphs.Where(glyph => Math.Round(glyph.Origin.Y, 2) == baselines[0])];
        Assert.Equal(widget.Rect.Right - 3, right[^1].Origin.X + right[^1].Advance.X, 2);
        TextGlyph[] middle = [.. text.Glyphs.Where(glyph => Math.Round(glyph.Origin.Y, 2) == baselines[1])];
        Assert.Equal((widget.Rect.Left + widget.Rect.Right) / 2, (middle[0].Origin.X + middle[^1].Origin.X + middle[^1].Advance.X) / 2, 2);
        Assert.All(text.Glyphs, glyph =>
        {
            Assert.InRange(glyph.Quad.Bounds.Left, widget.Rect.Left, widget.Rect.Right);
            Assert.InRange(glyph.Quad.Bounds.Right, widget.Rect.Left, widget.Rect.Right);
        });
        Assert.Equal("Helvetica-Bold", FontOf(text, "brown"));
        Assert.Equal("Helvetica", FontOf(text, "lazy"));
    }

    [Fact]
    public void Baseline_shifts_set_the_text_rise_and_decorations_draw_lines_in_the_run_color()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        var field = (PdfTextField)document.AcroForm!.FindField("name")!;

        field.SetRichValue(Body
            + "<p>E = mc<span style=\"vertical-align:4pt;font-size:7pt\">2</span> "
            + "<span style=\"text-decoration:underline;color:#0000ff\">under</span> <span style=\"text-decoration:line-through\">gone</span></p></body>");

        PdfWidgetAnnotation widget = field.Widgets[0];
        string content = Encoding.Latin1.GetString(widget.GetAppearance()!.Decode().Span);
        Assert.Contains("4 Ts", content, StringComparison.Ordinal);
        Assert.Contains("0 Ts", content, StringComparison.Ordinal);
        string afterText = content[content.IndexOf("ET\n", StringComparison.Ordinal)..];
        Assert.Equal(2, afterText.Split(" re\nf\n").Length - 1);
        Assert.Contains("0 0 1 rg", afterText, StringComparison.Ordinal);
        TextPage text = TextFieldFillTests.AppearanceText(widget);
        Assert.Equal("E = mc2 under gone", text.Text);
        Assert.Equal(GlyphOf(text, "mc").Origin.Y + 4, GlyphOf(text, "2").Origin.Y, 3);
    }

    [Fact]
    public void A_value_that_is_no_longer_the_flat_text_of_the_rich_value_is_shown_as_plain_text()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        var field = (PdfTextField)document.AcroForm!.FindField("name")!;
        field.SetRichValue(Body + "<p><b>Ada</b></p></body>");
        Assert.Equal("Helvetica-Bold", FontOf(TextFieldFillTests.AppearanceText(field.Widgets[0]), "Ada"));

        // A processor that does not keep RV changed V.
        field.Dictionary[V] = new CosString("Grace"u8);
        field.WriteAppearances();

        TextPage text = TextFieldFillTests.AppearanceText(field.Widgets[0]);
        Assert.Equal("Grace", text.Text);
        Assert.Equal("Helvetica", FontOf(text, "Grace"));
    }

    [Fact]
    public void A_rich_value_that_is_not_well_formed_is_shown_as_the_plain_value_with_a_diagnostic_and_strict_mode_throws()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        var field = (PdfTextField)document.AcroForm!.FindField("name")!;
        field.Dictionary[Ff] = new CosInteger((long)PdfFieldFlags.RichText);
        field.Dictionary[RV] = new CosString("<body><p>Ada</body>"u8);
        byte[] saved = TextFieldFillTests.Save(document);

        using PdfDocument reopened = PdfDocument.Open(saved);
        var reread = (PdfTextField)reopened.AcroForm!.FindField("name")!;
        reread.WriteAppearances();
        Assert.Equal("Ada", TextFieldFillTests.AppearanceText(reread.Widgets[0]).Text);
        Diagnostic diagnostic = Assert.Single(reopened.Diagnostics);
        Assert.Equal(FormDiagnostics.RichTextInvalid.Name, diagnostic.Code);

        using PdfDocument strict = PdfDocument.Open(saved, new PdfOptions().UseStrict());
        Assert.Throws<DiagnosticException>(() => ((PdfTextField)strict.AcroForm!.FindField("name")!).WriteAppearances());
    }

    [Fact]
    public void Setting_a_plain_value_removes_the_rich_value()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        var field = (PdfTextField)document.AcroForm!.FindField("name")!;
        field.SetRichValue(Body + "<p><b>Ada</b></p></body>");

        field.SetValue("Grace");

        Assert.Null(field.RichValue);
        Assert.Equal("Grace", field.Value);
        TextPage text = TextFieldFillTests.AppearanceText(field.Widgets[0]);
        Assert.Equal("Grace", text.Text);
        Assert.Equal("Helvetica", FontOf(text, "Grace"));
    }

    [Fact]
    public void A_rich_value_that_cannot_be_stored_is_refused_and_nothing_changes()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        var field = (PdfTextField)document.AcroForm!.FindField("name")!;
        CosObject appearance = field.Widgets[0].Dictionary[new CosName("AP")];

        Assert.Throws<ArgumentNullException>(() => field.SetRichValue(null!));
        Assert.Throws<ArgumentException>(() => field.SetRichValue("<body><p>unclosed</body>"));
        Assert.Throws<ArgumentException>(() => field.SetRichValue(Body + "<p>" + new string('x', 41) + "</p></body>")); // MaxLen is 40

        Assert.Equal("Ada", field.Value);
        Assert.Null(field.RichValue);
        Assert.False(field.IsRichText);
        Assert.Same(appearance, field.Widgets[0].Dictionary[new CosName("AP")]);

        field.Dictionary[Ff] = new CosInteger((long)PdfFieldFlags.Password);
        Assert.Throws<InvalidOperationException>(() => field.SetRichValue(Body + "<p>secret</p></body>"));
    }

    [Fact]
    public void The_display_only_appearance_of_a_rich_text_field_shows_its_plain_value()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        var field = (PdfTextField)document.AcroForm!.FindField("name")!;
        field.SetRichValue(Body + "<p><i>Ada</i></p></body>");
        PdfWidgetAnnotation widget = field.Widgets[0];
        widget.Dictionary.Remove(new CosName("AP"));

        var transient = TransientAppearance.Create(widget)!;

        var extractor = new TextExtractor();
        Assert.True(widget.ProcessAppearance(transient, extractor));
        TextPage text = extractor.ToTextPage();
        Assert.Equal("Ada", text.Text);
        Assert.Equal("Helvetica", FontOf(text, "Ada"));
        Assert.False(widget.Dictionary.ContainsKey(new CosName("AP")));
    }

    private static TextGlyph GlyphOf(TextPage text, string word)
    {
        int index = text.Text.IndexOf(word, StringComparison.Ordinal);
        Assert.True(index >= 0, $"'{word}' is not in '{text.Text}'");
        return text.Glyphs.First(glyph => glyph.TextStart == index);
    }

    private static string? FontOf(TextPage text, string word) => GlyphOf(text, word).Font.BaseFont;
}
