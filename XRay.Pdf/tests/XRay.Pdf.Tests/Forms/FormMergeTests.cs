using XRay.Pdf.Diagnostics;
using XRay.Pdf.Forms;
using XRay.Pdf.Text;

namespace XRay.Pdf.Tests.Forms;

/// <summary>Mail merge over a fillable form (issue 698 upstream; ISO 32000-2 §12.7.4.2, §12.7.5, §12.5.5), read back after a save.</summary>
public sealed class FormMergeTests
{
    private static readonly Dictionary<string, string>[] Records =
    [
        new() { ["person.name"] = "Ada Lovelace", ["person.address.city"] = "London", ["check"] = "Yes", ["radio"] = "Green", ["combo"] = "us", ["list"] = "Olives" },
        new() { ["person.name"] = "Grace Hopper", ["person.address.city"] = "Arlington", ["check"] = "Off", ["radio"] = "Blue", ["combo"] = "Canada", ["list"] = "" },
        new() { ["person.name"] = "Katherine Johnson", ["person.address.city"] = "Hampton", ["radio"] = "Red" },
    ];

    [Fact]
    public void Merging_without_flattening_renames_each_records_fields_and_keeps_every_value()
    {
        using PdfDocument template = FormDataFixture.Create();

        using PdfDocument merged = PdfFormMerge.Merge(template, Records);

        using PdfDocument reopened = PdfDocument.Open(TextFieldFillTests.Save(merged));
        Assert.Equal(3, reopened.Pages.Count);
        PdfAcroForm form = reopened.AcroForm!;
        Assert.Equal(
            ["person#0", "check#0", "radio#0", "combo#0", "list#0", "button#0", "signature#0", "person#1", "check#1", "radio#1", "combo#1", "list#1", "button#1", "signature#1", "person#2", "check#2", "radio#2", "combo#2", "list#2", "button#2", "signature#2"],
            form.Fields.Select(field => field.FullyQualifiedName));
        Assert.Equal("Ada Lovelace", Assert.IsType<PdfTextField>(form.FindField("person#0.name")).Value);
        Assert.Equal("Arlington", Assert.IsType<PdfTextField>(form.FindField("person#1.address.city")).Value);
        Assert.Equal("Katherine Johnson", Assert.IsType<PdfTextField>(form.FindField("person#2.name")).Value);
        Assert.True(Assert.IsType<PdfCheckBoxField>(form.FindField("check#0")).IsChecked);
        Assert.False(Assert.IsType<PdfCheckBoxField>(form.FindField("check#1")).IsChecked);
        Assert.Equal("Green", Assert.IsType<PdfRadioButtonField>(form.FindField("radio#0")).Value.Value);
        Assert.Equal("Blue", Assert.IsType<PdfRadioButtonField>(form.FindField("radio#1")).Value.Value);
        Assert.Equal(["us"], Assert.IsType<PdfComboBoxField>(form.FindField("combo#0")).Values);
        Assert.Equal(["ca"], Assert.IsType<PdfComboBoxField>(form.FindField("combo#1")).Values); // by displayed text
        Assert.Equal([1], Assert.IsType<PdfListBoxField>(form.FindField("list#0")).SelectedIndices);
        Assert.Empty(Assert.IsType<PdfListBoxField>(form.FindField("list#1")).SelectedIndices); // an empty value clears
        Assert.False(Assert.IsType<PdfSignatureField>(form.FindField("signature#0")).IsSigned);
        Assert.DoesNotContain(reopened.Diagnostics, diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
    }

    [Fact]
    public void Merging_without_renaming_keeps_the_first_records_names_and_numbers_the_others()
    {
        using PdfDocument template = FormDataFixture.Create();

        using PdfDocument merged = PdfFormMerge.Merge(template, Records.Take(2), new PdfFormMergeOptions().WithRenameFields(false));

        PdfAcroForm form = merged.AcroForm!;
        Assert.Equal("Ada Lovelace", Assert.IsType<PdfTextField>(form.FindField("person.name")).Value);
        Assert.Equal("Grace Hopper", Assert.IsType<PdfTextField>(form.FindField("person_1.name")).Value);
    }

    [Fact]
    public void Merging_with_flattening_draws_each_records_values_into_its_page_and_leaves_no_form()
    {
        using PdfDocument template = FormDataFixture.Create();

        using PdfDocument merged = PdfFormMerge.Merge(template, Records, new PdfFormMergeOptions().WithFlatten(true));

        using PdfDocument reopened = PdfDocument.Open(TextFieldFillTests.Save(merged));
        Assert.Null(reopened.AcroForm);
        Assert.Equal(3, reopened.Pages.Count);
        string[] names = ["Ada Lovelace", "Grace Hopper", "Katherine Johnson"];
        for (int i = 0; i < 3; i++)
        {
            Assert.Empty(reopened.Pages[i].Annotations);
            TextPage text = reopened.Pages[i].ExtractText();
            Assert.Contains(names[i], text.Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Fill_makes_each_copy_only_when_the_enumerator_reaches_it()
    {
        using PdfDocument template = FormDataFixture.Create();
        int pulled = 0;
        IEnumerable<IReadOnlyDictionary<string, string>> records = Records.Select(record =>
        {
            pulled++;
            return (IReadOnlyDictionary<string, string>)record;
        });

        IEnumerable<PdfDocument> copies = PdfFormMerge.Fill(template, records);
        Assert.Equal(0, pulled);

        using IEnumerator<PdfDocument> enumerator = copies.GetEnumerator();
        Assert.True(enumerator.MoveNext());
        Assert.Equal(1, pulled);
        using (PdfDocument first = enumerator.Current)
        {
            Assert.Equal("Ada Lovelace", Assert.IsType<PdfTextField>(first.AcroForm!.FindField("person.name")).Value);
        }

        Assert.True(enumerator.MoveNext());
        Assert.Equal(2, pulled);
        using PdfDocument second = enumerator.Current;
        Assert.Equal("Grace Hopper", Assert.IsType<PdfTextField>(second.AcroForm!.FindField("person.name")).Value); // never renamed
    }

    [Fact]
    public void Each_filled_copy_keeps_the_templates_title_and_language_and_the_template_is_unchanged()
    {
        using PdfDocument template = FormDataFixture.Create();
        template.Properties.Title = "Registration";
        template.Catalog[new XRay.Pdf.Objects.CosName("Lang")] = new XRay.Pdf.Objects.CosString("en-US"u8.ToArray());
        string[] before = FormDataFixture.Values(template);

        foreach (PdfDocument copy in PdfFormMerge.Fill(template, Records, new PdfFormMergeOptions().WithFlatten(true)))
        {
            using (copy)
            {
                Assert.Equal("Registration", copy.Properties.Title);
                Assert.Equal("en-US", copy.Language);
                Assert.Null(copy.AcroForm);
            }
        }

        Assert.Equal(before, FormDataFixture.Values(template));
        Assert.NotNull(template.AcroForm);
    }

    [Fact]
    public void A_key_that_names_no_field_throws_naming_the_key_and_the_record_unless_its_value_is_empty()
    {
        using PdfDocument template = FormDataFixture.Create();
        Dictionary<string, string>[] records =
        [
            new() { ["person.name"] = "Ada", ["notes"] = "" },
            new() { ["person.name"] = "Grace", ["person.nmae"] = "typo" },
        ];

        ArgumentException exception = Assert.Throws<ArgumentException>(() => PdfFormMerge.Merge(template, records).Dispose());

        Assert.Contains("Record 1", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'person.nmae'", exception.Message, StringComparison.Ordinal);
        using PdfDocument first = Assert.Single(PdfFormMerge.Fill(template, records.Take(1)));
        Assert.Equal("Ada", Assert.IsType<PdfTextField>(first.AcroForm!.FindField("person.name")).Value);
    }

    [Theory]
    [InlineData("combo", "Mexico")]   // not one of the choices
    [InlineData("check", "Maybe")]    // not the check box's export value
    [InlineData("radio", "Purple")]   // no button exports it
    [InlineData("signature", "Ada")]  // signature fields are left untouched
    [InlineData("button", "Go")]      // push buttons have no value
    [InlineData("person", "Ada")]     // a field with kids
    public void A_value_the_field_does_not_take_throws_naming_the_key_and_the_record(string key, string value)
    {
        using PdfDocument template = FormDataFixture.Create();

        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => PdfFormMerge.Fill(template, [new Dictionary<string, string> { [key] = value }]).Single().Dispose());

        Assert.StartsWith($"Record 0, field '{key}': ", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Merging_no_records_throws()
    {
        using PdfDocument template = FormDataFixture.Create();

        Assert.Throws<ArgumentException>(() => PdfFormMerge.Merge(template, []).Dispose());
    }
}
