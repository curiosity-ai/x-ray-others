using XRay.Pdf.Annotations;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Forms;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Tests.Forms;

/// <summary>Removing and renaming fields (issue 678 upstream; ISO 32000-2 §12.7.3, §12.7.4.1, §12.7.4.2), read back after a save.</summary>
public sealed class FieldRemovalTests
{
    private static readonly CosName CO = new("CO");

    [Fact]
    public void Removing_a_terminal_field_takes_its_widget_off_the_page_and_the_field_out_of_fields_and_the_calculation_order()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        PdfAcroForm form = document.CreateAcroForm();
        PdfTextField total = form.AddTextField("total", page, new PdfRectangle(72, 700, 272, 724));
        PdfTextField tax = form.AddTextField("tax", page, new PdfRectangle(72, 660, 272, 684));
        form.Dictionary[CO] = new CosArray([total.Reference!, tax.Reference!]);

        Assert.True(form.RemoveField(total));

        Assert.False(form.RemoveField(total)); // already gone
        using PdfDocument reopened = PdfDocument.Open(TextFieldFillTests.Save(document));
        PdfAcroForm reread = reopened.AcroForm!;
        Assert.Equal(["tax"], reread.AllFields.Select(field => field.FullyQualifiedName));
        Assert.Equal(["tax"], reread.CalculationOrder.Select(field => field.FullyQualifiedName));
        Assert.Same(Assert.IsType<PdfTextField>(reread.FindField("tax")).Widgets[0], Assert.Single(reopened.Pages[0].Annotations));
        Assert.DoesNotContain(reopened.Diagnostics, diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
    }

    [Fact]
    public void Removing_a_non_terminal_field_removes_its_whole_subtree_and_keeps_an_emptied_parent()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        PdfAcroForm form = document.CreateAcroForm();
        form.AddTextField("person.address.zip", page, new PdfRectangle(72, 700, 172, 720));
        form.AddTextField("person.address.city", page, new PdfRectangle(72, 670, 172, 690));
        PdfCheckBoxField subscribed = form.AddCheckBox("person.subscribed", page, new PdfRectangle(72, 640, 86, 654));
        form.AddTextField("note", page, new PdfRectangle(72, 610, 172, 630));
        PdfField city = form.FindField("person.address.city")!;
        form.Dictionary[CO] = new CosArray([city.Reference!, subscribed.Reference!]);

        Assert.True(form.RemoveField(form.FindField("person.address")!));
        Assert.Equal(["person", "person.subscribed", "note"], form.AllFields.Select(field => field.FullyQualifiedName));
        Assert.Equal(["person.subscribed"], form.CalculationOrder.Select(field => field.FullyQualifiedName));

        Assert.True(form.RemoveField(form.FindField("person.subscribed")!));

        using PdfDocument reopened = PdfDocument.Open(TextFieldFillTests.Save(document));
        PdfAcroForm reread = reopened.AcroForm!;
        PdfField person = Assert.Single(reread.Fields, field => field.FullyQualifiedName == "person");
        Assert.Empty((CosArray)reopened.Resolve(person.Dictionary[new CosName("Kids")])!); // kept, without kids
        Assert.Empty(reread.CalculationOrder);
        Assert.Single(reopened.Pages[0].Annotations);
    }

    [Fact]
    public void Removing_a_radio_group_takes_every_button_off_every_page()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage second = document.Pages.Add(new PdfRectangle(0, 0, 612, 792));
        PdfAcroForm form = document.CreateAcroForm();
        PdfRadioButtonField radio = form.AddRadioButtons("choice", [
            new PdfRadioButton(document.Pages[0], new PdfRectangle(72, 700, 86, 714), "a"),
            new PdfRadioButton(second, new PdfRectangle(72, 700, 86, 714), "b")]);

        Assert.True(form.RemoveField(radio));

        Assert.Empty(form.AllFields);
        Assert.Empty(document.Pages[0].Annotations);
        Assert.Empty(second.Annotations);
    }

    [Fact]
    public void Removing_a_signed_signature_field_through_the_general_overload_clears_the_signature_flags()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfAcroForm form = document.CreateAcroForm();
        PdfSignatureField signature = form.AddSignatureField("sign", document.Pages[0], new PdfRectangle(72, 72, 272, 122));
        Assert.Equal(PdfSignatureFlags.SignaturesExist, form.SignatureFlags);

        Assert.True(form.RemoveField((PdfField)signature));

        Assert.Equal(PdfSignatureFlags.None, form.SignatureFlags);
        Assert.Empty(document.Pages[0].Annotations);
    }

    [Fact]
    public void A_widget_no_page_lists_is_reported_and_the_field_is_still_removed()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        PdfAcroForm form = document.CreateAcroForm();
        PdfTextField field = form.AddTextField("orphan", page, new PdfRectangle(72, 700, 272, 724));
        page.Dictionary.Remove(new CosName("Annots")); // Fields lists the widget; no Annots does
        PdfTextField reread = Assert.IsType<PdfTextField>(form.FindField("orphan"));

        Assert.True(form.RemoveField(reread));

        Assert.Empty(form.AllFields);
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Kind == FormDiagnostics.FieldRemovalInconsistent);
        _ = field;
    }

    [Fact]
    public void Renaming_changes_the_partial_name_and_the_descendants_fully_qualified_names()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        PdfAcroForm form = document.CreateAcroForm();
        form.AddTextField("person.zip", page, new PdfRectangle(72, 700, 172, 720));
        form.AddTextField("person.city", page, new PdfRectangle(72, 670, 172, 690));
        form.AddTextField("buyer", page, new PdfRectangle(72, 640, 172, 660));

        Assert.True(form.RenameField(form.FindField("person")!, "seller"));
        Assert.True(form.RenameField(form.FindField("seller.zip")!, "postcode"));
        Assert.True(form.RenameField(form.FindField("seller.postcode")!, "postcode")); // unchanged

        using PdfDocument reopened = PdfDocument.Open(TextFieldFillTests.Save(document));
        Assert.Equal(["seller", "seller.postcode", "seller.city", "buyer"], reopened.AcroForm!.AllFields.Select(field => field.FullyQualifiedName));
    }

    [Fact]
    public void Renaming_refuses_a_sibling_name_and_rejects_a_dotted_or_empty_name()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        PdfAcroForm form = document.CreateAcroForm();
        form.AddTextField("person.zip", page, new PdfRectangle(72, 700, 172, 720));
        form.AddTextField("person.city", page, new PdfRectangle(72, 670, 172, 690));
        form.AddTextField("zip", page, new PdfRectangle(72, 640, 172, 660));
        PdfField city = form.FindField("person.city")!;

        Assert.False(form.RenameField(city, "zip")); // person.zip exists
        Assert.True(form.RenameField(form.FindField("zip")!, "city")); // a root "city" does not collide with person.city
        Assert.Throws<ArgumentException>(() => form.RenameField(city, "a.b"));
        Assert.Throws<ArgumentException>(() => form.RenameField(city, string.Empty));
        Assert.Equal(["person", "person.zip", "person.city", "city"], form.AllFields.Select(field => field.FullyQualifiedName));
    }

    [Fact]
    public void A_field_of_another_form_is_neither_removed_nor_renamed()
    {
        using PdfDocument one = PdfDocument.Create();
        using PdfDocument other = PdfDocument.Create();
        PdfTextField foreign = other.CreateAcroForm().AddTextField("x", other.Pages[0], new PdfRectangle(0, 0, 10, 10));
        PdfAcroForm form = one.CreateAcroForm();

        Assert.False(form.RemoveField(foreign));
        Assert.False(form.RenameField(foreign, "y"));
        Assert.Single(other.AcroForm!.AllFields);
    }

    [Fact]
    public void Push_buttons_and_unsigned_signature_fields_regenerate_their_appearance_after_a_resize()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfAcroForm form = document.CreateAcroForm();
        PdfPushButtonField button = form.AddPushButton("go", document.Pages[0], new PdfRectangle(72, 700, 172, 724), new PdfFieldOptions().WithCaption("Go"));
        PdfSignatureField signature = form.AddSignatureField("sign", document.Pages[0], new PdfRectangle(72, 72, 272, 122));

        button.Widgets[0].Rect = new PdfRectangle(72, 700, 272, 740);
        button.WriteAppearances();
        signature.Widgets[0].Rect = new PdfRectangle(72, 72, 172, 92);
        signature.WriteAppearances();

        Assert.Equal(new PdfRectangle(0, 0, 200, 40), BoundingBox(document, button.Widgets[0]));
        Assert.Equal(new PdfRectangle(0, 0, 100, 20), BoundingBox(document, signature.Widgets[0]));
    }

    private static PdfRectangle BoundingBox(PdfDocument document, PdfWidgetAnnotation widget)
    {
        var ap = (CosDictionary)document.Resolve(widget.Dictionary[new CosName("AP")])!;
        var normal = (CosStream)document.Resolve(ap[new CosName("N")])!;
        var box = (CosArray)document.Resolve(normal.Dictionary[new CosName("BBox")])!;
        double[] values = [.. box.Select(value => ((CosNumber)document.Resolve(value)!).ToDouble())];
        return new PdfRectangle(values[0], values[1], values[2], values[3]);
    }
}
