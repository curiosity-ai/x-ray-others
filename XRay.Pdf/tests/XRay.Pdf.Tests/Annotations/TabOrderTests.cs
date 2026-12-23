using XRay.Pdf.Annotations;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Forms;
using XRay.Pdf.Objects;
using XRay.Pdf.Structure;
using XRay.Pdf.Tests.Forms;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Annotations;

/// <summary>The page's annotation tab order: the <c>Tabs</c> entry and the order it gives (ISO 32000-2 §12.5.1 and §7.7.3.3, Table 31).</summary>
public sealed class TabOrderTests
{
    private static readonly CosName Tabs = new("Tabs");
    private static readonly CosName Direction = new("Direction");
    private static readonly CosName ViewerPreferences = new("ViewerPreferences");

    [Fact]
    public void A_page_without_a_tabs_entry_has_no_tab_order_and_visits_its_annotations_in_array_order()
    {
        using PdfDocument document = Grid(out PdfPage page);

        Assert.Equal(PdfTabOrder.Unspecified, page.TabOrder);
        Assert.Equal(["D", "B", "C", "A"], Names(page.GetAnnotationsInTabOrder()));
        Assert.Empty(document.Diagnostics);
    }

    [Theory]
    [InlineData("R", PdfTabOrder.Row)]
    [InlineData("C", PdfTabOrder.Column)]
    [InlineData("S", PdfTabOrder.Structure)]
    [InlineData("A", PdfTabOrder.Annotations)]
    [InlineData("W", PdfTabOrder.Widgets)]
    public void Each_name_of_the_tabs_entry_reads_as_its_order_and_is_written_back_by_the_setter(string name, PdfTabOrder order)
    {
        using PdfDocument document = Grid(out PdfPage page);
        page.Dictionary[Tabs] = new CosName(name);
        Assert.Equal(order, page.TabOrder);

        page.Dictionary.Remove(Tabs);
        page.TabOrder = order;
        Assert.Equal(new CosName(name), page.Dictionary[Tabs]);

        using PdfDocument reopened = PdfDocument.Open(TextFieldFillTests.Save(document));
        Assert.Equal(order, reopened.Pages[0].TabOrder);
        Assert.Empty(reopened.Diagnostics);
    }

    [Fact]
    public void Setting_no_tab_order_removes_the_entry_and_a_value_outside_the_enumeration_is_refused()
    {
        using PdfDocument document = Grid(out PdfPage page);
        page.TabOrder = PdfTabOrder.Row;

        page.TabOrder = PdfTabOrder.Unspecified;

        Assert.False(page.Dictionary.ContainsKey(Tabs));
        Assert.Throws<ArgumentOutOfRangeException>(() => page.TabOrder = (PdfTabOrder)17);
        Assert.False(page.Dictionary.ContainsKey(Tabs));
    }

    [Fact]
    public void Annotations_array_and_widget_order_raise_the_saved_version_to_2_0_and_row_order_to_1_5()
    {
        using PdfDocument rows = PdfDocument.Open(Corpus.Path("jbig2-generic.pdf"));
        Assert.True(rows.Version < new PdfVersion(1, 5));
        rows.Pages[0].TabOrder = PdfTabOrder.Row;
        using PdfDocument rowsSaved = PdfDocument.Open(TextFieldFillTests.Save(rows));
        Assert.Equal(new PdfVersion(1, 5), rowsSaved.Version);

        using PdfDocument widgets = PdfDocument.Open(Corpus.Path("jbig2-generic.pdf"));
        widgets.Pages[0].TabOrder = PdfTabOrder.Widgets;
        using PdfDocument widgetsSaved = PdfDocument.Open(TextFieldFillTests.Save(widgets));
        Assert.Equal(new PdfVersion(2, 0), widgetsSaved.Version);
    }

    [Fact]
    public void A_tabs_entry_that_is_not_one_of_the_five_names_reads_as_no_order_with_a_diagnostic_and_strict_mode_throws()
    {
        using PdfDocument document = Grid(out PdfPage page);
        page.Dictionary[Tabs] = new CosName("X");
        byte[] saved = TextFieldFillTests.Save(document);

        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(PdfTabOrder.Unspecified, reopened.Pages[0].TabOrder);
        Assert.Equal(["D", "B", "C", "A"], Names(reopened.Pages[0].GetAnnotationsInTabOrder()));
        Diagnostic diagnostic = Assert.Single(reopened.Diagnostics);
        Assert.Equal(PageDiagnostics.PageTabsInvalid.Name, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);

        using PdfDocument strict = PdfDocument.Open(saved, new PdfOptions().UseStrict());
        Assert.Throws<DiagnosticException>(() => strict.Pages[0].TabOrder);
    }

    [Fact]
    public void Row_order_visits_rows_from_the_top_each_in_the_reading_direction()
    {
        using PdfDocument document = Grid(out PdfPage page);
        page.TabOrder = PdfTabOrder.Row;

        // B sits two points higher than A and D two lower than C: still one row each.
        Assert.Equal(["A", "B", "C", "D"], Names(page.GetAnnotationsInTabOrder()));

        document.Catalog[ViewerPreferences] = new CosDictionary { [Direction] = new CosName("R2L") };
        Assert.Equal(["B", "A", "D", "C"], Names(page.GetAnnotationsInTabOrder()));
    }

    [Fact]
    public void Column_order_visits_columns_in_the_reading_direction_each_from_its_top()
    {
        using PdfDocument document = Grid(out PdfPage page);
        page.TabOrder = PdfTabOrder.Column;

        Assert.Equal(["A", "C", "B", "D"], Names(page.GetAnnotationsInTabOrder()));

        document.Catalog[ViewerPreferences] = new CosDictionary { [Direction] = new CosName("R2L") };
        Assert.Equal(["B", "D", "A", "C"], Names(page.GetAnnotationsInTabOrder()));
    }

    [Theory]
    [InlineData(90, "C", "A", "D", "B")] // the page's left edge is at the top: the row at x 72 first, read upwards on the page
    [InlineData(180, "D", "C", "B", "A")]
    [InlineData(270, "B", "D", "A", "C")]
    public void Row_order_is_the_order_on_the_page_as_its_rotation_shows_it(int rotation, params string[] expected)
    {
        using PdfDocument document = Grid(out PdfPage page);
        page.TabOrder = PdfTabOrder.Row;
        page.Rotation = rotation;

        Assert.Equal(expected, Names(page.GetAnnotationsInTabOrder()));
    }

    [Fact]
    public void Widget_order_visits_the_widgets_in_array_order_and_then_the_other_annotations_in_row_order()
    {
        using PdfDocument document = Grid(out PdfPage page);
        PdfAcroForm form = document.CreateAcroForm();
        form.AddTextField("low", page, new PdfRectangle(72, 100, 172, 120));
        page.AddSquareAnnotation(new PdfRectangle(450, 700, 550, 720), new PdfAnnotationOptions().WithContents("E"));
        form.AddTextField("high", page, new PdfRectangle(72, 750, 172, 770));
        page.TabOrder = PdfTabOrder.Widgets;

        Assert.Equal(["low", "high", "A", "B", "E", "C", "D"], Names(page.GetAnnotationsInTabOrder()));

        page.TabOrder = PdfTabOrder.Annotations;
        Assert.Equal(["D", "B", "C", "A", "low", "E", "high"], Names(page.GetAnnotationsInTabOrder()));
    }

    [Fact]
    public void Structure_order_visits_the_annotations_the_structure_tree_refers_to_in_its_order_and_then_the_rest_in_array_order()
    {
        using PdfDocument document = Grid(out PdfPage page);
        IReadOnlyList<PdfAnnotation> annotations = page.Annotations;
        PdfStructureElement root = document.CreateStructureTree().AddElement("Document");
        PdfStructureElement first = root.AddElement("Annot");
        first.AddObjectReference(annotations[3].Reference!, page); // A
        PdfStructureElement section = root.AddElement("Sect");
        section.AddElement("Annot").AddObjectReference(annotations[0].Reference!, page); // D
        page.TabOrder = PdfTabOrder.Structure;

        Assert.Equal(["A", "D", "B", "C"], Names(page.GetAnnotationsInTabOrder()));

        using PdfDocument reopened = PdfDocument.Open(TextFieldFillTests.Save(document));
        Assert.Equal(PdfTabOrder.Structure, reopened.Pages[0].TabOrder);
        Assert.Equal(["A", "D", "B", "C"], Names(reopened.Pages[0].GetAnnotationsInTabOrder()));
    }

    /// <summary>
    /// A page with four square annotations in two rows and two columns, added in the order D, B, C, A:
    /// A (72..172, 700..720) and B (300..400, 702..722) above C (72..172, 600..620) and D (300..400, 598..618).
    /// </summary>
    private static PdfDocument Grid(out PdfPage page)
    {
        PdfDocument document = PdfDocument.Create();
        page = document.Pages[0];
        page.AddSquareAnnotation(new PdfRectangle(300, 598, 400, 618), new PdfAnnotationOptions().WithContents("D"));
        page.AddSquareAnnotation(new PdfRectangle(300, 702, 400, 722), new PdfAnnotationOptions().WithContents("B"));
        page.AddSquareAnnotation(new PdfRectangle(72, 600, 172, 620), new PdfAnnotationOptions().WithContents("C"));
        page.AddSquareAnnotation(new PdfRectangle(72, 700, 172, 720), new PdfAnnotationOptions().WithContents("A"));
        return document;
    }

    private static string[] Names(IReadOnlyList<PdfAnnotation> annotations) =>
        [.. annotations.Select(annotation => annotation is PdfWidgetAnnotation widget ? widget.Field!.FullyQualifiedName : annotation.Contents ?? "?")];
}
