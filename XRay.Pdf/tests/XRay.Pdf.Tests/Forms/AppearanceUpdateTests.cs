using System.Text;
using XRay.Pdf.Annotations;
using XRay.Pdf.Forms;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Writing;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Forms;

/// <summary>
/// Updating an existing appearance stream to reflect a new field value, when the form asks for it
/// (<see cref="PdfAcroForm.UpdateExistingAppearances"/>): the content from <c>/Tx BMC</c> to the matching <c>EMC</c> is replaced
/// and the rest of the stream kept (ISO 32000-2 §12.7.4.3).
/// </summary>
public sealed class AppearanceUpdateTests
{
    private static readonly CosName AP = new("AP");
    private static readonly CosName N = new("N");
    private static readonly CosName Font = new("Font");
    private static readonly CosName Resources = new("Resources");
    private static readonly CosName Helv = new("Helv");

    private const string Before = "q 1 1 0 rg 0 0 200 20 re f Q\n";
    private const string After = "\nq 0 0 1 RG 0.5 0.5 199 19 re S Q\n";

    [Fact]
    public void Setting_a_value_replaces_the_content_from_tx_bmc_to_the_matching_emc_and_keeps_the_rest_of_the_stream()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        document.AcroForm!.UpdateExistingAppearances = true;
        var field = (PdfTextField)document.AcroForm.FindField("name")!;

        // The variable text holds a nested marked-content sequence: the EMC that ends it is the second one.
        CosReference original = GiveAppearance(document, field, Before + "/Tx BMC /Span BMC BT /Helv 12 Tf 2 5 Td (Ada) Tj ET EMC EMC" + After, stream =>
            stream.Dictionary[new CosName("StructParent")] = new CosInteger(7));

        field.SetValue("Grace");

        using PdfDocument reopened = PdfDocument.Open(TextFieldFillTests.Save(document));
        PdfWidgetAnnotation widget = ((PdfTextField)reopened.AcroForm!.FindField("name")!).Widgets[0];
        PdfFormXObject appearance = widget.GetAppearance()!;
        string content = Encoding.Latin1.GetString(appearance.Decode().Span);
        Assert.StartsWith(Before + "/Tx BMC\nq\n", content, StringComparison.Ordinal);
        Assert.EndsWith("Q\nEMC\n" + After, content, StringComparison.Ordinal);
        Assert.Equal(1, Count(content, "/Tx BMC"));
        Assert.Equal(1, Count(content, "EMC"));
        Assert.DoesNotContain("(Ada)", content, StringComparison.Ordinal);
        Assert.Equal("Grace", TextFieldFillTests.AppearanceText(widget).Text);
        Assert.Equal(new PdfRectangle(0, 0, 200, 20), appearance.BoundingBox);
        Assert.Equal(new CosInteger(7), appearance.Dictionary[new CosName("StructParent")]);

        // The stream that was updated is a new object: the original still shows the old value.
        Assert.NotEqual(original, appearance.Reference);
        Assert.Contains("(Ada)", Encoding.Latin1.GetString(reopened.DecodeStream((CosStream)reopened.Resolve(original)!).Span), StringComparison.Ordinal);
        (int exitCode, string output) = ExternalTool.Run("qpdf", TextFieldFillTests.Save(document), "--check");
        Assert.True(exitCode == 0, output);
    }

    [Fact]
    public void An_appearance_without_tx_marked_content_gets_the_new_text_appended_to_its_end()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        document.AcroForm!.UpdateExistingAppearances = true;
        var field = (PdfTextField)document.AcroForm.FindField("name")!;
        GiveAppearance(document, field, Before.TrimEnd('\n'));

        field.SetValue("Grace");

        PdfWidgetAnnotation widget = field.Widgets[0];
        string content = Encoding.Latin1.GetString(widget.GetAppearance()!.Decode().Span);
        Assert.StartsWith(Before + "/Tx BMC\nq\n", content, StringComparison.Ordinal);
        Assert.EndsWith("ET\nQ\nEMC\n", content, StringComparison.Ordinal);
        Assert.Equal("Grace", TextFieldFillTests.AppearanceText(widget).Text);
    }

    [Fact]
    public void Resources_the_stream_already_has_are_left_intact_and_the_font_is_added_under_a_name_the_stream_does_not_use()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        document.AcroForm!.UpdateExistingAppearances = true;
        var field = (PdfTextField)document.AcroForm.FindField("name")!;
        CosReference courier = document.AddObject(new CosDictionary
        {
            [new CosName("Type")] = Font,
            [new CosName("Subtype")] = new CosName("Type1"),
            [new CosName("BaseFont")] = new CosName("Courier"),
        });
        var shared = new CosDictionary { [Font] = new CosDictionary { [Helv] = courier }, [new CosName("ProcSet")] = new CosArray([new CosName("PDF")]) };
        CosReference sharedReference = document.AddObject(shared);
        GiveAppearance(document, field, "/Tx BMC BT /Helv 12 Tf 2 5 Td (Ada) Tj ET EMC", stream => stream.Dictionary[Resources] = sharedReference);

        field.SetValue("Grace");

        PdfWidgetAnnotation widget = field.Widgets[0];
        PdfFormXObject appearance = widget.GetAppearance()!;
        var resources = (CosDictionary)document.Resolve(appearance.Dictionary[Resources])!;
        var fonts = (CosDictionary)document.Resolve(resources[Font])!;

        // The stream's own /Helv (Courier) stays; the default resources' /Helv (Helvetica), which the text is measured in, is /Helv1.
        Assert.Equal(courier, fonts[Helv]);
        Assert.Equal(new CosReference(5, 0), fonts[new CosName("Helv1")]);
        Assert.True(resources.ContainsKey(new CosName("ProcSet")));
        Assert.Contains("/Helv1 12 Tf", Encoding.Latin1.GetString(appearance.Decode().Span), StringComparison.Ordinal);
        Assert.All(TextFieldFillTests.AppearanceText(widget).Glyphs, glyph => Assert.Equal("Helvetica", glyph.Font.BaseFont));

        // The resource dictionary other streams may share is not changed.
        Assert.Single((CosDictionary)shared[Font]);
    }

    [Fact]
    public void A_bounding_box_that_does_not_start_at_the_origin_is_where_the_new_text_is_laid_out()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        document.AcroForm!.UpdateExistingAppearances = true;
        var field = (PdfTextField)document.AcroForm.FindField("name")!;
        GiveAppearance(document, field, "/Tx BMC EMC", stream =>
            stream.Dictionary[new CosName("BBox")] = new CosArray([new CosInteger(100), new CosInteger(40), new CosInteger(300), new CosInteger(60)]));

        field.SetValue("Grace");

        PdfWidgetAnnotation widget = field.Widgets[0];
        Assert.Equal(new PdfRectangle(100, 40, 300, 60), widget.GetAppearance()!.BoundingBox);
        var text = TextFieldFillTests.AppearanceText(widget);
        Assert.Equal("Grace", text.Text);
        Assert.All(text.Glyphs, glyph =>
        {
            Assert.InRange(glyph.Quad.Bounds.Left, widget.Rect.Left, widget.Rect.Right);
            Assert.InRange(glyph.Quad.Bounds.Bottom, widget.Rect.Bottom, widget.Rect.Top);
        });
        Assert.Equal(widget.Rect.Left + 3, text.Glyphs[0].Origin.X, 3);
    }

    [Theory]
    [InlineData("BT /Helv 12 Tf 2 5 Td (Old) Tj ET", 200, 20)] // text outside any Tx marked content
    [InlineData("/Tx BMC BT /Helv 12 Tf 2 5 Td (Old) Tj ET EMC", 100, 10)] // a bounding box of another size than the widget
    public void An_appearance_that_cannot_be_updated_faithfully_is_replaced_by_a_new_one(string content, int width, int height)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        document.AcroForm!.UpdateExistingAppearances = true;
        var field = (PdfTextField)document.AcroForm.FindField("name")!;
        GiveAppearance(document, field, "0 1 0 rg 0 0 5 5 re f\n" + content, stream =>
            stream.Dictionary[new CosName("BBox")] = new CosArray([new CosInteger(0), new CosInteger(0), new CosInteger(width), new CosInteger(height)]));

        field.SetValue("New");

        PdfWidgetAnnotation widget = field.Widgets[0];
        PdfFormXObject appearance = widget.GetAppearance()!;
        Assert.Equal("New", TextFieldFillTests.AppearanceText(widget).Text);
        Assert.Equal(new PdfRectangle(0, 0, 200, 20), appearance.BoundingBox);
        Assert.StartsWith("/Tx BMC", Encoding.Latin1.GetString(appearance.Decode().Span), StringComparison.Ordinal);
    }

    [Fact]
    public void Writing_appearances_replaces_the_whole_appearance_where_setting_a_value_updates_it()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        document.AcroForm!.UpdateExistingAppearances = true;
        var field = (PdfTextField)document.AcroForm.FindField("name")!;
        GiveAppearance(document, field, Before + "/Tx BMC EMC");

        field.SetValue("Grace");
        Assert.StartsWith(Before, Encoding.Latin1.GetString(field.Widgets[0].GetAppearance()!.Decode().Span), StringComparison.Ordinal);

        field.WriteAppearances();
        string content = Encoding.Latin1.GetString(field.Widgets[0].GetAppearance()!.Decode().Span);
        Assert.StartsWith("/Tx BMC", content, StringComparison.Ordinal);
        Assert.Equal("Grace", TextFieldFillTests.AppearanceText(field.Widgets[0]).Text);
    }

    [Fact]
    public void A_combo_box_selection_updates_the_existing_appearance_too()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        document.AcroForm!.UpdateExistingAppearances = true;
        PdfComboBoxField combo = document.AcroForm.TerminalFields.OfType<PdfComboBoxField>().First();
        PdfWidgetAnnotation widget = combo.Widgets[0];
        PdfRectangle rect = widget.Rect;
        var stream = new CosStream(
            new CosDictionary
            {
                [new CosName("Type")] = new CosName("XObject"),
                [new CosName("Subtype")] = new CosName("Form"),
                [new CosName("BBox")] = new CosArray([new CosInteger(0), new CosInteger(0), new CosReal(rect.Width), new CosReal(rect.Height)]),
            },
            Encoding.Latin1.GetBytes("q 0.9 g 0 0 500 500 re f Q\n/Tx BMC EMC"));
        widget.Dictionary[AP] = new CosDictionary { [N] = document.AddObject(stream) };

        combo.SetSelectedIndices([0]);

        string content = Encoding.Latin1.GetString(widget.GetAppearance()!.Decode().Span);
        Assert.StartsWith("q 0.9 g 0 0 500 500 re f Q\n/Tx BMC\nq\n", content, StringComparison.Ordinal);
        Assert.Equal(combo.Options[0].DisplayText, TextFieldFillTests.AppearanceText(widget).Text);
    }

    [Fact]
    public void Unless_the_form_asks_for_updates_setting_a_value_builds_the_whole_appearance_anew()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("acroform-fields.pdf"));
        Assert.False(document.AcroForm!.UpdateExistingAppearances);
        var field = (PdfTextField)document.AcroForm.FindField("name")!;
        GiveAppearance(document, field, Before + "/Tx BMC EMC" + After);

        field.SetValue("Grace");

        string content = Encoding.Latin1.GetString(field.Widgets[0].GetAppearance()!.Decode().Span);
        Assert.StartsWith("/Tx BMC", content, StringComparison.Ordinal);
        Assert.DoesNotContain("1 1 0 rg", content, StringComparison.Ordinal);
        Assert.Equal("Grace", TextFieldFillTests.AppearanceText(field.Widgets[0]).Text);
    }

    /// <summary>Gives the field's first widget a normal appearance of its own with <paramref name="content"/>, 200 by 20, with the form's Helvetica as /Helv.</summary>
    private static CosReference GiveAppearance(PdfDocument document, PdfTextField field, string content, Action<CosStream>? configure = null)
    {
        var stream = new CosStream(
            new CosDictionary
            {
                [new CosName("Type")] = new CosName("XObject"),
                [new CosName("Subtype")] = new CosName("Form"),
                [new CosName("BBox")] = new CosArray([new CosInteger(0), new CosInteger(0), new CosInteger(200), new CosInteger(20)]),
                [Resources] = new CosDictionary { [Font] = new CosDictionary { [Helv] = new CosReference(5, 0) } },
            },
            Encoding.Latin1.GetBytes(content));
        configure?.Invoke(stream);
        CosReference reference = document.AddObject(stream);
        field.Widgets[0].Dictionary[AP] = new CosDictionary { [N] = reference };
        return reference;
    }

    private static int Count(string text, string value)
    {
        int count = 0;
        for (int index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
