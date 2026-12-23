using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Forms;
using XRay.Pdf.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Forms;

/// <summary>
/// <see cref="PdfAcroForm.Recalculate"/>: the recognized <c>AFSimple_Calculate</c> calls run in C# in calculation order
/// (ISO 32000-2 §12.7.3, Table 224, <c>CO</c>; §12.6.3, Table 199), and every other script is reported and left alone.
/// </summary>
public sealed class FormCalculationTests
{
    [Theory]
    [InlineData("SUM", "9")]
    [InlineData("PRD", "24")]
    [InlineData("AVG", "3")]
    [InlineData("MIN", "2")]
    [InlineData("MAX", "4")]
    public void Each_simple_function_computes_over_its_operands(string function, string expected)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfAcroForm form = document.CreateAcroForm();
        Text(form, "a", "2");
        Text(form, "b", "3");
        Text(form, "c", "4");
        PdfTextField result = Calculated(document, form, "result", $"AFSimple_Calculate(\"{function}\", new Array(\"a\", \"b\", \"c\"));");
        form.SetCalculationOrder([result]);

        PdfFormCalculation calculation = form.Recalculate();

        Assert.Equal(expected, result.Value);
        Assert.Equal(["result"], Names(calculation.Calculated));
        Assert.Empty(calculation.Unrecognized);
        Assert.Equal(expected, TextFieldFillTests.AppearanceText(Assert.Single(result.Widgets)).Text);
    }

    [Theory]
    [InlineData("SUM", "5")]
    [InlineData("PRD", "0")]
    [InlineData("AVG", "2.5")]
    [InlineData("MIN", "0")]
    [InlineData("MAX", "5")]
    public void Empty_and_non_numeric_operands_count_as_zero(string function, string expected)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfAcroForm form = document.CreateAcroForm();
        Text(form, "a", "5");
        Text(form, "b", null);
        PdfTextField result = Calculated(document, form, "result", $"AFSimple_Calculate(\"{function}\", [\"a\", \"b\"])");
        form.SetCalculationOrder([result]);

        form.Recalculate();

        Assert.Equal(expected, result.Value);
    }

    [Fact]
    public void A_three_level_chain_computes_in_calculation_order()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfAcroForm form = document.CreateAcroForm();
        Text(form, "qty1", "2");
        Text(form, "price1", "10.10");
        Text(form, "qty2", "3");
        Text(form, "price2", "0.1");
        Text(form, "tax", "1.5");
        PdfTextField line1 = Calculated(document, form, "line1", PdfFieldScripts.Product("qty1", "price1"));
        PdfTextField line2 = Calculated(document, form, "line2", PdfFieldScripts.Product("qty2", "price2"));
        PdfTextField subtotal = Calculated(document, form, "subtotal", PdfFieldScripts.Sum("line1", "line2"));
        PdfTextField total = Calculated(document, form, "total", PdfFieldScripts.Sum("subtotal", "tax"));
        form.SetCalculationOrder([line1, line2, subtotal, total]);

        PdfFormCalculation calculation = form.Recalculate();

        // 3 × 0.1 is 0.30000000000000004 in binary; the six-decimal rounding writes 0.3, as Acrobat shows it.
        Assert.Equal(["20.2", "0.3", "20.5", "22"], new[] { line1, line2, subtotal, total }.Select(field => field.Value));
        Assert.Equal(["line1", "line2", "subtotal", "total"], Names(calculation.Calculated));
    }

    [Fact]
    public void A_field_listed_before_its_operand_reads_the_operand_as_it_was()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfAcroForm form = document.CreateAcroForm();
        Text(form, "a", "1");
        PdfTextField subtotal = Calculated(document, form, "subtotal", PdfFieldScripts.Sum("a"), "7");
        PdfTextField total = Calculated(document, form, "total", PdfFieldScripts.Sum("subtotal"));
        form.SetCalculationOrder([total, subtotal]);

        form.Recalculate();

        Assert.Equal(("7", "1"), (total.Value, subtotal.Value));
        form.Recalculate();
        Assert.Equal("1", total.Value);
    }

    [Fact]
    public void A_field_computed_from_itself_is_computed_once()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfAcroForm form = document.CreateAcroForm();
        Text(form, "a", "2");
        PdfTextField x = Calculated(document, form, "x", PdfFieldScripts.Sum("x", "a"), "5");
        form.SetCalculationOrder([x]);

        form.Recalculate();

        Assert.Equal("7", x.Value);
    }

    [Fact]
    public void An_unrecognized_script_is_reported_and_left_alone()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfAcroForm form = document.CreateAcroForm();
        Text(form, "a", "2");
        string script = "event.value = this.getField(\"a\").value * 2; // doubled, with a comment that runs past eighty characters";
        PdfTextField doubled = Calculated(document, form, "doubled", script, "0");
        PdfTextField trailing = Calculated(document, form, "trailing", PdfFieldScripts.Sum("a") + " event.value = 1;", "0");
        form.SetCalculationOrder([doubled, trailing]);

        PdfFormCalculation calculation = form.Recalculate();

        Assert.Equal(("0", "0"), (doubled.Value, trailing.Value));
        Assert.Empty(calculation.Calculated);
        Assert.Equal(["doubled", "trailing"], Names(calculation.Unrecognized));
        Diagnostic[] reported = [.. document.Diagnostics.Where(diagnostic => diagnostic.Code == "FormScriptNotRecognized")];
        Assert.Equal(2, reported.Length);
        Assert.All(reported, diagnostic => Assert.Equal(DiagnosticSeverity.Information, diagnostic.Severity));
        Assert.Contains("doubled", reported[0].Message, StringComparison.Ordinal);
        Assert.Contains(script[..80] + "…", reported[0].Message, StringComparison.Ordinal);
        Assert.DoesNotContain(script[..81], reported[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_calculation_on_a_field_that_is_not_a_text_field_is_unrecognized()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfAcroForm form = document.CreateAcroForm();
        Text(form, "a", "2");
        PdfComboBoxField combo = form.AddComboBox("combo", document.Pages[0], new PdfRectangle(72, 100, 172, 120), [new PdfChoiceOption("2")]);
        combo.SetAction(PdfFieldTrigger.Calculate, document.CreateJavaScriptAction(PdfFieldScripts.Sum("a")));
        form.SetCalculationOrder([combo]);

        PdfFormCalculation calculation = form.Recalculate();

        Assert.Equal(["combo"], Names(calculation.Unrecognized));
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "FormScriptNotRecognized" && diagnostic.Message.Contains("not a text field", StringComparison.Ordinal));
    }

    [Fact]
    public void A_missing_operand_warns_and_counts_as_empty_also_in_strict_mode()
    {
        using PdfDocument document = PdfDocument.Create(new PdfOptions().UseStrict());
        PdfAcroForm form = document.CreateAcroForm();
        Text(form, "a", "2");
        PdfTextField sum = Calculated(document, form, "sum", PdfFieldScripts.Sum("a", "nowhere"));
        PdfTextField product = Calculated(document, form, "product", PdfFieldScripts.Product("a", "nowhere"));
        form.SetCalculationOrder([sum, product]);

        form.Recalculate();

        Assert.Equal(("2", "0"), (sum.Value, product.Value));
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic is { Code: "FormScriptOperandMissing", Severity: DiagnosticSeverity.Warning }
            && diagnostic.Message.Contains("'nowhere'", StringComparison.Ordinal));
    }

    [Fact]
    public void Operands_are_read_by_their_own_number_format_and_kids_of_a_non_terminal_field_all_count()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfAcroForm form = document.CreateAcroForm();
        PdfTextField euro = Text(form, "euro", "1.234,50 €");
        euro.SetAction(PdfFieldTrigger.Format, document.CreateJavaScriptAction("AFNumber_Format(2, 2, 0, 0, \" €\", false);"));
        PdfTextField dollars = Text(form, "dollars", "($10.00)");
        dollars.SetAction(PdfFieldTrigger.Keystroke, document.CreateJavaScriptAction(PdfFieldScripts.Number(2, currency: "$").Keystroke));
        Text(form, "row.a", "1");
        Text(form, "row.b", "2");
        PdfTextField total = Calculated(document, form, "total", "AFSimple_Calculate('SUM', 'euro, dollars,row');");
        form.SetCalculationOrder([total]);

        form.Recalculate();

        Assert.Equal("1227.5", total.Value);
    }

    [Fact]
    public void A_recognized_format_is_shown_while_the_value_stays_raw()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfAcroForm form = document.CreateAcroForm();
        Text(form, "a", "1000");
        Text(form, "b", "234.5");
        PdfTextField total = Calculated(document, form, "total", PdfFieldScripts.Sum("a", "b"));
        total.SetAction(PdfFieldTrigger.Format, document.CreateJavaScriptAction(PdfFieldScripts.Number(2, currency: "$").Format));
        PdfTextField rate = Text(form, "rate", "0.075");
        rate.SetAction(PdfFieldTrigger.Format, document.CreateJavaScriptAction(PdfFieldScripts.Percent(1).Format));
        PdfTextField note = Text(form, "note", "hello");
        note.SetAction(PdfFieldTrigger.Format, document.CreateJavaScriptAction("event.value = event.value.toUpperCase();"));
        form.SetCalculationOrder([total]);

        PdfFormCalculation calculation = form.Recalculate();

        Assert.Equal(("1234.5", "$1,234.50"), (total.Value, total.FormattedValue));
        Assert.Equal("$1,234.50", TextFieldFillTests.AppearanceText(Assert.Single(total.Widgets)).Text);
        Assert.Equal(("0.075", "7.5%"), (rate.Value, rate.FormattedValue));
        Assert.Equal("7.5%", TextFieldFillTests.AppearanceText(Assert.Single(rate.Widgets)).Text);
        Assert.Equal("hello", note.FormattedValue);
        Assert.Equal(["total", "rate"], Names(calculation.Formatted));
        Assert.Equal(["note"], Names(calculation.Unrecognized));
    }

    [Fact]
    public void A_result_longer_than_max_len_is_not_stored()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfAcroForm form = document.CreateAcroForm();
        Text(form, "a", "123456");
        PdfTextField small = form.AddTextField("small", document.Pages[0], new PdfRectangle(72, 100, 172, 120), new PdfFieldOptions().WithMaxLength(3));
        small.SetValue("1");
        small.SetAction(PdfFieldTrigger.Calculate, document.CreateJavaScriptAction(PdfFieldScripts.Sum("a")));
        form.SetCalculationOrder([small]);

        form.Recalculate();

        Assert.Equal("1", small.Value);
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic is { Code: "FormScriptResultNotStored", Severity: DiagnosticSeverity.Warning });
    }

    [Fact]
    public void Form_calculated_pdf_recalculates_the_stale_amount_and_total()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("form-calculated.pdf"));
        PdfAcroForm form = document.AcroForm!;

        PdfFormCalculation calculation = form.Recalculate();

        Assert.Equal(["amount", "total"], calculation.Calculated.Select(field => field.FullyQualifiedName));
        Assert.Equal(["amount", "total", "qty", "price", "shipping"], calculation.Formatted.Select(field => field.FullyQualifiedName));
        Assert.Empty(calculation.Unrecognized);
        var total = (PdfTextField)form.FindField("total")!;
        Assert.Equal(("37.5", "$37.50"), (((PdfTextField)form.FindField("amount")!).Value, ((PdfTextField)form.FindField("amount")!).FormattedValue));
        Assert.Equal(("41.75", "$41.75"), (total.Value, total.FormattedValue));
        Assert.Equal("$12.50", TextFieldFillTests.AppearanceText(Assert.Single(((PdfTextField)form.FindField("price")!).Widgets)).Text);

        using var saved = new MemoryStream();
        document.Save(saved);
        using PdfDocument reopened = PdfDocument.Open(saved.ToArray());
        var reread = (PdfTextField)reopened.AcroForm!.FindField("total")!;
        Assert.Equal("41.75", reread.Value);
        Assert.Equal("$41.75", TextFieldFillTests.AppearanceText(Assert.Single(reread.Widgets)).Text);
        Assert.DoesNotContain(reopened.Diagnostics, diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);
    }

    [Fact]
    public async Task The_total_field_appearance_after_recalculation_matches_the_snapshot()
    {
        using PdfDocument document = await PdfDocument.OpenAsync(Corpus.Path("form-calculated.pdf"), TestContext.Current.CancellationToken);
        document.AcroForm!.Recalculate();
        var total = (PdfTextField)document.AcroForm.FindField("total")!;
        PdfFormXObject appearance = Assert.Single(total.Widgets).GetAppearance()!;

        await Verify(Encoding.Latin1.GetString(document.DecodeStream(appearance.Stream).Span));
    }

    private static string[] Names(IEnumerable<PdfField> fields) => [.. fields.Select(field => field.FullyQualifiedName)];

    private static PdfTextField Text(PdfAcroForm form, string name, string? value)
    {
        PdfTextField field = form.AddTextField(name, form.Document.Pages[0], new PdfRectangle(72, 700 - (form.AllFields.Count * 22), 272, 720 - (form.AllFields.Count * 22)));
        field.SetValue(value);
        return field;
    }

    private static PdfTextField Calculated(PdfDocument document, PdfAcroForm form, string name, string script, string? value = null)
    {
        PdfTextField field = Text(form, name, value);
        field.SetAction(PdfFieldTrigger.Calculate, document.CreateJavaScriptAction(script));
        return field;
    }
}
