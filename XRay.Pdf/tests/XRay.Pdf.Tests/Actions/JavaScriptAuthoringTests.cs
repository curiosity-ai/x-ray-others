using XRay.Pdf.Annotations;
using XRay.Pdf.Filters;
using XRay.Pdf.Forms;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Forms;
using XRay.Pdf.Tests.Security;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Actions;

/// <summary>
/// Authoring JavaScript actions, triggers, document-level scripts and the calculation order: ISO 32000-2 §12.6.4.17,
/// §12.6.3 (Tables 197 to 200), §7.7.4 (Table 32) and §12.7.3 (Table 224). Scripts are written, never run.
/// </summary>
public sealed class JavaScriptAuthoringTests
{
    private static readonly CosName AA = new("AA");
    private static readonly CosName CO = new("CO");
    private static readonly CosName S = new("S");

    [Fact]
    public void A_short_ascii_script_is_an_indirect_action_with_a_text_string()
    {
        using PdfDocument document = PdfDocument.Create();

        PdfJavaScriptAction action = document.CreateJavaScriptAction("app.alert(\"hi\");");

        Assert.NotNull(action.Reference);
        Assert.Equal(PdfActionKind.JavaScript, action.Kind);
        Assert.Equal("JavaScript", Assert.IsType<CosName>(action.Dictionary[S]).Value);
        Assert.Equal("app.alert(\"hi\");", Assert.IsType<CosString>(action.ScriptObject).DecodeText());
        Assert.Equal("app.alert(\"hi\");", action.Script);
    }

    [Theory]
    [InlineData(4097, false)]
    [InlineData(10, true)]
    public void A_long_or_non_ascii_script_is_a_flate_compressed_utf16_text_stream(int length, bool nonAscii)
    {
        using PdfDocument document = PdfDocument.Create();
        string script = new string('x', length) + (nonAscii ? "// café ✓" : string.Empty);

        PdfJavaScriptAction action = document.CreateJavaScriptAction(script);

        CosStream stream = Assert.IsType<CosStream>(action.ScriptObject);
        Assert.Equal(FilterNames.FlateDecode, stream.Dictionary[FilterNames.Filter]);
        byte[] decoded = document.DecodeStream(stream).ToArray();
        Assert.Equal([0xFE, 0xFF], decoded[..2]);
        Assert.Equal(script, action.Script);
    }

    [Fact]
    public void A_script_of_exactly_4096_ascii_characters_is_still_a_text_string()
    {
        using PdfDocument document = PdfDocument.Create();

        Assert.IsType<CosString>(document.CreateJavaScriptAction(new string('x', 4096)).ScriptObject);
    }

    [Fact]
    public void A_null_or_empty_script_is_rejected()
    {
        using PdfDocument document = PdfDocument.Create();

        Assert.ThrowsAny<ArgumentException>(() => document.CreateJavaScriptAction(null!));
        Assert.Throws<ArgumentException>(() => document.CreateJavaScriptAction(string.Empty));
        Assert.Throws<ArgumentException>(() => document.SetDocumentScript("init", string.Empty));
    }

    [Theory]
    [InlineData(PdfDocumentTrigger.WillClose, "WC")]
    [InlineData(PdfDocumentTrigger.WillSave, "WS")]
    [InlineData(PdfDocumentTrigger.DidSave, "DS")]
    [InlineData(PdfDocumentTrigger.WillPrint, "WP")]
    [InlineData(PdfDocumentTrigger.DidPrint, "DP")]
    public void Each_document_trigger_is_written_and_read_by_its_typed_view(PdfDocumentTrigger trigger, string key)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfJavaScriptAction action = document.CreateJavaScriptAction("1;");

        document.SetAction(trigger, action);

        PdfDocumentAdditionalActions view = document.AdditionalActions!;
        PdfAction? typed = trigger switch
        {
            PdfDocumentTrigger.WillClose => view.WillClose,
            PdfDocumentTrigger.WillSave => view.WillSave,
            PdfDocumentTrigger.DidSave => view.DidSave,
            PdfDocumentTrigger.WillPrint => view.WillPrint,
            _ => view.DidPrint,
        };
        Assert.Same(action.Dictionary, typed!.Dictionary);
        Assert.Equal(key, Assert.Single(view.Actions).Key.Value);
    }

    [Theory]
    [InlineData(PdfPageTrigger.Open, "O")]
    [InlineData(PdfPageTrigger.Close, "C")]
    public void Each_page_trigger_is_written_and_read_by_its_typed_view(PdfPageTrigger trigger, string key)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        PdfJavaScriptAction action = document.CreateJavaScriptAction("1;");

        page.SetAction(trigger, action);

        PdfPageAdditionalActions view = page.AdditionalActions!;
        Assert.Same(action.Dictionary, (trigger == PdfPageTrigger.Open ? view.Open : view.Close)!.Dictionary);
        Assert.Equal(key, Assert.Single(view.Actions).Key.Value);
    }

    [Theory]
    [InlineData(PdfFieldTrigger.Keystroke, "K")]
    [InlineData(PdfFieldTrigger.Format, "F")]
    [InlineData(PdfFieldTrigger.Validate, "V")]
    [InlineData(PdfFieldTrigger.Calculate, "C")]
    public void Each_field_trigger_is_written_and_read_by_its_typed_view(PdfFieldTrigger trigger, string key)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfTextField field = document.CreateAcroForm().AddTextField("amount", document.Pages[0], new PdfRectangle(72, 700, 172, 720));
        PdfJavaScriptAction action = document.CreateJavaScriptAction("1;");

        field.SetAction(trigger, action);

        PdfFieldAdditionalActions view = field.AdditionalActions!;
        PdfAction? typed = trigger switch
        {
            PdfFieldTrigger.Keystroke => view.Keystroke,
            PdfFieldTrigger.Format => view.Format,
            PdfFieldTrigger.Validate => view.Validate,
            _ => view.Calculate,
        };
        Assert.Same(action.Dictionary, typed!.Dictionary);
        Assert.Equal(key, Assert.Single(view.Actions).Key.Value);
    }

    [Theory]
    [InlineData(PdfAnnotationTrigger.CursorEnter, "E")]
    [InlineData(PdfAnnotationTrigger.CursorExit, "X")]
    [InlineData(PdfAnnotationTrigger.MouseDown, "D")]
    [InlineData(PdfAnnotationTrigger.MouseUp, "U")]
    [InlineData(PdfAnnotationTrigger.Focus, "Fo")]
    [InlineData(PdfAnnotationTrigger.Blur, "Bl")]
    [InlineData(PdfAnnotationTrigger.PageOpen, "PO")]
    [InlineData(PdfAnnotationTrigger.PageClose, "PC")]
    [InlineData(PdfAnnotationTrigger.PageVisible, "PV")]
    [InlineData(PdfAnnotationTrigger.PageInvisible, "PI")]
    public void Each_widget_trigger_is_written_and_read_by_its_typed_view(PdfAnnotationTrigger trigger, string key)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfWidgetAnnotation widget = Assert.Single(document.CreateAcroForm().AddTextField("name", document.Pages[0], new PdfRectangle(72, 700, 172, 720)).Widgets);
        PdfJavaScriptAction action = document.CreateJavaScriptAction("1;");

        widget.SetAction(trigger, action);

        PdfAnnotationAdditionalActions view = widget.AdditionalActions!;
        PdfAction? typed = trigger switch
        {
            PdfAnnotationTrigger.CursorEnter => view.CursorEnter,
            PdfAnnotationTrigger.CursorExit => view.CursorExit,
            PdfAnnotationTrigger.MouseDown => view.MouseDown,
            PdfAnnotationTrigger.MouseUp => view.MouseUp,
            PdfAnnotationTrigger.Focus => view.Focus,
            PdfAnnotationTrigger.Blur => view.Blur,
            PdfAnnotationTrigger.PageOpen => view.PageOpen,
            PdfAnnotationTrigger.PageClose => view.PageClose,
            PdfAnnotationTrigger.PageVisible => view.PageVisible,
            _ => view.PageInvisible,
        };
        Assert.Same(action.Dictionary, typed!.Dictionary);
        Assert.Equal(key, Assert.Single(view.Actions).Key.Value);
    }

    [Fact]
    public void The_additional_actions_dictionary_is_created_with_the_first_trigger_and_removed_with_the_last()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        Assert.False(page.Dictionary.ContainsKey(AA));

        page.SetAction(PdfPageTrigger.Open, document.CreateJavaScriptAction("1;"));
        page.SetAction(PdfPageTrigger.Close, document.CreateJavaScriptAction("2;"));
        Assert.Equal(2, page.AdditionalActions!.Dictionary.Count);

        page.SetAction(PdfPageTrigger.Open, null);
        Assert.Null(page.AdditionalActions!.Open);
        Assert.NotNull(page.AdditionalActions!.Close);

        page.SetAction(PdfPageTrigger.Close, null);
        Assert.False(page.Dictionary.ContainsKey(AA));
        Assert.Null(page.AdditionalActions);

        page.SetAction(PdfPageTrigger.Close, null);
        Assert.False(page.Dictionary.ContainsKey(AA));
        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Severity >= Diagnostics.DiagnosticSeverity.Warning);
    }

    [Fact]
    public void Setting_a_trigger_again_replaces_its_action()
    {
        using PdfDocument document = PdfDocument.Create();
        document.SetAction(PdfDocumentTrigger.WillSave, document.CreateJavaScriptAction("1;"));

        document.SetAction(PdfDocumentTrigger.WillSave, document.CreateJavaScriptAction("2;"));

        Assert.Equal("2;", Assert.IsType<PdfJavaScriptAction>(document.AdditionalActions!.WillSave).Script);
        Assert.Single(document.AdditionalActions!.Actions);
    }

    [Fact]
    public void A_damaged_additional_actions_entry_is_replaced_with_a_diagnostic()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        page.Dictionary[AA] = new CosInteger(7);

        page.SetAction(PdfPageTrigger.Open, document.CreateJavaScriptAction("1;"));

        Assert.NotNull(page.AdditionalActions!.Open);
        Assert.Equal("AdditionalActionsInvalid", Assert.Single(document.Diagnostics, diagnostic => diagnostic.Severity >= Diagnostics.DiagnosticSeverity.Warning).Code);
    }

    [Fact]
    public void An_action_of_another_document_is_rejected_by_every_setter()
    {
        using PdfDocument document = PdfDocument.Create();
        using PdfDocument other = PdfDocument.Create();
        PdfJavaScriptAction foreign = other.CreateJavaScriptAction("1;");
        PdfTextField field = document.CreateAcroForm().AddTextField("name", document.Pages[0], new PdfRectangle(72, 700, 172, 720));

        Assert.Throws<ArgumentException>(() => document.SetOpenAction(foreign));
        Assert.Throws<ArgumentException>(() => document.SetAction(PdfDocumentTrigger.WillClose, foreign));
        Assert.Throws<ArgumentException>(() => document.Pages[0].SetAction(PdfPageTrigger.Open, foreign));
        Assert.Throws<ArgumentException>(() => field.SetAction(PdfFieldTrigger.Calculate, foreign));
        Assert.Throws<ArgumentException>(() => field.Widgets[0].SetAction(PdfAnnotationTrigger.Focus, foreign));
        Assert.Null(field.AdditionalActions);
        Assert.Null(document.AdditionalActions);
    }

    [Fact]
    public void An_undefined_trigger_value_is_rejected()
    {
        using PdfDocument document = PdfDocument.Create();

        Assert.Throws<ArgumentOutOfRangeException>(() => document.SetAction((PdfDocumentTrigger)99, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Pages[0].SetAction((PdfPageTrigger)99, null));
    }

    [Fact]
    public void A_field_merged_with_its_widget_holds_field_and_annotation_triggers_in_one_dictionary()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfTextField field = document.CreateAcroForm().AddTextField("total", document.Pages[0], new PdfRectangle(72, 700, 172, 720));
        PdfWidgetAnnotation widget = Assert.Single(field.Widgets);
        Assert.Same(field.Dictionary, widget.Dictionary);

        field.SetAction(PdfFieldTrigger.Calculate, document.CreateJavaScriptAction(PdfFieldScripts.Sum("a", "b")));
        widget.SetAction(PdfAnnotationTrigger.Focus, document.CreateJavaScriptAction("1;"));

        CosDictionary aa = Assert.IsType<CosDictionary>(field.Dictionary[AA]);
        Assert.Equal(["C", "Fo"], aa.Keys.Select(key => key.Value));
        Assert.NotNull(field.AdditionalActions!.Calculate);
        Assert.NotNull(widget.AdditionalActions!.Focus);

        field.SetAction(PdfFieldTrigger.Calculate, null);
        Assert.Equal(["Fo"], aa.Keys.Select(key => key.Value));
        Assert.NotNull(widget.AdditionalActions!.Focus);
    }

    [Fact]
    public void A_field_with_separate_widgets_writes_field_triggers_to_the_field_and_annotation_triggers_to_the_widget()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        PdfRadioButtonField field = document.CreateAcroForm().AddRadioButtons("choice", [new PdfRadioButton(page, new PdfRectangle(72, 700, 86, 714), "a"), new PdfRadioButton(page, new PdfRectangle(100, 700, 114, 714), "b")]);
        PdfWidgetAnnotation widget = field.Widgets[1];
        Assert.NotSame(field.Dictionary, widget.Dictionary);

        field.SetAction(PdfFieldTrigger.Validate, document.CreateJavaScriptAction("1;"));
        widget.SetAction(PdfAnnotationTrigger.MouseUp, document.CreateJavaScriptAction("2;"));

        Assert.Equal(["V"], Assert.IsType<CosDictionary>(field.Dictionary[AA]).Keys.Select(key => key.Value));
        Assert.Equal(["U"], Assert.IsType<CosDictionary>(widget.Dictionary[AA]).Keys.Select(key => key.Value));
        Assert.False(field.Widgets[0].Dictionary.ContainsKey(AA));
    }

    [Fact]
    public void The_calculation_order_lists_the_given_fields_and_is_removed_when_empty()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfAcroForm form = document.CreateAcroForm();
        PdfTextField subtotal = form.AddTextField("subtotal", document.Pages[0], new PdfRectangle(72, 700, 172, 720));
        PdfTextField total = form.AddTextField("total", document.Pages[0], new PdfRectangle(72, 670, 172, 690));
        subtotal.SetAction(PdfFieldTrigger.Calculate, document.CreateJavaScriptAction(PdfFieldScripts.Sum("a", "b")));
        total.SetAction(PdfFieldTrigger.Calculate, document.CreateJavaScriptAction(PdfFieldScripts.Sum("subtotal", "tax")));

        form.SetCalculationOrder([subtotal, total]);

        Assert.Equal(["subtotal", "total"], form.CalculationOrder.Select(field => field.FullyQualifiedName));
        CosArray order = Assert.IsType<CosArray>(form.Dictionary[CO]);
        Assert.Equal([subtotal.Reference!, total.Reference!], order.Cast<CosReference>());

        form.SetCalculationOrder([]);
        Assert.False(form.Dictionary.ContainsKey(CO));
        Assert.Empty(form.CalculationOrder);
    }

    [Fact]
    public void The_calculation_order_rejects_fields_without_a_calculation_of_another_form_or_listed_twice()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfAcroForm form = document.CreateAcroForm();
        PdfTextField plain = form.AddTextField("plain", document.Pages[0], new PdfRectangle(72, 700, 172, 720));
        PdfTextField total = form.AddTextField("total", document.Pages[0], new PdfRectangle(72, 670, 172, 690));
        total.SetAction(PdfFieldTrigger.Calculate, document.CreateJavaScriptAction(PdfFieldScripts.Sum("plain")));
        using PdfDocument other = PdfDocument.Create();
        PdfTextField foreign = other.CreateAcroForm().AddTextField("total", other.Pages[0], new PdfRectangle(72, 670, 172, 690));
        foreign.SetAction(PdfFieldTrigger.Calculate, other.CreateJavaScriptAction("1;"));

        Assert.Throws<ArgumentException>(() => form.SetCalculationOrder([plain]));
        Assert.Throws<ArgumentException>(() => form.SetCalculationOrder([foreign]));
        Assert.Throws<ArgumentException>(() => form.SetCalculationOrder([total, total]));
        Assert.Throws<ArgumentNullException>(() => form.SetCalculationOrder(null!));
        Assert.False(form.Dictionary.ContainsKey(CO));
    }

    [Fact]
    public void Document_scripts_are_added_replaced_and_removed_in_the_javascript_name_tree()
    {
        using PdfDocument document = PdfDocument.Create();

        document.SetDocumentScript("init", "var rate = 0.2;");
        document.SetDocumentScript("helpers", "function f() {}");
        document.SetDocumentScript("init", "var rate = 0.25;");

        IReadOnlyList<KeyValuePair<CosString, PdfJavaScriptAction>> scripts = document.Names!.JavaScriptActions;
        Assert.Equal(["helpers", "init"], scripts.Select(entry => entry.Key.DecodeText()));
        Assert.Equal("var rate = 0.25;", scripts[1].Value.Script);

        Assert.True(document.RemoveDocumentScript("init"));
        Assert.False(document.RemoveDocumentScript("init"));
        Assert.Equal(["helpers"], document.Names!.JavaScriptActions.Select(entry => entry.Key.DecodeText()));

        Assert.True(document.RemoveDocumentScript("helpers"));
        Assert.Null(document.Names!.JavaScript);
        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Severity >= Diagnostics.DiagnosticSeverity.Warning);
    }

    [Fact]
    public void The_open_action_is_set_and_removed_and_removing_it_keeps_an_open_destination()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfJavaScriptAction action = document.CreateJavaScriptAction("1;");

        document.SetOpenAction(action);
        Assert.Same(action.Dictionary, document.OpenAction!.Dictionary);

        document.SetOpenAction(null);
        Assert.Null(document.OpenAction);
        Assert.False(document.Catalog.ContainsKey(new CosName("OpenAction")));

        var destination = new CosArray([document.Pages[0].Reference!, new CosName("Fit")]);
        document.Catalog[new CosName("OpenAction")] = destination;
        document.SetOpenAction(null);
        Assert.NotNull(document.OpenDestination);
    }

    [Fact]
    public void Scripts_written_on_every_owner_read_back_through_the_typed_views_after_a_save()
    {
        byte[] saved = BuildScriptedForm();

        using PdfDocument reopened = PdfDocument.Open(saved);
        PdfAcroForm form = reopened.AcroForm!;
        PdfField price = form.FindField("price")!;
        PdfTerminalField total = Assert.IsAssignableFrom<PdfTerminalField>(form.FindField("total"));
        Assert.Equal("AFNumber_Format(2, 0, 0, 0, \"$\", true);", Script(price.AdditionalActions!.Format));
        Assert.Equal("AFNumber_Keystroke(2, 0, 0, 0, \"$\", true);", Script(price.AdditionalActions!.Keystroke));
        Assert.Equal("AFRange_Validate(true, 0, true, 1000);", Script(price.AdditionalActions!.Validate));
        Assert.Equal("AFSimple_Calculate(\"SUM\", new Array(\"price\", \"tax\"));", Script(total.AdditionalActions!.Calculate));
        Assert.Equal("this.getField(\"total\").setFocus();", Script(total.Widgets[0].AdditionalActions!.Focus));
        Assert.Equal(["total"], form.CalculationOrder.Select(field => field.FullyQualifiedName));
        Assert.Equal("console.println(\"opened\");", Script(reopened.OpenAction));
        Assert.Equal("console.println(\"saving\");", Script(reopened.AdditionalActions!.WillSave));
        Assert.Equal("console.println(\"page\");", Script(reopened.Pages[0].AdditionalActions!.Open));
        KeyValuePair<CosString, PdfJavaScriptAction> library = Assert.Single(reopened.Names!.JavaScriptActions);
        Assert.Equal(("library", "var taxRate = 0.2; // ✓"), (library.Key.DecodeText(), library.Value.Script));
        Assert.DoesNotContain(reopened.Diagnostics, diagnostic => diagnostic.Severity >= Diagnostics.DiagnosticSeverity.Warning);
    }

    [Fact]
    public void A_document_with_existing_actions_reads_them_unchanged_after_scripts_are_added()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("actions-all.pdf"));
        string[] before = Describe(document);
        document.SetDocumentScript("added", "1;");

        using PdfDocument reopened = PdfDocument.Open(TextFieldFillTests.Save(document));

        Assert.Equal(before, Describe(reopened));
        Assert.IsType<PdfGoToAction>(reopened.OpenAction);
        Assert.Contains(reopened.Names!.JavaScriptActions, entry => entry.Key.DecodeText() == "added");
    }

    [Fact]
    public void Sanitizing_removes_everything_the_authoring_api_writes()
    {
        using PdfDocument document = PdfDocument.Open(BuildScriptedForm());

        PdfSanitization result = document.Sanitize(new PdfSanitizeOptions().WithActions(PdfSanitizeActions.JavaScript));
        using PdfDocument reopened = PdfDocument.Open(TextFieldFillTests.Save(document, result.CreateSaveOptions()));

        Assert.Contains(result.Removed, line => line.StartsWith("calculation order entries (CO)", StringComparison.Ordinal));
        Assert.Null(reopened.OpenAction);
        Assert.Null(reopened.AdditionalActions);
        Assert.Null(reopened.Pages[0].AdditionalActions);
        Assert.Null(reopened.Names?.JavaScript);
        Assert.All(reopened.AcroForm!.AllFields, field => Assert.Null(field.AdditionalActions));
        Assert.Empty(reopened.AcroForm!.CalculationOrder);
        Assert.False(reopened.AcroForm!.Dictionary.ContainsKey(CO));
        foreach (CosDictionary dictionary in SanitizeTests.ReachableDictionaries(reopened))
        {
            Assert.False(reopened.Resolve(dictionary.GetValueOrDefault(S)) is CosName { Value: "JavaScript" }, "A JavaScript action is still reachable.");
            Assert.False(dictionary.ContainsKey(AA), "An additional-actions dictionary is still reachable.");
            Assert.False(dictionary.ContainsKey(new CosName("JS")), "A script is still reachable.");
        }
    }

    /// <summary>A form using every setter: field, widget, page and document triggers, the calculation order, an open action and a document script.</summary>
    internal static byte[] BuildScriptedForm()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        PdfAcroForm form = document.CreateAcroForm();
        PdfTextField price = form.AddTextField("price", page, new PdfRectangle(72, 700, 172, 720));
        PdfTextField total = form.AddTextField("total", page, new PdfRectangle(72, 670, 172, 690));
        (string keystroke, string format) = PdfFieldScripts.Number(2, currency: "$");
        price.SetAction(PdfFieldTrigger.Keystroke, document.CreateJavaScriptAction(keystroke));
        price.SetAction(PdfFieldTrigger.Format, document.CreateJavaScriptAction(format));
        price.SetAction(PdfFieldTrigger.Validate, document.CreateJavaScriptAction(PdfFieldScripts.RangeValidate(0, 1000)));
        total.SetAction(PdfFieldTrigger.Calculate, document.CreateJavaScriptAction(PdfFieldScripts.Sum("price", "tax")));
        total.Widgets[0].SetAction(PdfAnnotationTrigger.Focus, document.CreateJavaScriptAction("this.getField(\"total\").setFocus();"));
        form.SetCalculationOrder([total]);
        document.SetOpenAction(document.CreateJavaScriptAction("console.println(\"opened\");"));
        document.SetAction(PdfDocumentTrigger.WillSave, document.CreateJavaScriptAction("console.println(\"saving\");"));
        page.SetAction(PdfPageTrigger.Open, document.CreateJavaScriptAction("console.println(\"page\");"));
        document.SetDocumentScript("library", "var taxRate = 0.2; // ✓");
        return TextFieldFillTests.Save(document);
    }

    private static string? Script(PdfAction? action) => Assert.IsType<PdfJavaScriptAction>(action).Script;

    private static string[] Describe(PdfDocument document) =>
    [
        $"open {document.OpenAction?.ActionType.Value}",
        .. (document.AdditionalActions?.Actions ?? []).Select(entry => $"document {entry.Key.Value} {entry.Value.ActionType.Value}"),
        .. document.Pages.SelectMany((page, index) => (page.AdditionalActions?.Actions ?? []).Select(entry => $"page {index} {entry.Key.Value} {entry.Value.ActionType.Value}")),
        .. (document.Names?.JavaScriptActions ?? []).Where(entry => entry.Key.DecodeText() != "added").Select(entry => $"script {entry.Key.DecodeText()} {entry.Value.Script}"),
    ];
}
